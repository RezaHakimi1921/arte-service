using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SettingsCatalogTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> Intake(HttpClient c, string mobile) =>
        c.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "مشتری", request = "سرویس", motorType = "geared",
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
        });

    [Fact]
    public async Task Turning_checklists_off_gives_new_cases_none()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await Json(await owner.PutAsJsonAsync("/api/v1/settings/business", new { checklistsEnabled = false }));
        var id = (await Json(await Intake(owner, ArteApiFactory.NewMobile()))).GetProperty("id").GetGuid();
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(0, detail.GetProperty("checklist").GetArrayLength());
    }

    [Fact]
    public async Task Renaming_an_acquisition_source_moves_its_customers_in_this_business_only()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var mine = ArteApiFactory.NewMobile();
        var theirs = ArteApiFactory.NewMobile();
        foreach (var (c, m) in new[] { (owner, mine), (other, theirs) })
        {
            await Json(await c.PutAsJsonAsync("/api/v1/settings/acquisition-sources", new { items = new[] { "تابلو", "دوست" } }));
            await Json(await c.PostAsJsonAsync("/api/v1/customers", new { mobile = m, fullName = "مشتری", acquisitionSource = "تابلو" }));
        }

        await Json(await owner.PutAsJsonAsync("/api/v1/settings/acquisition-sources",
            new { items = new[] { "تابلوی مغازه", "دوست" }, renameFrom = "تابلو", renameTo = "تابلوی مغازه" }));

        Assert.Equal("تابلوی مغازه", await SourceOf(owner, mine));
        Assert.Equal("تابلو", await SourceOf(other, theirs));
    }

    private static async Task<string?> SourceOf(HttpClient c, string mobile) =>
        (await Json(await c.GetAsync($"/api/v1/customers/lookup?mobile={mobile}"))).GetProperty("acquisitionSource").GetString();

    [Fact]
    public async Task A_starter_part_used_in_quick_intake_becomes_the_shops_own_item()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var std = (await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=car")))
            .GetProperty("items").EnumerateArray().First(i => i.GetProperty("kind").GetString() == "part")
            .GetProperty("id").GetGuid();

        await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "مشتری",
            newAsset = new { title = "پژو ۲۰۶", kind = "car" },
            serviceKeys = new[] { "oil.engine" },
            items = new[] { new { standardItemId = std, qty = 1, unitPriceRials = 500_000 } },
        }));

        var rows = await Json(await owner.GetAsync("/api/v1/catalog?kind=part"));
        var row = rows.EnumerateArray().Single(r => r.GetProperty("standardItemId").ValueKind == JsonValueKind.String
            && r.GetProperty("standardItemId").GetGuid() == std);
        Assert.Equal(500_000, row.GetProperty("defaultPriceRials").GetInt64());
    }
}
