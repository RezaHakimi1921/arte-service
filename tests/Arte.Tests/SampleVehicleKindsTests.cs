using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Onboarding;
using Arte.Api.Sms;
using Arte.Core.Customers;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>ARTE-18: sample case asset kind must stay inside Tenant.VehicleKinds (or be skipped when empty).</summary>
[Collection(ApiCollection.Name)]
public sealed class SampleVehicleKindsTests
{
    private readonly ArteApiFactory _api;
    public SampleVehicleKindsTests(ArteApiFactory api) => _api = api;

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Client, Guid TenantId)> SignUpAsync(string[] serviceKeys, string ownerName = "مالک نمونه")
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var created = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName, serviceKeys, acquisitionSource = "instagram" });
        created.EnsureSuccessStatusCode();
        var tenantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, tenantId);
        return (client, tenantId);
    }

    [Fact]
    public void PickSampleAssetKind_respects_empty_and_allowed_sets()
    {
        Assert.Null(OnboardingEndpoints.PickSampleAssetKind([]));
        Assert.Null(OnboardingEndpoints.PickSampleAssetKind(null));
        Assert.Equal(AssetKinds.Motorcycle, OnboardingEndpoints.PickSampleAssetKind([AssetKinds.Motorcycle]));
        Assert.Equal(AssetKinds.Car, OnboardingEndpoints.PickSampleAssetKind([AssetKinds.Car, AssetKinds.Suv]));
        Assert.Equal(AssetKinds.Suv, OnboardingEndpoints.PickSampleAssetKind([AssetKinds.Suv, AssetKinds.Van]));
        Assert.Equal(AssetKinds.Car, OnboardingEndpoints.PickSampleAssetKind([AssetKinds.Car, AssetKinds.Motorcycle]));
        Assert.Equal(AssetKinds.Motorcycle, OnboardingEndpoints.PickSampleAssetKind([AssetKinds.Motorcycle, "not-a-kind"]));
    }

    [Fact]
    public async Task Experimental_only_signup_skips_sample_even_with_SampleData_on()
    {
        await using var factory = _api.WithWebHostBuilder(b => b.UseSetting("Onboarding:SampleData", "true"));
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var mobile = ArteApiFactory.NewMobile();
        (await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile })).EnsureSuccessStatusCode();
        var code = factory.Services.GetRequiredService<FakeSmsProvider>().Sent[mobile]["code"];
        var session = await (await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { mobile, code })).Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());

        var created = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "رضا آزمایشی", serviceKeys = new[] { "glass.replace" }, acquisitionSource = "other", acquisitionOther = "نمایشگاه" });
        created.EnsureSuccessStatusCode();
        var tenantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, tenantId);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal(JsonValueKind.Null, me.GetProperty("business").GetProperty("sampleCaseId").ValueKind);
        Assert.Empty(me.GetProperty("business").GetProperty("vehicleKinds").EnumerateArray());
        Assert.True(me.GetProperty("business").GetProperty("serviceProfile").GetProperty("configured").GetBoolean());

        var sample = await Json(await client.PostAsync("/api/v1/onboarding/sample", null));
        Assert.Equal(JsonValueKind.Null, sample.GetProperty("caseId").ValueKind);

        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/v1/cases")).GetArrayLength());
    }

    [Fact]
    public async Task Sample_asset_kind_is_motorcycle_for_moto_profile()
    {
        var (owner, _) = await SignUpAsync(["moto.periodic", "moto.brakes"]);
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(AssetKinds.Motorcycle, c.GetProperty("asset").GetProperty("kind").GetString());
        Assert.Equal("هوندا CG 125", c.GetProperty("asset").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Sample_asset_kind_is_car_for_car_profile()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "car.brakes"]);
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(AssetKinds.Car, c.GetProperty("asset").GetProperty("kind").GetString());
        Assert.Equal("پژو ۲۰۶", c.GetProperty("asset").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Sample_asset_kind_stays_inside_multi_vehicle_kinds()
    {
        var (owner, _) = await SignUpAsync(["car.engine", "moto.periodic", "oil.periodic"]);
        var me = await owner.GetFromJsonAsync<JsonElement>("/api/v1/me");
        var allowed = me.GetProperty("business").GetProperty("vehicleKinds").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
        var id = (await Json(await owner.PostAsync("/api/v1/onboarding/sample", null))).GetProperty("caseId").GetGuid();
        var kind = (await Json(await owner.GetAsync($"/api/v1/cases/{id}"))).GetProperty("asset").GetProperty("kind").GetString()!;
        Assert.Contains(kind, allowed);
    }
}
