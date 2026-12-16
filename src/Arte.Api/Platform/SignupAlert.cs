using Arte.Api.Sms.SmartX;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;

namespace Arte.Api.Platform;

/// <summary>
/// Legacy per-signup Arte-owner alert. Replaced by <see cref="SignupDigestJob"/> (doc 62 §3).
/// Kept for reference; call sites should not use this at provision time.
/// </summary>
public static class SignupAlert
{
    public static async Task TrySendAsync(IServiceProvider sp, Tenant tenant, string? ownerName, CancellationToken ct)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SignupAlert");
        try
        {
            var db = sp.GetRequiredService<Arte.Core.Data.ArteDbContext>();
            var config = sp.GetRequiredService<IConfiguration>();
            var clock = sp.GetRequiredService<Arte.Core.Common.IClock>();
            var settings = await PlatformSettingsService.EnsureAsync(db, config, ct);
            if (!settings.SignupAlertEnabled || settings.SignupAlertMobiles.Length == 0) return;
            if (!SmartXSmsProvider.InSendingHours(clock.UtcNow, 8, 23))
            {
                log.LogInformation("Signup alert for {TenantId} skipped outside 08–23", tenant.Id);
                return;
            }
            var sms = sp.GetRequiredService<ISmsProvider>();
            var who = string.IsNullOrWhiteSpace(ownerName) ? "مالک" : ownerName.Trim();
            if (!string.IsNullOrWhiteSpace(tenant.Phone)) who = $"{who} {tenant.Phone}";
            // Short keys match SmsTemplateService.Values (shop → WorkshopName, name → CustomerName).
            var tokens = new Dictionary<string, string>
            {
                ["shop"] = tenant.Name,
                ["name"] = who,
            };
            foreach (var mobile in settings.SignupAlertMobiles.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    var result = await sms.SendAsync(new SmsRequest(mobile, MessageKeys.SignupAlert, tokens,
                        TenantId: null, EnqueueIfNoCredit: false), ct);
                    if (!result.Accepted)
                        log.LogWarning("Signup alert to {Mobile} was not accepted: {Error}", MobileMask(mobile), result.Error);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Signup alert to {Mobile} failed", MobileMask(mobile));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Signup alert for {TenantId} failed", tenant.Id);
        }
    }

    private static string MobileMask(string mobile) =>
        mobile.Length >= 7 ? mobile[..4] + "***" : "***";
}
