using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

/// <summary>Doc 64 §4–§6: branded starter items; generics and packages stay put.</summary>
[Collection(ApiCollection.Name)]
public sealed class StandardCatalogBrandSeedTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Branded_car_items_seed_with_stable_ids_and_generics_untouched()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "car_repair",
            serviceKeys: ["oil.engine", "oil.filters", "elec.battery", "tire.replace", "car.engine", "car.brakes"]);
        var list = await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=car"));
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(items.Count, items.Select(i => i.GetProperty("id").GetGuid()).Distinct().Count());

        Assert.Contains(items, i => i.GetProperty("title").GetString() == "روغن موتور (لیتر)"
            && i.GetProperty("brand").ValueKind == JsonValueKind.Null);
        var iranol = items.Single(i => i.GetProperty("title").GetString() == "روغن موتور (لیتر) ایرانول");
        Assert.Equal("ایرانول", iranol.GetProperty("brand").GetString());
        Assert.Equal(new Guid("722bf99c-3a8b-5f87-a1e8-c055ccec195b"), iranol.GetProperty("id").GetGuid());

        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "سرکان"
            && i.GetProperty("title").GetString()!.StartsWith("فیلتر روغن"));
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "صبا باتری");
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "بارز");
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "NGK"
            && i.GetProperty("title").GetString()!.StartsWith("شمع"));
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "پارس لنت"
            && i.GetProperty("title").GetString()!.Contains("لنت ترمز جلو"));

        // Packages still point at generic lines, not branded siblings.
        var oilPkg = list.GetProperty("packages").EnumerateArray()
            .Single(p => p.GetProperty("title").GetString() == "تعویض روغن");
        Assert.Contains(oilPkg.GetProperty("lines").EnumerateArray(),
            l => l.GetProperty("item").GetProperty("title").GetString() == "روغن موتور (لیتر)"
                 && l.GetProperty("item").GetProperty("brand").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Motorcycle_seed_brands_and_hides_car_only_rows()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var moto = await Json(await owner.GetAsync("/api/v1/catalog/standard?vehicleKind=motorcycle"));
        var items = moto.GetProperty("items").EnumerateArray().ToList();
        Assert.DoesNotContain(items, i => i.GetProperty("brand").GetString() == "ایرانول");
        Assert.DoesNotContain(items, i => i.GetProperty("brand").GetString() == "بارز");
        Assert.Contains(items, i => i.GetProperty("title").GetString() == "روغن موتور"
            && i.GetProperty("brand").ValueKind == JsonValueKind.Null);
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "اسپیدی");
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "ایران یاسا");
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "DID"
            && i.GetProperty("title").GetString()!.StartsWith("زنجیر"));
        Assert.Contains(items, i => i.GetProperty("brand").GetString() == "NGK");
    }

    [Fact]
    public async Task Offered_keys_filter_brand_categories()
    {
        var (tiresOnly, _) = await api.NewBusinessAsync(businessType: "car_repair",
            serviceKeys: ["tire.replace"]);
        var tires = await Json(await tiresOnly.GetAsync("/api/v1/catalog/standard?vehicleKind=car"));
        Assert.Contains(tires.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("brand").GetString() == "بارز");
        Assert.DoesNotContain(tires.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("brand").GetString() == "ایرانول");
    }
}
