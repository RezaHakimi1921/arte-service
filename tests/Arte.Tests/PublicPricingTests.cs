using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class PublicPricingTests(ArteApiFactory api)
{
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

    [Fact]
    public async Task Public_pricing_lists_site_packages_and_comparison_without_auth()
    {
        var anon = api.Client();
        var body = await Json(await anon.GetAsync("/api/v1/public/pricing"));
        var packages = body.GetProperty("packages").EnumerateArray().ToList();
        Assert.Contains(packages, p => p.GetProperty("productKey").GetString() == LicensePricing.CoreProductKey
            && p.GetProperty("months").GetInt32() == 12);
        Assert.Contains(packages, p => p.GetProperty("productKey").GetString() == LicensePricing.FullProductKey);

        var annualFull = packages.Single(p => p.GetProperty("months").GetInt32() == 12
            && p.GetProperty("productKey").GetString() == LicensePricing.FullProductKey);
        Assert.Equal(3.5m, annualFull.GetProperty("freeMonths").GetDecimal());

        var comparison = body.GetProperty("comparison").EnumerateArray().ToList();
        Assert.True(comparison.Count >= 9);
        Assert.Contains(comparison, r => r.GetProperty("title").GetString() == "نظرسنجی مشتری"
            && r.GetProperty("coreValue").GetString() == "✗"
            && r.GetProperty("fullValue").GetString() == "✓");
    }

    [Fact]
    public async Task Admin_can_edit_comparison_row_and_non_admin_is_forbidden()
    {
        var admin = await AdminAsync();
        var rows = (await Json(await admin.GetAsync("/api/v1/admin/license-comparison"))).EnumerateArray().ToList();
        var row = rows.First();
        var patched = await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-comparison/{row.GetProperty("id").GetGuid()}",
            new { freeValue = "۲۰ پرونده" }));
        Assert.Equal("۲۰ پرونده", patched.GetProperty("freeValue").GetString());

        // Restore seed text for later public tests in the same DB.
        await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-comparison/{row.GetProperty("id").GetGuid()}",
            new { freeValue = row.GetProperty("freeValue").GetString() }));

        var (owner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/license-comparison")).StatusCode);
    }

    [Fact]
    public async Task Package_without_show_on_site_is_hidden_from_public_but_visible_in_panel()
    {
        var admin = await AdminAsync();
        var pkgs = (await Json(await admin.GetAsync("/api/v1/admin/license-packages"))).EnumerateArray().ToList();
        var target = pkgs.First(p => p.GetProperty("months").GetInt32() == 1
            && p.GetProperty("productKey").GetString() == LicensePricing.CoreProductKey);
        var id = target.GetProperty("id").GetGuid();

        await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-packages/{id}", new { showOnSite = false }));
        try
        {
            var publicPkgs = (await Json(await api.Client().GetAsync("/api/v1/public/pricing"))).GetProperty("packages").EnumerateArray();
            Assert.DoesNotContain(publicPkgs, p => p.GetProperty("id").GetGuid() == id);

            var (owner, _) = await api.NewBusinessAsync();
            var panel = await Json(await owner.GetAsync("/api/v1/license"));
            Assert.Contains(panel.GetProperty("packages").EnumerateArray(), p => p.GetProperty("id").GetGuid() == id);
        }
        finally
        {
            await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-packages/{id}", new { showOnSite = true }));
        }
    }
}

public sealed class LicensePricingMathTests
{
    [Fact]
    public void Free_months_floors_to_half_month()
    {
        // Full annual: list 6M×12 toman → rials; final 50M toman (doc 49 example → 3.5).
        Assert.Equal(3.5m, LicensePricing.FreeMonthsEquivalent(72_000_000L * 10, 50_000_000L * 10, 12));
        Assert.Null(LicensePricing.FreeMonthsEquivalent(40_000_000L * 10, 40_000_000L * 10, 12));
        Assert.Null(LicensePricing.FreeMonthsEquivalent(4_000_000L * 10, 3_900_000L * 10, 1)); // under 0.5 month
    }

    [Fact]
    public void Discount_percent_rounds_away_from_zero()
    {
        Assert.Equal(25, LicensePricing.DiscountPercent(40_000_000, 30_000_000));
        Assert.Equal(0, LicensePricing.DiscountPercent(10, 10));
    }
}
