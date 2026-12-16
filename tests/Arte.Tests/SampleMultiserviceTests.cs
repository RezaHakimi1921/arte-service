using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Customers;
using Arte.Core.Tenancy;

namespace Arte.Tests;

/// <summary>
/// ARTE-19: intro sample RequestedServices come from selected catalog TitleFa labels compatible with
/// the sample asset kind; experimental-only profiles hide any vehicle sample.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SampleMultiserviceTests
{
    private readonly ArteApiFactory _api;
    public SampleMultiserviceTests(ArteApiFactory api) => _api = api;

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Client, Guid TenantId)> SignUpAsync(string[] serviceKeys, string businessType = "motorcycle_repair", string ownerName = "مالک چندخدمت")
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var created = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName, businessType, serviceKeys, acquisitionSource = "instagram" });
        created.EnsureSuccessStatusCode();
        var tenantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, tenantId);
        return (client, tenantId);
    }

    private static string[] Requested(JsonElement caseJson) =>
        caseJson.GetProperty("requestedServices").EnumerateArray().Select(x => x.GetString()!).ToArray();

    [Fact]
    public void CompatibleOfferedForAsset_filters_caps_and_skips_experimental()
    {
        var car = ServiceCatalog.CompatibleOfferedForAsset(
            ["car.engine", "car.brakes", "oil.engine", "moto.periodic", "glass.replace"], AssetKinds.Car);
        Assert.Equal(["موتور", "ترمز", "روغن موتور"], car.Select(s => s.TitleFa));
        Assert.DoesNotContain(car, s => s.Key == "moto.periodic");
        Assert.DoesNotContain(car, s => s.Key == "glass.replace");

        var moto = ServiceCatalog.CompatibleOfferedForAsset(
            ["car.engine", "moto.periodic", "moto.brakes", "oil.engine"], AssetKinds.Motorcycle);
        Assert.Equal(["روغن موتور", "سرویس دوره‌ای موتور", "ترمز موتور"], moto.Select(s => s.TitleFa));

        Assert.Empty(ServiceCatalog.CompatibleOfferedForAsset(["glass.replace"], AssetKinds.Car));
        Assert.Empty(ServiceCatalog.CompatibleOfferedForAsset(null, AssetKinds.Car));
        Assert.Single(ServiceCatalog.CompatibleOfferedForAsset(["car.brakes"], AssetKinds.Car));
    }

    [Fact]
    public async Task Sample_lists_multiple_compatible_car_catalog_titles()
    {
        var keys = new[] { "car.engine", "car.brakes", "oil.engine" };
        var (owner, _) = await SignUpAsync(keys, "car_repair");
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(AssetKinds.Car, c.GetProperty("asset").GetProperty("kind").GetString());
        var requested = Requested(c);
        Assert.True(requested.Length >= 2, $"expected several car services, got: {string.Join(",", requested)}");
        Assert.Contains("موتور", requested);
        Assert.Contains("ترمز", requested);
        Assert.Contains("روغن موتور", requested);
        // Never invent intake free-text or moto-only labels.
        Assert.DoesNotContain("تعویض روغن", requested);
        Assert.DoesNotContain("تنظیم و روغن‌کاری زنجیر", requested);
        Assert.DoesNotContain("سرویس دوره‌ای موتور", requested);
    }

    [Fact]
    public async Task Sample_lists_multiple_compatible_motorcycle_catalog_titles()
    {
        var keys = new[] { "moto.periodic", "moto.brakes", "moto.engine" };
        var (owner, _) = await SignUpAsync(keys);
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(AssetKinds.Motorcycle, c.GetProperty("asset").GetProperty("kind").GetString());
        var requested = Requested(c);
        Assert.Equal(3, requested.Length);
        Assert.Contains("سرویس دوره‌ای موتور", requested);
        Assert.Contains("ترمز موتور", requested);
        Assert.Contains("موتور موتورسیکلت", requested);
        Assert.DoesNotContain("تعویض لنت جلو", requested);
    }

    [Fact]
    public async Task Multi_kind_sample_only_uses_services_compatible_with_picked_kind()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "moto.periodic", "oil.periodic"], "multi");
        var me = await owner.GetFromJsonAsync<JsonElement>("/api/v1/me");
        var allowed = me.GetProperty("business").GetProperty("vehicleKinds").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
        Assert.Contains(AssetKinds.Car, allowed);
        Assert.Contains(AssetKinds.Motorcycle, allowed);

        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        var kind = c.GetProperty("asset").GetProperty("kind").GetString()!;
        Assert.Contains(kind, allowed);
        Assert.Equal(AssetKinds.Car, kind); // PickSampleAssetKind prefers car family when both exist

        var requested = Requested(c);
        Assert.DoesNotContain("سرویس دوره‌ای موتور", requested);
        Assert.Contains("موتور", requested); // car.engine
        Assert.Contains("بازدید و سرویس دوره‌ای", requested); // oil.periodic (car+moto)
    }

    [Fact]
    public async Task Scarcity_one_compatible_service_does_not_invent_a_second()
    {
        var (owner, _) = await SignUpAsync(["car.brakes"], "car_repair");
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var requested = Requested(await Json(await owner.GetAsync($"/api/v1/cases/{id}")));
        Assert.Equal(["ترمز"], requested);
    }

    [Fact]
    public async Task Experimental_keys_are_rejected_at_signup()
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var created = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "مالک آزمایشی", businessType = "multi",
            serviceKeys = new[] { "glass.replace", "appl.repair" }, acquisitionSource = "instagram",
        });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, created.StatusCode);
    }

    [Fact]
    public async Task Saving_services_strips_experimental_and_keeps_real_ones()
    {
        var (owner, _) = await SignUpAsync(["moto.periodic", "moto.brakes"]);
        var res = await owner.PutAsJsonAsync("/api/v1/settings/business",
            new { offeredServiceKeys = new[] { "moto.periodic", "glass.replace" } });
        res.EnsureSuccessStatusCode();
        var saved = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("خدمات حوزه‌های آزمایشی از فهرست حذف شدند.", saved.GetProperty("notice").GetString());
        Assert.Equal(1, saved.GetProperty("offeredServiceKeys").GetArrayLength());
        Assert.Equal("moto.periodic", saved.GetProperty("offeredServiceKeys")[0].GetString());
    }
}
