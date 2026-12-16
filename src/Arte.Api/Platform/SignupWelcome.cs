using Arte.Api.Sms.SmartX;
using Arte.Api.Options;
using Arte.Api.Sms;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Arte.Api.Platform;

/// <summary>
/// Welcome SMS to the owner after self sign-up (doc 62 §3.3). Central panel, Arte pays.
/// Only 08–23 Tehran; outside that window <see cref="SignupDigestJob"/> sends on the first morning tick.
/// A failure never fails the signup.
/// </summary>
public static class SignupWelcome
{
    public static async Task TrySendAsync(IServiceProvider sp, Tenant tenant, string? ownerName, string ownerMobile, CancellationToken ct,
        DateTimeOffset? at = null)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SignupWelcome");
        try
        {
            if (tenant.WelcomeSentAt is not null) return;
            if (tenant.ExcludeFromStats) return;
            if (string.IsNullOrWhiteSpace(ownerMobile)) return;

            var clock = sp.GetRequiredService<IClock>();
            var now = (at ?? clock.UtcNow).ToUniversalTime();
            if (!SmartXSmsProvider.InSendingHours(now, 8, 23))
            {
                log.LogInformation("Signup welcome for {TenantId} deferred outside 08–23", tenant.Id);
                return;
            }

            var db = sp.GetRequiredService<ArteDbContext>();
            var text = await PlatformSmsTextService.ResolveAsync(db, MessageKeys.SignupWelcome, ct);
            var who = string.IsNullOrWhiteSpace(ownerName) ? "مالک" : ownerName.Trim();
            var tokens = new Dictionary<string, string>
            {
                ["shop"] = tenant.Name,
                ["name"] = who,
            };
            var linkBase = sp.GetService<IOptions<SmsOptions>>()?.Value.LinkBase ?? "https://service.artepersia.com";
            var body = SmsTags.Fill(text, SmsTemplateService.Values(MessageKeys.SignupWelcome, tokens, null, linkBase)).Trim();
            var extra = new Dictionary<string, string> { ["_body"] = body };

            var sms = sp.GetRequiredService<ISmsProvider>();
            var result = await sms.SendAsync(new SmsRequest(ownerMobile, MessageKeys.SignupWelcome, tokens,
                TenantId: null, Extra: extra, EnqueueIfNoCredit: false), ct);
            if (!result.Accepted)
            {
                log.LogWarning("Signup welcome to {Mobile} was not accepted: {Error}", MobileMask(ownerMobile), result.Error);
                return;
            }

            await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(t => t.Id == tenant.Id && t.WelcomeSentAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.WelcomeSentAt, now), ct);
            tenant.WelcomeSentAt = now;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Signup welcome for {TenantId} failed", tenant.Id);
        }
    }

    private static string MobileMask(string mobile) =>
        mobile.Length >= 7 ? mobile[..4] + "***" : "***";
}
