using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Tenancy;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class TenantOfferedServicesTests
{
    private readonly ArteApiFactory _api;
    public TenantOfferedServicesTests(ArteApiFactory api) => _api = api;

    private static readonly string[] MotoKeys = ["moto.periodic", "moto.brakes"];
    private static readonly string[] CarKeys = ["car.engine", "car.brakes"];

    [Fact]
    public async Task Catalog_is_readable_after_login()
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var res = await client.GetAsync("/api/v1/service-catalog");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("domains").GetArrayLength() >= 8);
        Assert.True(json.GetProperty("services").GetArrayLength() >= 10);
    }

    [Fact]
    public async Task Signup_requires_at_least_one_service_and_persists_profile()
    {
        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "علی رضایی" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "علی رضایی", serviceKeys = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "علی رضایی", serviceKeys = new[] { "not.a.key" } })).StatusCode);
        var dupSignup = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "علی رضایی", serviceKeys = new[] { "moto.periodic", "moto.periodic" } });
        Assert.Equal(HttpStatusCode.BadRequest, dupSignup.StatusCode);
        Assert.Contains("تکراری", await dupSignup.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var created = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "علی رضایی", serviceKeys = MotoKeys, acquisitionSource = "instagram" });
        created.EnsureSuccessStatusCode();
        var tenantId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, tenantId);

        var me = await (await client.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>();
        var business = me.GetProperty("business");
        Assert.Equal(BusinessTypes.MotorcycleRepair, business.GetProperty("businessType").GetString());
        Assert.Contains("motorcycle", business.GetProperty("vehicleKinds").EnumerateArray().Select(x => x.GetString()));
        Assert.True(business.GetProperty("serviceProfile").GetProperty("configured").GetBoolean());
        Assert.Equal(2, business.GetProperty("offeredServiceKeys").GetArrayLength());
        Assert.Contains("موتور", business.GetProperty("serviceProfile").GetProperty("summary").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_can_update_offered_services_with_permission_and_isolates_tenants()
    {
        var (owner, tenantA) = await _api.NewBusinessAsync();
        var (other, _) = await _api.NewBusinessAsync();

        var denied = await other.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = CarKeys });
        // other already has settings.manage on their own tenant — changing their own keys is OK; isolation is about reading A's data.
        denied.EnsureSuccessStatusCode();

        var aBefore = await (await owner.GetAsync("/api/v1/settings/business")).Content.ReadFromJsonAsync<JsonElement>();
        var aKeys = aBefore.GetProperty("offeredServiceKeys").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.DoesNotContain("car.engine", aKeys);

        var noPerm = await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, noPerm.StatusCode);
        var dupSettings = await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "car.engine", "car.engine" } });
        Assert.Equal(HttpStatusCode.BadRequest, dupSettings.StatusCode);
        Assert.Contains("تکراری", await dupSettings.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var ok = await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = CarKeys.Concat(MotoKeys).ToArray() });
        ok.EnsureSuccessStatusCode();
        var saved = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(saved.GetProperty("serviceProfile").GetProperty("configured").GetBoolean());
        Assert.Contains("car", saved.GetProperty("vehicleKinds").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("motorcycle", saved.GetProperty("vehicleKinds").EnumerateArray().Select(x => x.GetString()));

        // Staff without settings.manage cannot change the catalog.
        var staffMobile = ArteApiFactory.NewMobile();
        await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = staffMobile, displayName = "کارگر", role = "technician", permissions = new[] { "cases.work" } });
        var (staff, _) = await _api.LoginAsync(staffMobile);
        await ArteApiFactory.SelectAsync(staff, tenantA);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = MotoKeys })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/v1/settings/business")).StatusCode);
    }

    [Fact]
    public async Task Intake_categories_exclude_experimental_and_respect_vehicle_kind()
    {
        var catsCar = ServiceCatalog.IntakeCategoriesFor(["car.brakes", "glass.replace", "road.assist"], "car");
        Assert.NotNull(catsCar);
        Assert.Contains("ترمز", catsCar!);
        Assert.DoesNotContain("بدنه", catsCar!); // glass is experimental → no intake categories

        var catsMoto = ServiceCatalog.IntakeCategoriesFor(["car.brakes", "moto.brakes"], "motorcycle");
        Assert.Contains("ترمز", catsMoto!);
        // car.brakes is car-only so it should not unlock moto categories beyond what moto.brakes provides
        Assert.Single(catsMoto!);

        Assert.Null(ServiceCatalog.IntakeCategoriesFor(null, "car"));
    }

    [Fact]
    public async Task Experimental_only_selection_does_not_invent_motorcycle_vehicle_kinds()
    {
        Assert.Empty(ServiceCatalog.VehicleKindsFor(["glass.replace"]));
        Assert.Empty(ServiceCatalog.VehicleKindsFor(["appl.repair"]));
        Assert.Null(ServiceCatalog.TryBusinessTypeFor(["glass.replace"]));
        Assert.Null(ServiceCatalog.TryBusinessTypeFor(["appl.repair"]));

        var (client, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var glass = await client.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "رضا شیشه‌ای", serviceKeys = new[] { "glass.replace" }, acquisitionSource = "friend" });
        glass.EnsureSuccessStatusCode();
        var glassId = (await glass.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client, glassId);
        var glassMe = await (await client.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(glassMe.GetProperty("business").GetProperty("vehicleKinds").EnumerateArray());
        // Workflow seed default only — not derived from experimental catalog (open product decision if this should stay).
        Assert.Equal(BusinessTypes.MotorcycleRepair, glassMe.GetProperty("business").GetProperty("businessType").GetString());

        var (client2, _) = await _api.LoginAsync(ArteApiFactory.NewMobile());
        var appl = await client2.PostAsJsonAsync("/api/v1/tenants", new { ownerName = "سارا لوازم", serviceKeys = new[] { "appl.repair" }, acquisitionSource = "sms" });
        appl.EnsureSuccessStatusCode();
        var applId = (await appl.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ArteApiFactory.SelectAsync(client2, applId);
        var applMe = await (await client2.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(applMe.GetProperty("business").GetProperty("vehicleKinds").EnumerateArray());
        Assert.Equal(BusinessTypes.MotorcycleRepair, applMe.GetProperty("business").GetProperty("businessType").GetString());
    }
}
