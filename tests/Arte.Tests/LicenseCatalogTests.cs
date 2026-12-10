using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class LicenseCatalogTests(ArteApiFactory api)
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
    public async Task Seed_creates_products_and_packages_and_turns_legacy_plans_off()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(2, await db.LicenseProducts.CountAsync());
        Assert.Equal(10, await db.LicensePackages.CountAsync(p => p.IsActiveForPurchase));
        Assert.Equal(0, await db.Plans.CountAsync(p => p.IsActive));
    }

    [Fact]
    public async Task Admin_can_edit_product_price_and_build_a_discounted_package()
    {
        var admin = await AdminAsync();
        var products = (await Json(await admin.GetAsync("/api/v1/admin/license-products"))).EnumerateArray().ToList();
        var core = products.Single(p => p.GetProperty("code").GetString() == LicenseFeatureCodes.Core);
        var addon = products.Single(p => p.GetProperty("code").GetString() == LicenseFeatureCodes.MediaSurvey);

        var patched = await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-products/{core.GetProperty("id").GetGuid()}",
            new { monthlyPriceRials = 3_500_000L * 10 }));
        Assert.Equal(35_000_000, patched.GetProperty("monthlyPriceRials").GetInt64());

        // Restore so later tests keep the seeded list price.
        await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/license-products/{core.GetProperty("id").GetGuid()}",
            new { monthlyPriceRials = 4_000_000L * 10 }));

        var created = await Json(await admin.PostAsJsonAsync("/api/v1/admin/license-packages", new
        {
            name = "پایه آزمایشی دوماهه",
            months = 1,
            finalPriceRials = 3_000_000L * 10,
            showOnSite = false,
            isActiveForPurchase = false,
            productIds = new[] { core.GetProperty("id").GetGuid() },
        }));
        Assert.Equal(40_000_000, created.GetProperty("listPriceRials").GetInt64());
        Assert.Equal(30_000_000, created.GetProperty("finalPriceRials").GetInt64());
        Assert.Equal(25, created.GetProperty("discountPercent").GetInt32());
        Assert.Equal("core", created.GetProperty("productKey").GetString());

        // Addon alone is refused; final above list is refused; unknown code on product create is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/license-packages", new
        {
            name = "فقط افزونه", months = 1, finalPriceRials = 1, productIds = new[] { addon.GetProperty("id").GetGuid() },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/license-packages", new
        {
            name = "گران", months = 1, finalPriceRials = 99_000_000L * 10,
            productIds = new[] { core.GetProperty("id").GetGuid() },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/admin/license-products",
            new { code = "invented", nameFa = "اختراع", monthlyPriceRials = 1 })).StatusCode);
    }

    [Fact]
    public async Task Non_admin_cannot_touch_the_license_catalog()
    {
        var (owner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/license-products")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/license-packages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/v1/admin/license-packages",
            new { name = "x", months = 1, finalPriceRials = 1, productIds = Array.Empty<Guid>() })).StatusCode);
    }

    [Fact]
    public async Task Active_purchase_clash_on_same_product_key_and_months_is_rejected()
    {
        var admin = await AdminAsync();
        var coreId = (await Json(await admin.GetAsync("/api/v1/admin/license-products"))).EnumerateArray()
            .Single(p => p.GetProperty("code").GetString() == LicenseFeatureCodes.Core).GetProperty("id").GetGuid();

        var clash = await admin.PostAsJsonAsync("/api/v1/admin/license-packages", new
        {
            name = "تکراری پایه یک‌ماهه",
            months = 1,
            finalPriceRials = 4_000_000L * 10,
            isActiveForPurchase = true,
            productIds = new[] { coreId },
        });
        Assert.Equal(HttpStatusCode.BadRequest, clash.StatusCode);
        Assert.Contains("productIds", await clash.Content.ReadAsStringAsync());
    }
}
