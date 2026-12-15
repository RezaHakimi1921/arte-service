using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Customers;

namespace Arte.Tests;

/// <summary>
/// ARTE-20: after OfferedServiceKeys change, the intro sample leaves the active view (soft delete)
/// so /me and a later EnsureSample never keep a stale Asset.Kind / RequestedServices.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SampleRebuildTests
{
    private readonly ArteApiFactory _api;
    public SampleRebuildTests(ArteApiFactory api) => _api = api;

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Client, Guid TenantId)> SignUpAsync(string[] serviceKeys)
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var created = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "مالک بازسازی نمونه", serviceKeys, acquisitionSource = "instagram" });
        created.EnsureSuccessStatusCode();
        var tenantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, tenantId);
        return (client, tenantId);
    }

    private static async Task<Guid?> SampleCaseIdFromMe(HttpClient client)
    {
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me");
        var prop = me.GetProperty("business").GetProperty("sampleCaseId");
        return prop.ValueKind == JsonValueKind.Null ? null : prop.GetGuid();
    }

    private static string[] Requested(JsonElement caseJson) =>
        caseJson.GetProperty("requestedServices").EnumerateArray().Select(x => x.GetString()!).ToArray();

    [Fact]
    public async Task Car_to_motorcycle_retires_old_sample_and_builds_compatible_one()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "car.brakes"]);
        var oldId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.Equal(AssetKinds.Car, (await Json(await owner.GetAsync($"/api/v1/cases/{oldId}"))).GetProperty("asset").GetProperty("kind").GetString());
        Assert.Equal(oldId, await SampleCaseIdFromMe(owner));

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "moto.periodic", "moto.brakes" } }))
            .EnsureSuccessStatusCode();

        Assert.Null(await SampleCaseIdFromMe(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{oldId}")).StatusCode);

        var freshId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.NotEqual(oldId, freshId);
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{freshId}"));
        Assert.Equal(AssetKinds.Motorcycle, c.GetProperty("asset").GetProperty("kind").GetString());
        var requested = Requested(c);
        Assert.Contains("سرویس دوره‌ای موتور", requested);
        Assert.Contains("ترمز موتور", requested);
        Assert.DoesNotContain("موتور", requested); // car.engine title must not linger
        Assert.Equal(freshId, await SampleCaseIdFromMe(owner));
    }

    [Fact]
    public async Task Motorcycle_to_car_retires_old_sample_and_builds_compatible_one()
    {
        var (owner, _) = await SignUpAsync(["moto.periodic", "moto.brakes"]);
        var oldId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "car.engine", "oil.engine" } }))
            .EnsureSuccessStatusCode();

        Assert.Null(await SampleCaseIdFromMe(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{oldId}")).StatusCode);

        var freshId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.NotEqual(oldId, freshId);
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{freshId}"));
        Assert.Equal(AssetKinds.Car, c.GetProperty("asset").GetProperty("kind").GetString());
        Assert.Contains("موتور", Requested(c));
        Assert.Contains("روغن موتور", Requested(c));
        Assert.DoesNotContain("سرویس دوره‌ای موتور", Requested(c));
    }

    [Fact]
    public async Task Same_kind_service_change_retires_sample_and_rebuilds_requested_services()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "car.brakes"]);
        var oldId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.Equal(["موتور", "ترمز"], Requested(await Json(await owner.GetAsync($"/api/v1/cases/{oldId}"))));

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "car.engine", "oil.engine", "elec.battery" } }))
            .EnsureSuccessStatusCode();

        Assert.Null(await SampleCaseIdFromMe(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{oldId}")).StatusCode);

        var freshId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.NotEqual(oldId, freshId);
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{freshId}"));
        Assert.Equal(AssetKinds.Car, c.GetProperty("asset").GetProperty("kind").GetString());
        var requested = Requested(c);
        Assert.Equal(["موتور", "روغن موتور", "تست/تعویض باتری"], requested);
        Assert.DoesNotContain("ترمز", requested);
        Assert.Equal(freshId, await SampleCaseIdFromMe(owner));
    }

    [Fact]
    public async Task Switching_to_experimental_only_clears_sample_and_post_returns_null()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "car.brakes"]);
        var oldId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "glass.replace" } }))
            .EnsureSuccessStatusCode();

        Assert.Null(await SampleCaseIdFromMe(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{oldId}")).StatusCode);
        var sample = await Json(await owner.PostAsync("/api/v1/onboarding/sample", null));
        Assert.Equal(JsonValueKind.Null, sample.GetProperty("caseId").ValueKind);
        Assert.Equal(0, (await owner.GetFromJsonAsync<JsonElement>("/api/v1/cases")).GetArrayLength());
    }

    [Fact]
    public async Task Unrelated_business_settings_without_offered_keys_keep_live_sample()
    {
        var (owner, _) = await SignUpAsync(["moto.periodic", "moto.brakes"]);
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireAssigneeOnIntake = false, address = "خیابان تست" }))
            .EnsureSuccessStatusCode();

        Assert.Equal(id, await SampleCaseIdFromMe(owner));
        var again = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        Assert.Equal(id, again);
    }

    [Fact]
    public async Task Real_case_survives_sample_retirement_on_profile_change()
    {
        var (owner, _) = await SignUpAsync(["moto.periodic", "moto.brakes"]);
        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireAssigneeOnIntake = false })).EnsureSuccessStatusCode();
        var sampleId = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();

        var real = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            customerName = "مشتری واقعی",
            request = "تعمیر واقعی",
            newAsset = new { kind = AssetKinds.Motorcycle, title = "موتور واقعی", identifier = "111-22222" },
            requestedServices = new[] { "سرویس دوره‌ای" },
        }));
        var realId = real.GetProperty("id").GetGuid();

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "car.engine", "car.brakes" } }))
            .EnsureSuccessStatusCode();

        Assert.Null(await SampleCaseIdFromMe(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{sampleId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/cases/{realId}")).StatusCode);
    }
}
