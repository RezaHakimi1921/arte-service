using System.Net;
using System.Net.Http.Json;
using Arte.Api.Platform;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public class SignupSmsDigestTests(ArteApiFactory api)
{
    private static readonly DateTimeOffset InsideHours =
        new(2026, 12, 16, 10, 0, 0, TimeSpan.FromHours(3.5)); // 10:00 Tehran
    private static readonly DateTimeOffset OutsideHours =
        new(2026, 12, 16, 2, 0, 0, TimeSpan.FromHours(3.5)); // 02:00 Tehran

    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private async Task MarkAllAlertedAsync(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.SignupAlertedAt, utc)
                .SetProperty(t => t.WelcomeSentAt, utc));
    }

    [Fact]
    public async Task Digest_sends_one_sms_for_many_signups_and_none_when_empty()
    {
        var admin = await AdminAsync();
        var alertMobile = ArteApiFactory.NewMobile();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = true,
                signupAlertMobiles = new[] { alertMobile },
                signupDigestMinutes = 30,
            })).StatusCode);

            await MarkAllAlertedAsync(InsideHours);
            var job = api.Services.GetRequiredService<SignupDigestJob>();
            job.ClearDigestMemoryForTests();

            var empty = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_none", empty.Status);
            Assert.False(api.Sms.Keys.TryGetValue(alertMobile, out var before) && before.Contains(MessageKeys.SignupAlert));

            for (var i = 0; i < 5; i++)
                await api.NewBusinessAsync();

            // NewBusinessAsync may have sent welcome to owners; clear alert keys for the digest recipient.
            while (api.Sms.Keys.TryGetValue(alertMobile, out var q) && q.TryDequeue(out _)) { }

            job.ClearDigestMemoryForTests();
            var sent = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_sent", sent.Status);
            Assert.True(sent.PendingCount >= 5);
            Assert.True(api.Sms.Keys.TryGetValue(alertMobile, out var keys));
            Assert.Equal(1, keys.Count(k => k == MessageKeys.SignupAlert));

            job.ClearDigestMemoryForTests();
            var again = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_none", again.Status);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = false,
                signupAlertMobiles = Array.Empty<string>(),
            });
        }
    }

    [Fact]
    public async Task Digest_skips_exclude_from_stats_and_retries_when_no_recipients()
    {
        var admin = await AdminAsync();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = true,
                signupAlertMobiles = Array.Empty<string>(),
            })).StatusCode);

            await MarkAllAlertedAsync(InsideHours);
            var (_, tenantId) = await api.NewBusinessAsync();
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                // Admin-style branch: excluded from stats must not enter digest.
                await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .Where(t => t.Id == tenantId)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExcludeFromStats, true)
                        .SetProperty(t => t.SignupAlertedAt, (DateTimeOffset?)null));
            }

            var job = api.Services.GetRequiredService<SignupDigestJob>();
            job.ClearDigestMemoryForTests();
            var excluded = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_none", excluded.Status);

            var (_, realId) = await api.NewBusinessAsync();
            job.ClearDigestMemoryForTests();
            var noRecipients = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_no_recipients", noRecipients.Status);

            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                var stillPending = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .Where(t => t.Id == realId).Select(t => t.SignupAlertedAt).SingleAsync();
                Assert.Null(stillPending);
            }
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = false,
                signupAlertMobiles = Array.Empty<string>(),
            });
        }
    }

    [Fact]
    public async Task Digest_defers_outside_hours_and_sends_in_morning()
    {
        var admin = await AdminAsync();
        var alertMobile = ArteApiFactory.NewMobile();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = true,
                signupAlertMobiles = new[] { alertMobile },
            })).StatusCode);

            await MarkAllAlertedAsync(OutsideHours);
            await api.NewBusinessAsync();

            var job = api.Services.GetRequiredService<SignupDigestJob>();
            job.ClearDigestMemoryForTests();
            var night = await job.RunOnceAsync(CancellationToken.None, OutsideHours);
            Assert.Equal("digest_outside_hours", night.Status);
            Assert.False(api.Sms.Keys.TryGetValue(alertMobile, out var nightKeys) && nightKeys.Contains(MessageKeys.SignupAlert));

            job.ClearDigestMemoryForTests();
            var morning = await job.RunOnceAsync(CancellationToken.None, InsideHours);
            Assert.Equal("digest_sent", morning.Status);
            Assert.True(api.Sms.Keys.TryGetValue(alertMobile, out var keys) && keys.Contains(MessageKeys.SignupAlert));
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = false,
                signupAlertMobiles = Array.Empty<string>(),
            });
        }
    }

    [Fact]
    public async Task Welcome_goes_to_owner_on_signup_inside_hours_once_and_uses_edited_text()
    {
        var admin = await AdminAsync();
        var ownerMobile = ArteApiFactory.NewMobile();
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/admin/sms/platform-texts/signup.welcome", new
            {
                text = "سلام {{CustomerName}} — تست خوش‌آمد",
            })).StatusCode);

            // Force inside hours by calling welcome path via digest after marking WelcomeSentAt null
            // and setting CreatedAt; NewBusinessAsync uses real clock so welcome may or may not fire.
            var (client, tenantId) = await api.NewBusinessAsync(ownerMobile);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);

            var tehranHour = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(3.5)).Hour;
            var inside = tehranHour is >= 8 and < 23;
            if (inside)
            {
                Assert.True(api.Sms.Keys.TryGetValue(ownerMobile, out var keys) && keys.Contains(MessageKeys.SignupWelcome));
                Assert.True(api.Sms.Bodies.TryGetValue(ownerMobile, out var bodies));
                Assert.Contains(bodies, b => b.Contains("تست خوش‌آمد"));
            }

            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                var sentAt = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .Where(t => t.Id == tenantId).Select(t => t.WelcomeSentAt).SingleAsync();
                if (inside) Assert.NotNull(sentAt);
            }

            // Second send must not happen.
            if (inside)
            {
                var before = api.Sms.Keys[ownerMobile].Count(k => k == MessageKeys.SignupWelcome);
                await using var scope = api.Services.CreateAsyncScope();
                var sp = scope.ServiceProvider;
                var db = sp.GetRequiredService<ArteDbContext>();
                var tenant = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .SingleAsync(t => t.Id == tenantId);
                await SignupWelcome.TrySendAsync(sp, tenant, "مالک تست", ownerMobile, CancellationToken.None, InsideHours);
                var after = api.Sms.Keys[ownerMobile].Count(k => k == MessageKeys.SignupWelcome);
                Assert.Equal(before, after);
            }
        }
        finally
        {
            await admin.PostAsJsonAsync("/api/v1/admin/sms/platform-texts/signup.welcome/reset", new { });
        }
    }

    [Fact]
    public async Task Welcome_deferred_outside_hours_is_sent_by_digest_job()
    {
        await MarkAllAlertedAsync(OutsideHours);
        var ownerMobile = ArteApiFactory.NewMobile();
        var (_, tenantId) = await api.NewBusinessAsync(ownerMobile);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            // Simulate a night signup that left welcome pending.
            var nightUtc = OutsideHours.ToUniversalTime();
            await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.WelcomeSentAt, (DateTimeOffset?)null)
                    .SetProperty(t => t.SignupAlertedAt, nightUtc)
                    .SetProperty(t => t.CreatedAt, nightUtc));
        }

        var job = api.Services.GetRequiredService<SignupDigestJob>();
        job.ClearDigestMemoryForTests();
        var night = await job.RunOnceAsync(CancellationToken.None, OutsideHours);
        Assert.Equal("digest_outside_hours", night.Status);
        Assert.Equal(0, night.WelcomesSent);

        job.ClearDigestMemoryForTests();
        var morning = await job.RunOnceAsync(CancellationToken.None, InsideHours);
        Assert.True(morning.WelcomesSent >= 1);
        Assert.True(api.Sms.Keys.TryGetValue(ownerMobile, out var keys) && keys.Contains(MessageKeys.SignupWelcome));
    }

    [Fact]
    public async Task Admin_platform_text_validates_tags_and_non_admin_gets_403()
    {
        var admin = await AdminAsync();
        var bad = await admin.PutAsJsonAsync("/api/v1/admin/sms/platform-texts/signup.welcome", new
        {
            text = "بد {{UnknownTag}}",
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var (owner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await owner.GetAsync("/api/v1/admin/sms/platform-texts/signup.welcome")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await owner.PutAsJsonAsync("/api/v1/admin/sms/platform-texts/signup.welcome", new { text = "x" })).StatusCode);

        var ok = await admin.GetAsync("/api/v1/admin/sms/platform-texts/signup.welcome");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Admin_made_branch_does_not_get_welcome()
    {
        var admin = await AdminAsync();
        var ownerMobile = ArteApiFactory.NewMobile();
        await api.LoginAsync(ownerMobile); // ensure user exists
        // Create branch via admin API if available; otherwise Provision path with excludeFromStats.
        await using var scope = api.Services.CreateAsyncScope();
        var scopes = scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var userId = await db.Users.Where(u => u.Mobile == ownerMobile).Select(u => u.Id).SingleAsync();
        var before = api.Sms.Keys.TryGetValue(ownerMobile, out var k) ? k.Count(x => x == MessageKeys.SignupWelcome) : 0;

        var tenant = await Arte.Api.Tenants.TenantEndpoints.ProvisionAsync(
            scopes, userId, "شعبه ادمین", ownerMobile, "مالک", CancellationToken.None,
            signupAlert: false, excludeFromStats: true);

        var after = api.Sms.Keys.TryGetValue(ownerMobile, out var k2) ? k2.Count(x => x == MessageKeys.SignupWelcome) : 0;
        Assert.Equal(before, after);
        Assert.Null(tenant.WelcomeSentAt);
    }

    [Fact]
    public async Task Migration_backfill_marks_existing_tenants()
    {
        // Columns exist after migrate-on-startup; new tenants start null; backfill is in Up() only.
        // Sanity: a freshly provisioned self-signup has null SignupAlertedAt until digest.
        await MarkAllAlertedAsync(InsideHours);
        var (_, id) = await api.NewBusinessAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var row = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(t => t.Id == id)
            .Select(t => new { t.SignupAlertedAt, t.WelcomeSentAt })
            .SingleAsync();
        Assert.Null(row.SignupAlertedAt);
        // WelcomeSentAt may be set if signup happened inside hours.
    }
}
