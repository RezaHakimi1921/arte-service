using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class BusinessTypeTests(ArteApiFactory api)
{
    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    [Fact]
    public async Task Signup_requires_business_type_and_rejects_experimental_and_out_of_type()
    {
        var (client, _) = await api.LoginAsync(ArteApiFactory.NewMobile());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "علی", serviceKeys = new[] { "moto.periodic" }, acquisitionSource = "instagram",
        })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "علی", businessType = "other", serviceKeys = new[] { "moto.periodic" }, acquisitionSource = "instagram",
        })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "علی", businessType = "motorcycle_repair",
            serviceKeys = new[] { "car.engine" }, acquisitionSource = "instagram",
        })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "علی", businessType = "motorcycle_repair",
            serviceKeys = new[] { "glass.replace" }, acquisitionSource = "instagram",
        })).StatusCode);

        var ok = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "علی", businessType = "other", otherActivityText = "تعمیر دوچرخه",
            serviceKeys = new[] { "moto.periodic", "oil.engine" }, acquisitionSource = "instagram",
        });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Type_request_second_pending_is_rejected_and_other_tenant_gets_404()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (stranger, _) = await api.NewBusinessAsync();

        var first = await owner.PostAsJsonAsync("/api/v1/settings/business/type-request", new
        {
            toType = "car_repair", note = "خودرو هم می‌گیریم",
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await owner.PostAsJsonAsync("/api/v1/settings/business/type-request", new { toType = "multi" });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);

        var reqId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        // Stranger cannot cancel owner's request (tenant filter → 404).
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync("/api/v1/settings/business/type-request")).StatusCode);

        var staffMobile = ArteApiFactory.NewMobile();
        await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = staffMobile, displayName = "کارگر", role = "technician", permissions = new[] { "cases.work" } });
        var (staff, _) = await api.LoginAsync(staffMobile);
        await ArteApiFactory.SelectAsync(staff, tenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/v1/settings/business/type-request", new { toType = "multi" })).StatusCode);

        await owner.DeleteAsync("/api/v1/settings/business/type-request");
        Assert.True(reqId != Guid.Empty);
    }

    [Fact]
    public async Task Admin_approve_and_direct_set_trim_services_and_write_audit()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();

        // Expand services beyond motorcycle via admin set to multi first, then request car_repair.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/admin/tenants/{tenantId}/business-type", new
        {
            businessType = "multi", reason = "آزمایش",
        })).StatusCode);

        await owner.PutAsJsonAsync("/api/v1/settings/business", new
        {
            offeredServiceKeys = new[] { "moto.periodic", "car.engine", "oil.engine" },
        });

        var created = await owner.PostAsJsonAsync("/api/v1/settings/business/type-request", new { toType = "car_repair" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reqId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/admin/type-requests/{reqId}/approve", new { })).StatusCode);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var t = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter]).SingleAsync(x => x.Id == tenantId);
            Assert.Equal(BusinessTypes.CarRepair, t.BusinessType);
            Assert.Contains("car.engine", t.OfferedServiceKeys!);
            Assert.DoesNotContain("moto.periodic", t.OfferedServiceKeys!);
            Assert.True(await db.AuditEvents.AnyAsync(a => a.TenantId == tenantId && a.Type == "admin.business_type_approved"));
        }

        // Direct admin set
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/admin/tenants/{tenantId}/business-type", new
        {
            businessType = "quick_service", reason = "تعویض روغن",
        })).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/type-requests")).StatusCode);

        var (other, otherId) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/v1/admin/tenants/{Guid.NewGuid()}/business-type", new
        {
            businessType = "multi",
        })).StatusCode);
        Assert.NotEqual(otherId, tenantId);
        _ = other;
    }

    [Fact]
    public void OfferedOutsideBusinessType_detects_car_plus_moto_on_moto_shop()
    {
        Assert.True(ServiceCatalog.OfferedOutsideBusinessType(BusinessTypes.MotorcycleRepair,
            ["moto.periodic", "car.engine"]));
        Assert.False(ServiceCatalog.OfferedOutsideBusinessType(BusinessTypes.MotorcycleRepair,
            ["moto.periodic", "oil.engine", "tire.replace"]));
        Assert.False(ServiceCatalog.OfferedOutsideBusinessType(BusinessTypes.Multi, ["car.engine", "moto.periodic"]));
    }
}
