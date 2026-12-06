using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Cases;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 45: cancel / restore of a service, the two-way requested list, services from the labor list, per-person work.</summary>
[Collection(ApiCollection.Name)]
public sealed class CaseServiceLifecycleTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(Guid CaseId, JsonElement Detail)> OpenCase(HttpClient client, string[] services)
    {
        var created = await Json(await client.PostAsJsonAsync("/api/v1/cases", new Dictionary<string, object?>
        {
            ["mobile"] = ArteApiFactory.NewMobile(),
            ["customerName"] = "مشتری تست",
            ["newAsset"] = new { title = "موتور تست" },
            ["request"] = "تست",
            ["requestedServices"] = services,
        }));
        var id = created.GetProperty("id").GetGuid();
        return (id, await Json(await client.GetAsync($"/api/v1/cases/{id}")));
    }

    private static Guid ServiceId(JsonElement detail, string title) =>
        detail.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == title).GetProperty("id").GetGuid();

    private static string Status(JsonElement detail, Guid id) =>
        detail.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id).GetProperty("status").GetString()!;

    private static string[] Requested(JsonElement detail) =>
        detail.GetProperty("requestedServices").EnumerateArray().Select(x => x.GetString()!).ToArray();

    private async Task<string[]> EventTypes(Guid tenantId, Guid caseId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.CaseEvents.Where(e => e.CaseId == caseId).Select(e => e.Type).ToArrayAsync();
    }

    [Fact]
    public async Task Cancelling_a_service_removes_it_from_the_request_and_its_labor_from_the_invoice()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 })).EnsureSuccessStatusCode();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "part", title = "فیلتر", unitPriceRials = 500_000, quantity = 1, caseServiceId = oil }));

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/status",
            new { status = "cancelled", reason = "انصراف مشتری" }));

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("cancelled", Status(after, oil));
        Assert.Equal(["ترمز"], Requested(after));
        // Labor of the service leaves the invoice; the part stays (default «detach») without the link.
        var items = after.GetProperty("billing").GetProperty("items").EnumerateArray().ToList();
        var part = Assert.Single(items);
        Assert.Equal("فیلتر", part.GetProperty("title").GetString());
        Assert.Equal(500_000, after.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Contains(CaseEventTypes.ServiceRemoved, await EventTypes(tenantId, caseId));
    }

    [Fact]
    public async Task Cancel_with_remove_drops_linked_parts_and_restore_brings_the_service_back()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 1_000_000 })).EnsureSuccessStatusCode();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "part", title = "فیلتر", unitPriceRials = 500_000, quantity = 1, caseServiceId = oil }));

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/status",
            new { status = "cancelled", reason = "اشتباه", itemsAction = "remove" }));
        var cancelled = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(0, cancelled.GetProperty("billing").GetProperty("items").GetArrayLength());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/restore", new { }));
        var restored = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("registered", Status(restored, oil));
        Assert.Equal(["روغن"], Requested(restored));
        // The service price line comes back; removed parts stay removed.
        Assert.Equal(1_000_000, restored.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
    }

    [Fact]
    public async Task Removing_a_title_from_the_request_cancels_its_service_even_after_work_started()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/status", new { status = "in_progress" }));

        await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}", new { requestedServices = new[] { "ترمز" } }));

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("cancelled", Status(after, oil));
        Assert.Equal("registered", Status(after, ServiceId(after, "ترمز")));
        Assert.Contains(CaseEventTypes.ServiceRemoved, await EventTypes(tenantId, caseId));

        // Putting the title back restores the same service row, not a duplicate.
        await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}", new { requestedServices = new[] { "ترمز", "روغن" } }));
        var back = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(2, back.GetProperty("services").GetArrayLength());
        Assert.Equal("registered", Status(back, oil));
    }

    [Fact]
    public async Task Adding_a_service_on_the_case_adds_it_to_the_request()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, _) = await OpenCase(owner, ["روغن"]);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services", new { title = "باتری" }));
        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(["روغن", "باتری"], Requested(after));

        var dup = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services", new { title = "باتری" });
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
    }

    [Fact]
    public async Task Technician_cannot_cancel_or_restore_and_other_tenant_gets_404()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, displayName = "علی", role = "technician" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();
        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);

        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/status",
            new { status = "cancelled", reason = "x" })).StatusCode);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/status", new { status = "cancelled", reason = "x" }));
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/restore", new { })).StatusCode);

        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/restore", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/batch",
            new { services = new[] { new { title = "x" } } })).StatusCode);
    }

    [Fact]
    public async Task Batch_from_labor_list_creates_services_with_linked_labor_lines()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var tune = await Json(await owner.PostAsJsonAsync("/api/v1/catalog", new { kind = "labor", title = "تنظیم کاربراتور", defaultPriceRials = 800_000 }));
        var chain = await Json(await owner.PostAsJsonAsync("/api/v1/catalog", new { kind = "labor", title = "تعویض زنجیر", defaultPriceRials = 1_200_000 }));
        var part = await Json(await owner.PostAsJsonAsync("/api/v1/catalog", new { kind = "part", title = "زنجیر", defaultPriceRials = 900_000 }));
        var (caseId, _) = await OpenCase(owner, []);

        var created = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/batch", new
        {
            services = new object[]
            {
                new { catalogItemId = tune.GetProperty("id").GetGuid() },
                new { catalogItemId = chain.GetProperty("id").GetGuid(), agreedPriceRials = 1_500_000 },
            },
        }));
        Assert.Equal(2, created.GetArrayLength());

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(2_300_000, after.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.All(after.GetProperty("billing").GetProperty("items").EnumerateArray(),
            i => Assert.Equal(JsonValueKind.String, i.GetProperty("caseServiceId").ValueKind));
        Assert.Equal(["تنظیم کاربراتور", "تعویض زنجیر"], Requested(after));

        // A part is not a service.
        var bad = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/batch",
            new { services = new[] { new { catalogItemId = part.GetProperty("id").GetGuid() } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Service_detail_lists_its_items_without_prices_for_an_assigned_technician()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "part", title = "فیلتر", unitPriceRials = 500_000, quantity = 2, caseServiceId = oil }));

        var ownerView = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{oil}"));
        var item = Assert.Single(ownerView.GetProperty("items").EnumerateArray());
        Assert.Equal("فیلتر", item.GetProperty("title").GetString());
        Assert.Equal(1_000_000, item.GetProperty("lineTotalRials").GetInt64());

        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, displayName = "علی", role = "technician" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();
        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var techView = await Json(await tech.GetAsync($"/api/v1/cases/{caseId}/services/{oil}"));
        var techItem = Assert.Single(techView.GetProperty("items").EnumerateArray());
        Assert.Equal("فیلتر", techItem.GetProperty("title").GetString());
        if (!techView.GetProperty("access").GetProperty("canSeePrice").GetBoolean())
            Assert.Equal(JsonValueKind.Null, techItem.GetProperty("lineTotalRials").ValueKind);
    }

    [Fact]
    public async Task Service_work_lists_by_person_and_technician_sees_only_own()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, displayName = "علی", role = "technician" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var all = await Json(await owner.GetAsync("/api/v1/service-work"));
        Assert.Equal(2, all.EnumerateArray().Count(s => s.GetProperty("caseId").GetGuid() == caseId));
        var forTech = await Json(await owner.GetAsync($"/api/v1/service-work?membershipId={techId}"));
        var row = Assert.Single(forTech.EnumerateArray());
        Assert.Equal("روغن", row.GetProperty("title").GetString());
        Assert.Equal("علی", row.GetProperty("assignees")[0].GetProperty("name").GetString());

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        Assert.Single((await Json(await tech.GetAsync("/api/v1/service-work"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync($"/api/v1/service-work?membershipId={Guid.NewGuid()}")).StatusCode);

        var (other, _) = await api.NewBusinessAsync();
        Assert.DoesNotContain((await Json(await other.GetAsync("/api/v1/service-work"))).EnumerateArray(),
            s => s.GetProperty("caseId").GetGuid() == caseId);
    }
}
