using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Licensing;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class LicenseEntitlementTests(ArteApiFactory api)
{
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static byte[] TinyMp4()
    {
        var b = new byte[16];
        b[3] = 16;
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p';
        b[8] = (byte)'i'; b[9] = (byte)'s'; b[10] = (byte)'o'; b[11] = (byte)'m';
        return b;
    }

    private static MultipartFormDataContent FileForm(byte[] bytes, string name, string? purpose = null, string? kind = null, Guid? packageId = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(name.EndsWith(".mp4") ? "video/mp4" : "image/png");
        form.Add(file, "file", name);
        if (purpose is not null) form.Add(new StringContent(purpose), "purpose");
        if (kind is not null) form.Add(new StringContent(kind), "kind");
        if (packageId is { } id) form.Add(new StringContent(id.ToString()), "packageId");
        return form;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Users.Where(u => u.Mobile == mobile).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private async Task<Guid> PackageIdAsync(HttpClient admin, int months, string productKey)
    {
        var packages = await Json(await admin.GetAsync("/api/v1/admin/license-packages"));
        return packages.EnumerateArray().First(p => p.GetProperty("months").GetInt32() == months
            && p.GetProperty("productKey").GetString() == productKey).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> OpenCase(HttpClient owner)
    {
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "تست" }));
        return created.GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Buying_on_a_full_trial_unlocks_the_next_case_and_hides_the_trial()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            var now = clock.UtcNow;
            var wf = await db.Workflows.IgnoreQueryFilters().FirstAsync(w => w.TenantId == tenantId);
            var stage = await db.Stages.IgnoreQueryFilters().FirstAsync(s => s.WorkflowId == wf.Id);
            var customer = new Arte.Core.Customers.Customer
            {
                TenantId = tenantId, Mobile = ArteApiFactory.NewMobile(), FullName = "آزمایش", CreatedAt = now, UpdatedAt = now,
            };
            db.Customers.Add(customer);
            for (var i = 0; i < LicensePolicy.TrialCaseLimit; i++)
            {
                db.Cases.Add(new Arte.Core.Cases.Case
                {
                    TenantId = tenantId, Number = i + 1, CustomerId = customer.Id, WorkflowId = wf.Id, StageId = stage.Id,
                    Request = $"c{i}", OpenedAt = now, StageEnteredAt = now, TrackingCode = Guid.NewGuid().ToString("N")[..12],
                });
            }
            await db.SaveChangesAsync();
            await db.Tenants.Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastCaseNumber, (long)LicensePolicy.TrialCaseLimit));
        }

        Assert.Equal(HttpStatusCode.PaymentRequired, (await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x" })).StatusCode);

        var full = await PackageIdAsync(admin, 1, "core+media_survey");
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses", new { kind = "paid", packageId = full }));

        var license = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("business").GetProperty("license");
        Assert.Equal("paid", license.GetProperty("kind").GetString());
        Assert.False(license.GetProperty("onCaseTrial").GetBoolean());
        Assert.Equal("active", license.GetProperty("state").GetString());
        Assert.True(license.GetProperty("mediaUnlimited").GetBoolean());
        Assert.Contains("media_survey", license.GetProperty("features").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "شانزدهم" })).StatusCode);
    }

    [Fact]
    public async Task Expired_paid_licence_does_not_fall_back_to_the_trial()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var core = await PackageIdAsync(admin, 1, "core");
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses", new { kind = "paid", packageId = core }));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var paid = await db.Licenses.SingleAsync(l => l.TenantId == tenantId && l.Kind == LicenseKinds.Paid);
            paid.StartsAt = DateTimeOffset.UtcNow.AddDays(-40);
            paid.EndsAt = DateTimeOffset.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }

        var license = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("business").GetProperty("license");
        Assert.Equal("expired", license.GetProperty("state").GetString());
        Assert.False(license.GetProperty("onCaseTrial").GetBoolean());
        var blocked = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x" });
        Assert.Equal(HttpStatusCode.PaymentRequired, blocked.StatusCode);
        Assert.Contains(LicenseService.LicenseExpired, await blocked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Core_plan_blocks_new_media_full_plan_allows_it_and_free_quota_does_not_return()
    {
        var admin = await AdminAsync();
        var (coreOwner, coreTenant) = await api.NewBusinessAsync();
        var core = await PackageIdAsync(admin, 1, "core");
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{coreTenant}/licenses", new { kind = "paid", packageId = core }));
        var coreCase = await OpenCase(coreOwner);
        var blocked = await coreOwner.PostAsync($"/api/v1/cases/{coreCase}/attachments", FileForm(TinyPng, "x.png"));
        Assert.Equal(HttpStatusCode.PaymentRequired, blocked.StatusCode);
        Assert.Contains(LicenseService.FeatureNotInPlan, await blocked.Content.ReadAsStringAsync());

        var (owner, _) = await api.NewBusinessAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++) ids.Add(await OpenCase(owner));
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Created, (await owner.PostAsync($"/api/v1/cases/{ids[i]}/attachments", FileForm(TinyMp4(), "v.mp4"))).StatusCode);
        var sixthVideo = await owner.PostAsync($"/api/v1/cases/{ids[5]}/attachments", FileForm(TinyMp4(), "v.mp4"));
        Assert.Equal(HttpStatusCode.PaymentRequired, sixthVideo.StatusCode);
        Assert.Contains(LicenseService.MediaQuotaExhausted, await sixthVideo.Content.ReadAsStringAsync());

        for (var i = 6; i < 10; i++) ids.Add(await OpenCase(owner));
        Guid? firstPhoto = null;
        for (var i = 0; i < 10; i++)
        {
            var up = await Json(await owner.PostAsync($"/api/v1/cases/{ids[i]}/attachments", FileForm(TinyPng, "x.png")));
            firstPhoto ??= up.GetProperty("id").GetGuid();
        }
        var eleventh = await OpenCase(owner);
        var over = await owner.PostAsync($"/api/v1/cases/{eleventh}/attachments", FileForm(TinyPng, "x.png"));
        Assert.Equal(HttpStatusCode.PaymentRequired, over.StatusCode);
        Assert.Contains(LicenseService.MediaQuotaExhausted, await over.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/attachments/{firstPhoto}")).StatusCode);
        var still = await owner.PostAsync($"/api/v1/cases/{eleventh}/attachments", FileForm(TinyPng, "x.png"));
        Assert.Equal(HttpStatusCode.PaymentRequired, still.StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsync($"/api/v1/cases/{eleventh}/attachments", FileForm(TinyPng, "r.png", "receipt"))).StatusCode);

        var full = await PackageIdAsync(admin, 1, "core+media_survey");
        var (fullOwner, fullTenant) = await api.NewBusinessAsync();
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{fullTenant}/licenses", new { kind = "paid", packageId = full }));
        var fullCase = await OpenCase(fullOwner);
        Assert.Equal(HttpStatusCode.Created, (await fullOwner.PostAsync($"/api/v1/cases/{fullCase}/attachments", FileForm(TinyPng, "x.png"))).StatusCode);
    }

    [Fact]
    public async Task License_order_is_tenant_scoped_and_approve_is_once()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, displayName = "شاگرد", role = "technician" })).EnsureSuccessStatusCode();
        var (tech, _) = await api.LoginAsync(techMobile);

        var packageId = await PackageIdAsync(admin, 3, "core");
        using var denied = FileForm(TinyPng, "x.png", kind: "purchase", packageId: packageId);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsync("/api/v1/license/orders", denied)).StatusCode);

        using var form = FileForm(TinyPng, "x.png", kind: "purchase", packageId: packageId);
        var created = await Json(await owner.PostAsync("/api/v1/license/orders", form));
        var orderId = created.GetProperty("id").GetGuid();

        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/license/orders/{orderId}/receipt")).StatusCode);

        var noReason = await admin.PostAsJsonAsync($"/api/v1/admin/license-orders/{orderId}/reject", new { reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var results = await Task.WhenAll(
            admin.PostAsync($"/api/v1/admin/license-orders/{orderId}/approve", null),
            admin.PostAsync($"/api/v1/admin/license-orders/{orderId}/approve", null));
        var codes = results.Select(r => r.StatusCode).ToArray();
        Assert.Contains(HttpStatusCode.OK, codes);
        Assert.Contains(HttpStatusCode.Conflict, codes);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.Licenses.CountAsync(l => l.TenantId == tenantId && l.Kind == LicenseKinds.Paid && l.Note == "خرید با رسید"));
    }

    [Fact]
    public async Task Existing_license_rows_default_to_core_and_media_survey()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var id = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Licenses" ("Id", "TenantId", "Kind", "StartsAt", "EndsAt", "PriceRials", "CreatedAt")
            VALUES ({id}, {tenantId}, 'gift', {now}, {now.AddDays(1)}, 0, {now})
            """);
        var features = await db.Licenses.Where(l => l.Id == id).Select(l => l.Features).SingleAsync();
        Assert.Contains(LicenseFeatureCodes.Core, features);
        Assert.Contains(LicenseFeatureCodes.MediaSurvey, features);
    }

    [Fact]
    public async Task Survey_gift_backfill_is_idempotent_and_signup_alert_does_not_fail_signup()
    {
        var admin = await AdminAsync();
        var alertMobile = ArteApiFactory.NewMobile();
        List<Guid> paused = [];
        try
        {
            var saved = await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                supportPhone = "09120000000",
                bankCardNumber = "6037991000000001",
                bankCardHolderName = "آرته",
                signupAlertEnabled = true,
                signupAlertMobiles = new[] { alertMobile },
            });
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            var (owner, tenantId) = await api.NewBusinessAsync();
            Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/me")).StatusCode);
            // Doc 62: instant Arte-owner alert removed; digest job sends later.
            Assert.False(api.Sms.Keys.TryGetValue(alertMobile, out var keys) && keys.Contains(MessageKeys.SignupAlert));

            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            paused = await db.Tenants.Where(t => t.Id != tenantId && t.SurveyEnabled).Select(t => t.Id).ToListAsync();
            if (paused.Count > 0)
                await db.Tenants.Where(t => paused.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.SurveyEnabled, false));
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            var first = await LicenseService.BackfillSurveyGiftsAsync(db, clock.UtcNow, CancellationToken.None);
            var second = await LicenseService.BackfillSurveyGiftsAsync(db, clock.UtcNow, CancellationToken.None);
            Assert.Equal(1, first);
            Assert.Equal(0, second);
            var gift = await db.Licenses.SingleAsync(l => l.TenantId == tenantId && l.Note == LicenseService.SurveyGiftBackfillNote);
            Assert.Contains(LicenseFeatureCodes.MediaSurvey, gift.Features);
            Assert.Equal(LicenseKinds.Gift, gift.Kind);
        }
        finally
        {
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            if (paused.Count > 0)
                await db.Tenants.Where(t => paused.Contains(t.Id)).ExecuteUpdateAsync(s => s.SetProperty(t => t.SurveyEnabled, true));
            await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = false,
                signupAlertMobiles = Array.Empty<string>(),
            });
        }
    }

    [Fact]
    public void Addon_price_prorates_the_remaining_days_and_includes_a_future_period()
    {
        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var current = new License
        {
            Kind = LicenseKinds.Paid, StartsAt = now.AddDays(-60), EndsAt = now.AddDays(30),
            Features = [LicenseFeatureCodes.Core],
        };
        var future = new License
        {
            Kind = LicenseKinds.Paid, StartsAt = now.AddDays(30), EndsAt = now.AddDays(120),
            Features = [LicenseFeatureCodes.Core],
        };
        var prices = new Dictionary<(int, string), long>
        {
            [(3, LicensePricing.CoreProductKey)] = 100_000_000,
            [(3, LicensePricing.FullProductKey)] = 150_000_000,
        };
        var quote = LicenseAddonPricing.ForPeriods([(current, 3), (future, 3)], now, prices, addonMonthlyRials: 20_000_000);
        Assert.NotNull(quote);
        // 30/90 of 50_000_000 plus the whole future delta.
        Assert.Equal(50_000_000 + 16_666_667, quote!.FinalPriceRials);
    }

    [Fact]
    public void Access_runs_through_periods_queued_behind_the_live_one_but_not_across_a_gap()
    {
        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var live = now.AddDays(76);
        Assert.Equal(now.AddDays(196), LicensePolicy.CoveredUntil(live, [(live, now.AddDays(196))]));
        Assert.Equal(live, LicensePolicy.CoveredUntil(live, [(now.AddDays(90), now.AddDays(200))]));
    }
}
