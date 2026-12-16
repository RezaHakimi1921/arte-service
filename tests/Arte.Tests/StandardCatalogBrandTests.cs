using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 64 §6: Brand field, per-shop hide, isolation, price survives disable/enable.</summary>
[Collection(ApiCollection.Name)]
public sealed class StandardCatalogBrandTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return res.StatusCode == HttpStatusCode.NoContent ? default : await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement Item(JsonElement list, string title) =>
        list.GetProperty("items").EnumerateArray().First(i => i.GetProperty("title").GetString() == title);

    private static async Task<Guid> OpenCase(HttpClient owner) =>
        (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "علی", reportedProblems = new[] { "روشن نمی‌شود" },
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();

    [Fact]
    public async Task Standard_list_exposes_brand_and_seed_ids_stay_unique()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var list = await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle"));
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.NotEmpty(items);
        Assert.Equal(items.Count, items.Select(i => i.GetProperty("id").GetGuid()).Distinct().Count());
        Assert.True(items.All(i => i.TryGetProperty("brand", out _)));
        Assert.True(items.All(i => i.GetProperty("enabled").GetBoolean()));
    }

    [Fact]
    public async Task Hide_standard_item_is_per_shop_and_keeps_price()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var oilId = Item(await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle")), "روغن موتور")
            .GetProperty("id").GetGuid();

        var caseId = await OpenCase(owner);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { standardItemId = oilId, unitPriceRials = 5_500_000 }));
        Assert.Equal(5_500_000,
            Item(await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle")), "روغن موتور")
                .GetProperty("priceRials").GetInt64());

        var hide = await owner.PutAsJsonAsync($"/api/v1/catalog/standard/{oilId}/visibility", new { enabled = false });
        Assert.Equal(HttpStatusCode.OK, hide.StatusCode);

        var after = await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle"));
        Assert.DoesNotContain(after.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == oilId);

        var managed = await Json(await owner.GetAsync("/api/v1/catalog/standard?manage=true"));
        var hidden = managed.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == oilId);
        Assert.False(hidden.GetProperty("enabled").GetBoolean());
        Assert.Equal(5_500_000, hidden.GetProperty("priceRials").GetInt64());

        // Other shop still sees it, without our price.
        var theirs = await Json(await other.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle"));
        Assert.Contains(theirs.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == oilId);
        Assert.Equal(JsonValueKind.Null, Item(theirs, "روغن موتور").GetProperty("priceRials").ValueKind);

        // Cannot add while hidden.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items", new { standardItemId = oilId, unitPriceRials = 1 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await owner.PutAsJsonAsync($"/api/v1/catalog/standard/{oilId}/visibility", new { enabled = true })).StatusCode);
        Assert.Equal(5_500_000,
            Item(await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle")), "روغن موتور")
                .GetProperty("priceRials").GetInt64());
    }

    [Fact]
    public async Task Visibility_requires_permission_and_unknown_id_is_404()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var oilId = Item(await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle")), "روغن موتور")
            .GetProperty("id").GetGuid();

        var staffMobile = ArteApiFactory.NewMobile();
        await owner.PostAsJsonAsync("/api/v1/staff", new
        {
            mobile = staffMobile, displayName = "کارگر", role = "technician", permissions = new[] { "cases.work" },
        });
        var (staff, _) = await api.LoginAsync(staffMobile);
        await ArteApiFactory.SelectAsync(staff, tenantId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await staff.PutAsJsonAsync($"/api/v1/catalog/standard/{oilId}/visibility", new { enabled = false })).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PutAsJsonAsync($"/api/v1/catalog/standard/{Guid.NewGuid()}/visibility", new { enabled = false })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_set_brand_on_standard_item()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (admin, _) = await api.LoginAsync(mobile);
        await using (var scope = api.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Users.Where(u => u.Mobile == mobile)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));

        var title = $"باتری تست {Guid.NewGuid():N}"[..18];
        var id = (await Json(await admin.PostAsJsonAsync("/api/v1/admin/standard-catalog/items", new
        {
            kind = "part", title, category = "برق", brand = "صبا باتری", vehicleKinds = new[] { "motorcycle" },
        }))).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PatchAsJsonAsync($"/api/v1/admin/standard-catalog/items/{id}", new { brand = "سپاهان" })).StatusCode);

        var (owner, _) = await api.NewBusinessAsync();
        var row = (await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle")))
            .GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal("سپاهان", row.GetProperty("brand").GetString());
    }

    [Fact]
    public async Task Offered_service_keys_narrow_standard_categories()
    {
        // tire.replace → domain tires → category چرخ (+ always labor); not full motorcycle parts.
        var (owner, _) = await api.NewBusinessAsync(businessType: "motorcycle_repair",
            serviceKeys: ["tire.replace"]);
        var list = await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle"));
        var cats = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("category").GetString()).Distinct().ToHashSet();
        Assert.Contains("چرخ", cats);
        Assert.Contains("اجرت و خدمات", cats);
        Assert.DoesNotContain("انتقال قدرت", cats);
    }
}
