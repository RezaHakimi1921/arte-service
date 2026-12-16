using Arte.Api.Sms.SmartX;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Platform;

/// <summary>
/// Every N minutes (default 30): one digest SMS to Arte alert recipients for new self-signups,
/// plus deferred welcome SMSes after 08:00 Tehran (doc 62 §3).
/// </summary>
public sealed class SignupDigestJob(
    IServiceScopeFactory scopes,
    IClock clock,
    IConfiguration config,
    ILogger<SignupDigestJob> logger) : BackgroundService
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
    private static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(5);
    private DateTimeOffset _lastDigestAt = DateTimeOffset.MinValue;

    /// <summary>Tests share one hosted singleton; clear between cases so the interval gate does not leak.</summary>
    public void ClearDigestMemoryForTests() => _lastDigestAt = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(50), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(PollEvery);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Signup digest job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<SignupDigestResult> RunOnceAsync(CancellationToken ct, DateTimeOffset? at = null)
    {
        // Npgsql timestamptz only accepts offset 0; keep wall-clock via UTC.
        var now = (at ?? clock.UtcNow).ToUniversalTime();
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();

        var welcomeSent = await SendDeferredWelcomesAsync(sp, db, now, ct);

        var settings = await PlatformSettingsService.EnsureAsync(db, config, ct);
        var minutes = Math.Clamp(settings.SignupDigestMinutes is >= 5 and <= 240 ? settings.SignupDigestMinutes : 30, 5, 240);
        // Tests pass <paramref name="at"/> and always run the digest wave.
        if (at is null && now - _lastDigestAt < TimeSpan.FromMinutes(minutes))
            return new SignupDigestResult("digest_skipped_interval", 0, welcomeSent);

        if (!SmartXSmsProvider.InSendingHours(now, 8, 23))
        {
            logger.LogInformation("Signup digest deferred outside 08–23 Tehran");
            return new SignupDigestResult("digest_outside_hours", 0, welcomeSent);
        }

        _lastDigestAt = now;
        var cutoff = now - GiveUpAfter;

        var staleIds = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(t => !t.ExcludeFromStats && t.SignupAlertedAt == null && t.CreatedAt < cutoff)
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (staleIds.Count > 0)
        {
            logger.LogWarning("Signup digest giving up on {Count} tenants older than 24h", staleIds.Count);
            await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(t => staleIds.Contains(t.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.SignupAlertedAt, now), ct);
        }

        var pending = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(t => !t.ExcludeFromStats && t.SignupAlertedAt == null && t.CreatedAt >= cutoff)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new { t.Id, t.Name, t.Phone })
            .ToListAsync(ct);

        if (pending.Count == 0)
            return new SignupDigestResult("digest_none", 0, welcomeSent);

        if (!settings.SignupAlertEnabled || settings.SignupAlertMobiles.Length == 0)
        {
            logger.LogWarning("Signup digest has {Count} pending but alert is off or has no recipients", pending.Count);
            return new SignupDigestResult("digest_no_recipients", pending.Count, welcomeSent);
        }

        var pendingIds = pending.Select(p => p.Id).ToList();
        var owners = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(m => pendingIds.Contains(m.TenantId) && m.IsActive && m.Role == Roles.Owner && !m.IsSupport)
            .Select(m => new { m.TenantId, m.DisplayName })
            .ToListAsync(ct);
        var ownerByTenant = owners.GroupBy(o => o.TenantId).ToDictionary(g => g.Key, g => g.First().DisplayName);

        Dictionary<string, string> tokens;
        Dictionary<string, string>? extra = null;
        if (pending.Count == 1)
        {
            var one = pending[0];
            var who = string.IsNullOrWhiteSpace(ownerByTenant.GetValueOrDefault(one.Id))
                ? "مالک"
                : ownerByTenant[one.Id]!.Trim();
            if (!string.IsNullOrWhiteSpace(one.Phone)) who = $"{who} {one.Phone}";
            tokens = new Dictionary<string, string>
            {
                ["shop"] = one.Name,
                ["name"] = who,
            };
        }
        else
        {
            var names = pending.Select(p => p.Name).ToList();
            var shown = string.Join("، ", names.Take(3));
            var more = names.Count - 3;
            var summary = more > 0
                ? $"{names.Count} ثبت‌نام جدید در {minutes} دقیقه‌ی گذشته: {shown} و {more} مورد دیگر"
                : $"{names.Count} ثبت‌نام جدید در {minutes} دقیقه‌ی گذشته: {shown}";
            var body = $"آرته سرویس\n{summary}";
            tokens = new Dictionary<string, string> { ["shop"] = "آرته", ["name"] = summary };
            extra = new Dictionary<string, string> { ["_body"] = body };
        }

        var sms = sp.GetRequiredService<ISmsProvider>();
        var anyAccepted = false;
        foreach (var mobile in settings.SignupAlertMobiles.Distinct(StringComparer.Ordinal))
        {
            try
            {
                var result = await sms.SendAsync(new SmsRequest(mobile, MessageKeys.SignupAlert, tokens,
                    TenantId: null, Extra: extra, EnqueueIfNoCredit: false), ct);
                if (result.Accepted) anyAccepted = true;
                else logger.LogWarning("Signup digest to {Mobile} was not accepted: {Error}", Mask(mobile), result.Error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Signup digest to {Mobile} failed", Mask(mobile));
            }
        }

        if (!anyAccepted)
            return new SignupDigestResult("digest_send_failed", pending.Count, welcomeSent);

        await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(t => pendingIds.Contains(t.Id) && t.SignupAlertedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.SignupAlertedAt, now), ct);

        return new SignupDigestResult("digest_sent", pending.Count, welcomeSent);
    }

    private async Task<int> SendDeferredWelcomesAsync(IServiceProvider sp, ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (!SmartXSmsProvider.InSendingHours(now, 8, 23))
            return 0;

        var cutoff = now - GiveUpAfter;
        var rows = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(t => !t.ExcludeFromStats && t.WelcomeSentAt == null && t.CreatedAt >= cutoff)
            .Select(t => new { t.Id, t.Name, t.Phone, t.ExcludeFromStats, t.WelcomeSentAt, t.CreatedAt })
            .ToListAsync(ct);

        if (rows.Count == 0) return 0;

        var ids = rows.Select(r => r.Id).ToList();
        var owners = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(m => ids.Contains(m.TenantId) && m.IsActive && m.Role == Roles.Owner && !m.IsSupport)
            .Select(m => new { m.TenantId, m.DisplayName, Mobile = m.User!.Mobile })
            .ToListAsync(ct);
        var ownerByTenant = owners.GroupBy(o => o.TenantId)
            .ToDictionary(g => g.Key, g => g.First());

        var sent = 0;
        foreach (var row in rows)
        {
            ownerByTenant.TryGetValue(row.Id, out var owner);
            var mobile = !string.IsNullOrWhiteSpace(owner?.Mobile) ? owner!.Mobile : row.Phone;
            if (string.IsNullOrWhiteSpace(mobile)) continue;

            // Re-load tracked tenant for WelcomeSentAt mutation on the entity instance.
            var tenant = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .SingleAsync(t => t.Id == row.Id, ct);
            if (tenant.WelcomeSentAt is not null) continue;
            await SignupWelcome.TrySendAsync(sp, tenant, owner?.DisplayName, mobile!, ct, now);
            if (tenant.WelcomeSentAt is not null) sent++;
        }

        var stale = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(t => !t.ExcludeFromStats && t.WelcomeSentAt == null && t.CreatedAt < cutoff)
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (stale.Count > 0)
        {
            logger.LogWarning("Signup welcome giving up on {Count} tenants older than 24h", stale.Count);
            await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(t => stale.Contains(t.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.WelcomeSentAt, now), ct);
        }

        return sent;
    }

    private static string Mask(string mobile) =>
        mobile.Length >= 7 ? mobile[..4] + "***" : "***";
}

public readonly record struct SignupDigestResult(string Status, int PendingCount, int WelcomesSent);
