using Arte.Api.Platform;
using Arte.Api.Sms.SmartX;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;

namespace Arte.Api.Usage;

/// <summary>
/// If the daily backup marker (<c>last-success</c>) is missing or older than 36 hours,
/// SMS the SignupAlert recipients. Disk free-space alerts are out of scope (Beszel).
/// </summary>
public sealed class BackupFreshnessJob(
    IServiceScopeFactory scopes,
    IClock clock,
    IConfiguration config,
    ILogger<BackupFreshnessJob> logger) : BackgroundService
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(36);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
    public const string MarkerFileName = "last-success";

    private DateTimeOffset? _lastAlertedFor;

    /// <summary>Tests share one hosted singleton; clear between cases so dedupe does not leak.</summary>
    public void ClearAlertMemoryForTests() => _lastAlertedFor = null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(Every);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Backup freshness check failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Returns whether an alert SMS was attempted (settings on). Tests pass <paramref name="at"/>.</summary>
    public async Task<BackupFreshnessResult> RunOnceAsync(CancellationToken ct, DateTimeOffset? at = null)
    {
        var now = at ?? clock.UtcNow;
        var dir = config["Backup:Dir"]?.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            logger.LogDebug("Backup:Dir is empty; freshness check skipped");
            return BackupFreshnessResult.Skipped;
        }

        var markerPath = Path.Combine(dir, MarkerFileName);
        DateTimeOffset? successAt = null;
        if (File.Exists(markerPath))
        {
            var text = (await File.ReadAllTextAsync(markerPath, ct)).Trim();
            if (DateTimeOffset.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
                successAt = parsed.ToUniversalTime();
            else
                logger.LogWarning("Backup marker {Path} is not a valid timestamp: {Text}", markerPath, text);
        }

        var age = successAt is { } when ? now - when : (TimeSpan?)null;
        var stale = successAt is null || age > StaleAfter;
        if (!stale)
            return BackupFreshnessResult.Ok(successAt!.Value);

        // One SMS wave per distinct stale marker value (or missing), so a 30-minute timer does not spam.
        var alertKey = successAt ?? DateTimeOffset.MinValue;
        if (_lastAlertedFor == alertKey)
            return BackupFreshnessResult.StaleAlreadyAlerted(successAt);

        logger.LogWarning(
            "Backup is stale: last-success={LastSuccess}, ageHours={AgeHours}",
            successAt?.ToString("o") ?? "(missing)",
            age?.TotalHours.ToString("0.0") ?? "n/a");

        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var settings = await PlatformSettingsService.EnsureAsync(db, config, ct);
        if (!settings.SignupAlertEnabled || settings.SignupAlertMobiles.Length == 0)
        {
            logger.LogWarning("Backup stale but SignupAlert is off or has no recipients; SMS skipped");
            _lastAlertedFor = alertKey;
            return BackupFreshnessResult.StaleLoggedOnly(successAt);
        }

        if (!SmartXSmsProvider.InSendingHours(now, 8, 23))
        {
            logger.LogInformation("Backup stale alert deferred outside 08–23 Tehran");
            return BackupFreshnessResult.StaleOutsideHours(successAt);
        }

        var sms = sp.GetRequiredService<ISmsProvider>();
        var whenText = successAt is { } s
            ? s.ToOffset(Jalali.TehranOffset).ToString("yyyy-MM-dd HH:mm")
            : "نامشخص";
        var tokens = new Dictionary<string, string>
        {
            ["shop"] = "آرته",
            ["name"] = whenText,
        };
        foreach (var mobile in settings.SignupAlertMobiles.Distinct(StringComparer.Ordinal))
        {
            try
            {
                var result = await sms.SendAsync(new SmsRequest(mobile, MessageKeys.BackupStale, tokens,
                    TenantId: null, EnqueueIfNoCredit: false), ct);
                if (!result.Accepted)
                    logger.LogWarning("Backup stale SMS to {Mobile} was not accepted: {Error}", Mask(mobile), result.Error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Backup stale SMS to {Mobile} failed", Mask(mobile));
            }
        }

        _lastAlertedFor = alertKey;
        return BackupFreshnessResult.StaleAlerted(successAt);
    }

    private static string Mask(string mobile) =>
        mobile.Length >= 7 ? mobile[..4] + "***" : "***";
}

public readonly record struct BackupFreshnessResult(string Status, DateTimeOffset? LastSuccess)
{
    public static BackupFreshnessResult Skipped => new("skipped", null);
    public static BackupFreshnessResult Ok(DateTimeOffset at) => new("ok", at);
    public static BackupFreshnessResult StaleAlerted(DateTimeOffset? at) => new("stale_alerted", at);
    public static BackupFreshnessResult StaleLoggedOnly(DateTimeOffset? at) => new("stale_logged", at);
    public static BackupFreshnessResult StaleAlreadyAlerted(DateTimeOffset? at) => new("stale_already", at);
    public static BackupFreshnessResult StaleOutsideHours(DateTimeOffset? at) => new("stale_outside_hours", at);
}
