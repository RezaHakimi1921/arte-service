using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class CaseServiceTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(Guid CaseId, JsonElement Detail)> OpenCase(HttpClient client, string[]? services = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["mobile"] = ArteApiFactory.NewMobile(),
            ["customerName"] = "مشتری تست",
            ["newAsset"] = new { title = "موتور تست" },
            ["request"] = "تست خدمات",
            ["requestedServices"] = services ?? new[] { "روغن", "ترمز" },
        };
        var created = await Json(await client.PostAsJsonAsync("/api/v1/cases", body));
        var id = created.GetProperty("id").GetGuid();
        return (id, await Json(await client.GetAsync($"/api/v1/cases/{id}")));
    }

    private static Guid ServiceId(JsonElement detail, string title) =>
        detail.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == title).GetProperty("id").GetGuid();

    private static async Task<JsonElement> SetServiceStatus(HttpClient client, Guid caseId, Guid serviceId, string status, string? reason = null) =>
        await Json(await client.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{serviceId}/status", new { status, reason }));

    private static async Task ApproveService(HttpClient owner, Guid caseId, Guid serviceId)
    {
        await SetServiceStatus(owner, caseId, serviceId, "in_progress");
        await SetServiceStatus(owner, caseId, serviceId, "awaiting_review");
        await SetServiceStatus(owner, caseId, serviceId, "approved");
    }

    private static async Task<JsonElement> WalkToDelivered(HttpClient owner, Guid caseId)
    {
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        while (c.GetProperty("stage").GetProperty("key").GetString() != "delivered")
        {
            var tid = c.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid();
            var res = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{tid}", new { });
            if (res.StatusCode == HttpStatusCode.Conflict)
            {
                Assert.Fail(await res.Content.ReadAsStringAsync());
            }
            c = await Json(res);
        }
        return c;
    }

    [Fact]
    public async Task Services_on_a_case_have_independent_status()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");

        await SetServiceStatus(owner, caseId, oil, "in_progress");
        await ApproveService(owner, caseId, oil);

        var list = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services"));
        Assert.Equal("approved", list.EnumerateArray().First(s => s.GetProperty("id").GetGuid() == oil).GetProperty("status").GetString());
        Assert.Equal("registered", list.EnumerateArray().First(s => s.GetProperty("id").GetGuid() == brakes).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Assignment_and_performer_are_separate()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician" }))).GetProperty("id").GetGuid();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");

        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/assign", new { membershipIds = new[] { techId } })).EnsureSuccessStatusCode();
        var afterAssign = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{svc}"));
        Assert.DoesNotContain(afterAssign.GetProperty("performers").EnumerateArray(), p => p.GetProperty("isActive").GetBoolean());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = techId, workNote = "انجام شد" }));
        var afterPerf = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{svc}"));
        Assert.Single(afterPerf.GetProperty("performers").EnumerateArray(), p => p.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Tech_assigned_to_one_service_cannot_touch_another_or_deliver_or_pay()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, displayName = "علی", role = "technician" }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }));

        var (techClient, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(techClient, tenantId);

        Assert.Equal(HttpStatusCode.OK, (await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{oil}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{brakes}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}", new { progressPercent = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 1_000, method = "cash" })).StatusCode);

        var caseDetail = await Json(await techClient.GetAsync($"/api/v1/cases/{caseId}"));
        if (caseDetail.GetProperty("transitions").GetArrayLength() > 0)
        {
            var tid = caseDetail.GetProperty("transitions").EnumerateArray().First().GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Forbidden, (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{tid}", new { })).StatusCode);
        }
    }

    [Fact]
    public async Task Owner_sees_all_services_and_manages_them()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        Assert.Equal(2, detail.GetProperty("services").GetArrayLength());
        foreach (var s in detail.GetProperty("services").EnumerateArray())
            Assert.True(s.GetProperty("access").GetProperty("canManage").GetBoolean());
    }

    [Fact]
    public async Task Delivery_blocked_until_services_approved_cancelled_and_legacy_empty_ok()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false })).EnsureSuccessStatusCode();

        var legacyBody = new
        {
            mobile = ArteApiFactory.NewMobile(), request = "فقط متن بدون خدمت",
            newAsset = new { title = "موتور" }, requestedServices = Array.Empty<string>(),
        };
        var legacyId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", legacyBody))).GetProperty("id").GetGuid();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            Assert.Equal(0, await db.CaseServices.CountAsync(s => s.CaseId == legacyId));
        }
        Assert.Equal("delivered", (await WalkToDelivered(owner, legacyId)).GetProperty("stage").GetProperty("key").GetString());

        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "ready")
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{PrimaryTransition(detail)}", new { }));

        var blocked = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{PrimaryTransition(detail)}", new { });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("services_incomplete", await blocked.Content.ReadAsStringAsync());

        await ApproveService(owner, caseId, oil);
        await SetServiceStatus(owner, caseId, brakes, "cancelled", reason: "انصراف مشتری");
        Assert.Equal("delivered", (await WalkToDelivered(owner, caseId)).GetProperty("stage").GetProperty("key").GetString());
    }

    private static Guid PrimaryTransition(JsonElement detail) =>
        detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid();

    [Fact]
    public async Task Services_are_isolated_by_tenant()
    {
        var (ownerA, tenantA) = await api.NewBusinessAsync();
        var (caseId, _) = await OpenCase(ownerA, ["روغن"]);

        var (ownerB, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.GetAsync($"/api/v1/cases/{caseId}/services")).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantA);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.True(await db.CaseServices.AnyAsync(s => s.CaseId == caseId));
    }

    [Fact]
    public async Task Intake_requested_services_create_case_service_rows()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (_, detail) = await OpenCase(owner, ["تعویض روغن", "تنظیم موتور"]);
        var titles = detail.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("title").GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "تعویض روغن", "تنظیم موتور" }, titles);
    }

    [Fact]
    public async Task Commission_grant_stays_case_level_when_services_approved()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new
        {
            mobile = ArteApiFactory.NewMobile(), role = "technician",
            commissionType = "fixed_per_case", commissionFixedRials = 2_000_000,
        }))).GetProperty("id").GetGuid();

        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), assigneeId = techId, reportedProblems = new[] { "تست" },
            newAsset = new { title = "خودرو" }, requestedServices = new[] { "خدمت الف" },
        }));
        var caseId = created.GetProperty("id").GetGuid();
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        await ApproveService(owner, caseId, ServiceId(detail, "خدمت الف"));
        await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var grant = await db.CaseCommissionGrants.SingleAsync(g => g.CaseId == caseId);
        Assert.Equal(techId, grant.MembershipId);
        Assert.Equal(2_000_000, grant.CommissionRials);
    }
}