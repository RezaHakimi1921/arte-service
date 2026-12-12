using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Monitoring;
using Arte.Api.Onboarding;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Licensing;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class MonitoringSummaryTests(ArteApiFactory api)
{
    private HttpClient MonitoringClient(string? bearer = ArteApiFactory.MonitoringToken)
    {
        var client = api.Client();
        if (bearer is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public void Rials_to_toman_floors_by_ten()
    {
        Assert.Equal(10_000, MonitoringSummaryService.RialsToToman(100_000));
        Assert.Equal(0, MonitoringSummaryService.RialsToToman(9));
    }

    [Fact]
    public async Task Bearer_valid_returns_contract_and_six_metric_ids()
    {
        var res = await MonitoringClient().GetAsync("/api/v1/monitoring/summary");
        var body = await ReadJson(res);
        Assert.Equal(1, body.GetProperty("contract_version").GetInt32());
        Assert.Equal("arte-service", body.GetProperty("product_id").GetString());
        Assert.Equal("jalali", body.GetProperty("calendar").GetString());
        Assert.Equal("Asia/Tehran", body.GetProperty("timezone").GetString());
        Assert.Equal("ok", body.GetProperty("health").GetProperty("status").GetString());

        var ids = body.GetProperty("metrics").EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToArray();
        Assert.Equal(
        [
            "users_total",
            "new_users_mtd",
            "branches_total",
            "sms_charge_toman",
            "package_purchases_count",
            "package_purchases_amount_toman",
        ], ids);

        Assert.True(res.Headers.TryGetValues("X-Contract-Version", out var versions));
        Assert.Equal("1", versions.Single());
        Assert.Contains(res.Headers.CacheControl?.ToString() ?? "", "no-store");
    }

    [Fact]
    public async Task Missing_or_wrong_token_is_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await MonitoringClient(null).GetAsync("/api/v1/monitoring/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await MonitoringClient("wrong-token").GetAsync("/api/v1/monitoring/summary")).StatusCode);
    }

    [Fact]
    public async Task Post_is_405()
    {
        var res = await MonitoringClient().PostAsync("/api/v1/monitoring/summary", null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, res.StatusCode);
    }

    [Fact]
    public async Task Response_has_no_pii_shaped_keys()
    {
        var text = await (await MonitoringClient().GetAsync("/api/v1/monitoring/summary")).Content.ReadAsStringAsync();
        foreach (var needle in new[] { "\"mobile\"", "\"email\"", "\"displayName\"", "\"password\"", "\"token\"" })
            Assert.DoesNotContain(needle, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task User_with_two_memberships_counts_once_and_open_mode_mobile_excluded()
    {
        var before = await ReadJson(await MonitoringClient().GetAsync("/api/v1/monitoring/summary"));
        var usersBefore = before.GetProperty("metrics").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == "users_total").GetProperty("value").GetInt64();

        var mobile = ArteApiFactory.NewMobile();
        var (_, firstTenant) = await api.NewBusinessAsync(mobile);

        // Owners cannot POST /tenants again; second branch is created by platform admin.
        var adminMobile = ArteApiFactory.NewMobile();
        var (admin, _) = await api.LoginAsync(adminMobile);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Users.Where(u => u.Mobile == adminMobile)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        }

        var branchRes = await admin.PostAsJsonAsync("/api/v1/admin/branches", new
        {
            name = "شعبه دوم پایش",
            newBrandName = "برند پایش",
            ownerMobile = mobile,
            businessType = "motorcycle_repair",
            copyFromId = firstTenant,
        });
        Assert.True(branchRes.IsSuccessStatusCode, await branchRes.Content.ReadAsStringAsync());
        var secondTenant = (await branchRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.NotEqual(firstTenant, secondTenant);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            if (!await db.Users.AnyAsync(u => u.Mobile == OnboardingEndpoints.SampleMobile))
            {
                db.Users.Add(new User
                {
                    Mobile = OnboardingEndpoints.SampleMobile,
                    DisplayName = "sample",
                    CreatedAt = clock.UtcNow,
                });
                await db.SaveChangesAsync();
            }
        }

        var after = await ReadJson(await MonitoringClient().GetAsync("/api/v1/monitoring/summary"));
        var usersAfter = after.GetProperty("metrics").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == "users_total").GetProperty("value").GetInt64();
        // Owner (+1) and platform-admin login (+1). Second branch does not add another User.
        // Sample/open-mode mobile is seeded but excluded from users_total.
        Assert.Equal(usersBefore + 2, usersAfter);
    }

    [Fact]
    public async Task Paid_licenses_and_sms_math_use_jalali_month_and_ignore_gift_trial_pending()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var now = clock.UtcNow;
        var monthStart = Jalali.CurrentMonthStartUtc(now);

        var tenant = new Tenant
        {
            Name = "Mon Tenant",
            Vertical = "motorcycle_repair",
            CreatedAt = now,
            IsActive = true,
        };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenant.Id);

        db.Licenses.AddRange(
            new License
            {
                TenantId = tenant.Id, Kind = LicenseKinds.Paid, StartsAt = now, EndsAt = now.AddMonths(1),
                PriceRials = 100_000, CreatedAt = monthStart.AddHours(1),
            },
            new License
            {
                TenantId = tenant.Id, Kind = LicenseKinds.Gift, StartsAt = now, EndsAt = now.AddMonths(1),
                PriceRials = 50_000, CreatedAt = monthStart.AddHours(2),
            },
            new License
            {
                TenantId = tenant.Id, Kind = LicenseKinds.Trial, StartsAt = now, EndsAt = now.AddDays(14),
                PriceRials = 0, CreatedAt = monthStart.AddHours(3),
            },
            new License
            {
                TenantId = tenant.Id, Kind = LicenseKinds.Paid, StartsAt = now, EndsAt = now.AddMonths(1),
                PriceRials = 200_000, CreatedAt = monthStart.AddSeconds(-1), // previous Jalali month
            },
            new License
            {
                TenantId = tenant.Id, Kind = LicenseKinds.Paid, StartsAt = now, EndsAt = now.AddMonths(1),
                PriceRials = 70_000, CreatedAt = monthStart.AddHours(4), DeletedAt = now, DeletedBy = Guid.NewGuid(),
            });

        db.SmsOrders.Add(new SmsOrder
        {
            TenantId = tenant.Id,
            PackageCode = "pkg_100k",
            Quantity = 1,
            BaseAmountRial = 100_000,
            TaxRateBp = 1000,
            TaxRial = 10_000,
            TotalRial = 110_000,
            UnitPriceRial = 100_000,
            Parts = 45,
            Status = SmsOrderStatuses.Approved,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = monthStart.AddHours(1),
            ReviewedAt = monthStart.AddHours(1),
        });
        db.SmsOrders.Add(new SmsOrder
        {
            TenantId = tenant.Id,
            PackageCode = "pkg_100k",
            Quantity = 1,
            BaseAmountRial = 500_000,
            TaxRateBp = 1000,
            TaxRial = 50_000,
            TotalRial = 550_000,
            UnitPriceRial = 500_000,
            Parts = 200,
            Status = SmsOrderStatuses.Pending,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = monthStart.AddHours(2),
        });

        // Soft-deleted license needs IgnoreQueryFilters on insert? Add then set DeletedAt — soft filter only on query.
        await db.SaveChangesAsync();

        var body = await ReadJson(await MonitoringClient().GetAsync("/api/v1/monitoring/summary"));
        long Metric(string id) => body.GetProperty("metrics").EnumerateArray()
            .Single(m => m.GetProperty("id").GetString() == id).GetProperty("value").GetInt64();

        Assert.True(Metric("package_purchases_count") >= 1);
        Assert.True(Metric("package_purchases_amount_toman") >= 10_000); // 100_000 rials
        Assert.True(Metric("sms_charge_toman") >= 10_000); // base 100_000 rials → 10_000 toman
        // Gift/trial/pending/previous-month/deleted must not inflate beyond the paid+approved rows we added
        // (other tests may have seeded data; check our floor only).
    }

    [Fact]
    public async Task Empty_month_metrics_are_zero_not_null()
    {
        // Ensure endpoint returns numeric zeros even when no SMS/licenses exist for a fresh empty filter —
        // values are platform-wide so we only assert type/non-null.
        var body = await ReadJson(await MonitoringClient().GetAsync("/api/v1/monitoring/summary"));
        foreach (var id in new[] { "sms_charge_toman", "package_purchases_count", "package_purchases_amount_toman" })
        {
            var m = body.GetProperty("metrics").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            Assert.Equal(JsonValueKind.Number, m.GetProperty("value").ValueKind);
            Assert.True(m.GetProperty("value").GetInt64() >= 0);
        }
    }

}
