using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Surveys;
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

    /// <summary>POST /staff ignores pay fields; set them with PATCH like PayPhotosReportsTests.</summary>
    private static async Task<(Guid Id, string Mobile)> AddTechWithPay(HttpClient owner, object pay, string? displayName = null)
    {
        var mobile = ArteApiFactory.NewMobile();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician", displayName = displayName ?? "تکنسین" })))
            .GetProperty("id").GetGuid();
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{id}", pay)).EnsureSuccessStatusCode();
        return (id, mobile);
    }

    /// <summary>
    /// AgreedPrice now syncs a labor CaseItem, so delivery needs the balance settled first.
    /// </summary>
    private static async Task<JsonElement> WalkToDelivered(HttpClient owner, Guid caseId)
    {
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        while (c.GetProperty("stage").GetProperty("key").GetString() != "delivered")
        {
            var balance = c.GetProperty("billing").GetProperty("money").GetProperty("balanceRials").GetInt64();
            if (balance > 0)
            {
                await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments",
                    new { amountRials = balance, method = "cash" }));
            }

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

    /// <summary>
    /// Two catalog types on one case: each snapshots WorkflowTemplateKey (today both service_execution —
    /// not distinct graphs), status moves are independent, invalid edge is rejected, legacy row stays un-backfilled.
    /// </summary>
    [Fact]
    public async Task Two_catalog_services_snapshot_shared_template_and_keep_independent_status()
    {
        var (owner, tenantId) = await api.NewBusinessAsync(businessType: "multi");
        await owner.PutAsJsonAsync("/api/v1/settings/business", new
        {
            requireFinalReview = false,
            offeredServiceKeys = new[] { "oil.engine", "car.body_work", "moto.engine" },
        });

        var (caseId, _) = await OpenCase(owner, []);
        var oil = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { catalogKey = "oil.engine", agreedPriceRials = 1_000_000 }));
        var body = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { catalogKey = "car.body_work", agreedPriceRials = 2_000_000 }));
        var oilId = oil.GetProperty("id").GetGuid();
        var bodyId = body.GetProperty("id").GetGuid();

        // Mapping snapshot (shared template until docs/40 defines distinct graphs).
        Assert.Equal("service_execution", oil.GetProperty("workflowTemplateKey").GetString());
        Assert.Equal("service_execution", body.GetProperty("workflowTemplateKey").GetString());
        Assert.Equal(oil.GetProperty("workflowTemplateKey").GetString(), body.GetProperty("workflowTemplateKey").GetString());
        Assert.NotEqual("motorcycle_repair", oil.GetProperty("workflowTemplateKey").GetString());

        await SetServiceStatus(owner, caseId, oilId, "in_progress");
        var invalid = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oilId}/status", new { status = "approved" });
        Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);

        await SetServiceStatus(owner, caseId, oilId, "awaiting_review");
        await SetServiceStatus(owner, caseId, oilId, "approved");

        var list = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services"));
        Assert.Equal("approved", list.EnumerateArray().First(s => s.GetProperty("id").GetGuid() == oilId).GetProperty("status").GetString());
        Assert.Equal("registered", list.EnumerateArray().First(s => s.GetProperty("id").GetGuid() == bodyId).GetProperty("status").GetString());

        // Legacy rows keep null template and historical status — migration must not rewrite them.
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var legacy = new CaseService
        {
            TenantId = tenantId, CaseId = caseId, Title = "خدمت قدیمی",
            Status = CaseServiceStatuses.WaitingPart, SortOrder = 99,
            CreatedAt = DateTimeOffset.UtcNow, CreatedBy = Guid.CreateVersion7(),
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.CaseServices.Add(legacy);
        await db.SaveChangesAsync();
        Assert.Null(await db.CaseServices.Where(s => s.Id == legacy.Id).Select(s => s.WorkflowTemplateKey).SingleAsync());
        Assert.Equal(CaseServiceStatuses.WaitingPart, await db.CaseServices.Where(s => s.Id == legacy.Id).Select(s => s.Status).SingleAsync());
    }

    [Fact]
    public async Task Employment_start_end_roundtrip_as_gregorian_iso_from_jalali_days()
    {
        // Mirrors JalaliDateField: UI converts Jalali → Gregorian ISO before PATCH; API must store/return that ISO.
        var (owner, _) = await api.NewBusinessAsync();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new
        {
            mobile = ArteApiFactory.NewMobile(), role = "technician", displayName = "همکار تاریخ",
        }))).GetProperty("id").GetGuid();

        var start = new DateOnly(2025, 3, 21); // 1404/01/01
        var end = new DateOnly(2025, 12, 22);   // 1404/10/01
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/v1/staff/{techId}", new
        {
            employmentStartedOn = start.ToString("yyyy-MM-dd"),
            employmentEndedOn = end.ToString("yyyy-MM-dd"),
        })).StatusCode);

        var row = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(s => s.GetProperty("id").GetGuid() == techId);
        Assert.Equal("2025-03-21", row.GetProperty("employmentStartedOn").GetString());
        Assert.Equal("2025-12-22", row.GetProperty("employmentEndedOn").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/v1/staff/{techId}", new
        {
            clearEmploymentEndedOn = true,
        })).StatusCode);
        row = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(s => s.GetProperty("id").GetGuid() == techId);
        Assert.Equal("2025-03-21", row.GetProperty("employmentStartedOn").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("employmentEndedOn").ValueKind);
    }

    [Fact]
    public async Task Case_list_includes_openedAt_iso_for_jalali_card_display()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن موتور"]);
        Assert.True(detail.TryGetProperty("openedAt", out var opened));
        Assert.False(string.IsNullOrWhiteSpace(opened.GetString()));

        var list = await Json(await owner.GetAsync("/api/v1/cases"));
        var card = list.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == caseId);
        Assert.True(card.TryGetProperty("openedAt", out var cardOpened));
        Assert.Equal(opened.GetString(), cardOpened.GetString());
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
    public async Task Assign_all_sets_every_active_service_to_one_member()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techA = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician", displayName = "الف" }))).GetProperty("id").GetGuid();
        var techB = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician", displayName = "ب" }))).GetProperty("id").GetGuid();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techA } })).EnsureSuccessStatusCode();

        var res = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/assign-all", new { membershipId = techB }));
        Assert.Equal(2, res.GetProperty("assignedCount").GetInt32());
        Assert.Equal(0, res.GetProperty("skippedWageCount").GetInt32());

        foreach (var svcId in new[] { oil, brakes })
        {
            var svc = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{svcId}"));
            var active = svc.GetProperty("assignments").EnumerateArray().Where(a => a.GetProperty("isActive").GetBoolean()).ToList();
            Assert.Single(active);
            Assert.Equal(techB, active[0].GetProperty("membershipId").GetGuid());
        }
    }

    [Fact]
    public async Task Assign_all_skips_wage_granted_service()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techA, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 500_000 }, "الف");
        var techB = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician", displayName = "ب" }))).GetProperty("id").GetGuid();

        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techA } })).EnsureSuccessStatusCode();
        await ApproveService(owner, caseId, oil);
        await ApproveService(owner, caseId, brakes);
        await WalkToDelivered(owner, caseId);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            Assert.True(await db.CaseServiceWageGrants.AnyAsync(g => g.CaseServiceId == oil));
        }

        var res = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/assign-all", new { membershipId = techB }));
        Assert.Equal(1, res.GetProperty("skippedWageCount").GetInt32());
        Assert.Equal(1, res.GetProperty("assignedCount").GetInt32());

        var oilAfter = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{oil}"));
        var oilActive = oilAfter.GetProperty("assignments").EnumerateArray().Where(a => a.GetProperty("isActive").GetBoolean()).ToList();
        Assert.Single(oilActive);
        Assert.Equal(techA, oilActive[0].GetProperty("membershipId").GetGuid());

        var brakesAfter = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{brakes}"));
        var brakesActive = brakesAfter.GetProperty("assignments").EnumerateArray().Where(a => a.GetProperty("isActive").GetBoolean()).ToList();
        Assert.Single(brakesActive);
        Assert.Equal(techB, brakesActive[0].GetProperty("membershipId").GetGuid());
    }

    [Fact]
    public async Task Assign_all_forbidden_for_technician_and_404_other_tenant()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician" }))).GetProperty("id").GetGuid();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        // Tech must see the case (active service assignment) so the gate is 403, not 404.
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        var (techClient, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(techClient, tenantId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/assign-all", new { membershipId = techMemId })).StatusCode);

        var (otherOwner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound,
            (await otherOwner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/assign-all", new { membershipId = techMemId })).StatusCode);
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
        // Assign returns 204 No Content — do not parse as JSON.
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        var (techClient, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(techClient, tenantId);

        Assert.Equal(HttpStatusCode.OK, (await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{oil}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{brakes}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}", new { progressPercent = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 1_000, method = "cash" })).StatusCode);

        var caseDetail = await Json(await techClient.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(2, caseDetail.GetProperty("services").GetArrayLength());
        var otherSummary = caseDetail.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == "ترمز");
        Assert.True(otherSummary.GetProperty("summaryOnly").GetBoolean());
        Assert.False(otherSummary.TryGetProperty("agreedPriceRials", out _));
        Assert.False(otherSummary.GetProperty("access").GetProperty("canSeePrice").GetBoolean());

        var techList = await Json(await techClient.GetAsync($"/api/v1/cases/{caseId}/services"));
        Assert.Equal(2, techList.GetArrayLength());
        Assert.True(techList.EnumerateArray().Single(s => s.GetProperty("title").GetString() == "ترمز").GetProperty("summaryOnly").GetBoolean());

        if (caseDetail.GetProperty("transitions").GetArrayLength() > 0)
        {
            var tid = caseDetail.GetProperty("transitions").EnumerateArray().First().GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Forbidden, (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{tid}", new { })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await techClient.PostAsJsonAsync($"/api/v1/cases/{caseId}/services", new { title = "خدمت جدید" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services", new { title = "خدمت جدید" })).StatusCode);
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
    public async Task Legacy_case_without_services_gets_case_commission_on_assignee()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 2_000_000 });

        var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), assigneeId = techId, reportedProblems = new[] { "تست" },
            newAsset = new { title = "خودرو" }, requestedServices = Array.Empty<string>(),
        }))).GetProperty("id").GetGuid();
        await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(0, await db.CaseServices.CountAsync(s => s.CaseId == caseId));
        var grant = await db.CaseCommissionGrants.SingleAsync(g => g.CaseId == caseId);
        Assert.Equal(techId, grant.MembershipId);
        Assert.Equal(2_000_000, grant.CommissionRials);
        Assert.Equal(0, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == caseId));
    }

    [Fact]
    public async Task Performer_gets_service_wage_grant_not_case_commission()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 1_200_000 });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 5_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = techId }));
        await ApproveService(owner, caseId, svc);
        await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(0, await db.CaseCommissionGrants.CountAsync(g => g.CaseId == caseId));
        var wage = await db.CaseServiceWageGrants.SingleAsync(g => g.CaseId == caseId);
        Assert.Equal(techId, wage.MembershipId);
        Assert.Equal(1_200_000, wage.CommissionRials);
    }

    /// <summary>
    /// CASE-42 style: supervisor assigns the tech then advances status themselves without an explicit performer POST.
    /// Assignees must still become performers and receive a wage grant at delivery.
    /// </summary>
    [Fact]
    public async Task Supervisor_approve_makes_assignee_a_performer_and_grants_wage_at_delivery()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "percent", commissionPercent = 20, commissionBase = "labor" });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 10_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();
        // Owner advances status — no POST /performers (the bug that left Zare unpaid on CASE-42).
        await ApproveService(owner, caseId, svc);
        await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.True(await db.CaseServicePerformers.AnyAsync(p => p.CaseServiceId == svc && p.MembershipId == techId && p.VoidedAt == null));
        var wage = await db.CaseServiceWageGrants.SingleAsync(g => g.CaseId == caseId);
        Assert.Equal(techId, wage.MembershipId);
        Assert.Equal(2_000_000, wage.CommissionRials); // 20% of 10M agreed (no linked labor lines)
        Assert.Equal(0, await db.CaseCommissionGrants.CountAsync(g => g.CaseId == caseId));
    }

    [Fact]
    public async Task Percent_labor_commission_on_services_after_supervisor_delivery()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "percent", commissionPercent = 20, commissionBase = "labor" });

        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 4_000_000 })).EnsureSuccessStatusCode();
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}", new { agreedPriceRials = 6_000_000 })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}/assign", new { membershipIds = new[] { techId } })).EnsureSuccessStatusCode();
        await ApproveService(owner, caseId, oil);
        await ApproveService(owner, caseId, brakes);
        await WalkToDelivered(owner, caseId);

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).ToString("O"));
        var report = await Json(await owner.GetAsync($"/api/v1/reports/staff-pay?from={from}&to={to}"));
        var row = report.GetProperty("staff").EnumerateArray().Single(s => s.GetProperty("membershipId").GetGuid() == techId);
        Assert.Equal(10_000_000, row.GetProperty("baseRials").GetInt64());
        Assert.Equal(2_000_000, row.GetProperty("commissionRials").GetInt64());

        var blocked = await owner.DeleteAsync($"/api/v1/cases/{caseId}");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("این پرونده دستمزد دارد و حذف نمی‌شود.", await blocked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Wage_cap_rejects_over_allocation_but_allows_under_cap()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (a, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 700_000 });
        var (b, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 400_000 });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 1_000_000 });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = a }));
        var over = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = b });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Contains("wage_cap_exceeded", await over.Content.ReadAsStringAsync());

        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 2_000_000 });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = b }));
    }

    [Fact]
    public async Task Technician_sees_own_expected_wage_not_colleagues()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (techA, mobileA) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 500_000 }, "علی");
        var (techB, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 800_000 }, "رضا");

        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 3_000_000 });
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}", new { agreedPriceRials = 3_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techA } })).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}/assign", new { membershipIds = new[] { techB } })).EnsureSuccessStatusCode();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/performers", new { membershipId = techA }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}/performers", new { membershipId = techB }));

        var (techClient, _) = await api.LoginAsync(mobileA);
        await ArteApiFactory.SelectAsync(techClient, tenantId);
        var own = await Json(await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{oil}"));
        Assert.Equal(500_000, own.GetProperty("performers").EnumerateArray().Single(p => p.GetProperty("isActive").GetBoolean())
            .GetProperty("expectedWageRials").GetInt64());
        Assert.True(own.GetProperty("access").GetProperty("canSeeOwnExpectedWage").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await techClient.GetAsync($"/api/v1/cases/{caseId}/services/{brakes}")).StatusCode);
    }

    [Fact]
    public async Task Reopen_and_redeliver_does_not_duplicate_wage_grants()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 900_000 });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 2_000_000 });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = techId }));
        await ApproveService(owner, caseId, svc);
        var delivered = await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == caseId));

        var reopen = delivered.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{reopen.GetProperty("id").GetGuid()}",
            new { reason = "بازگشایی برای آزمون" }));
        await WalkToDelivered(owner, caseId);
        Assert.Equal(1, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == caseId));
    }

    [Fact]
    public async Task Warranty_manual_pay_creates_bonus_not_wage_grant()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 100_000 });

        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), assigneeId = techId,
            newAsset = new { title = "موتور" }, requestedServices = new[] { "روغن" },
        }));
        var caseId = created.GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "labor", title = "تعمیر", unitPriceRials = 2_000_000, warrantyDays = 90 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments",
            new { amountRials = 2_000_000, method = "cash" }));
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        await ApproveService(owner, caseId, ServiceId(detail, "روغن"));
        await WalkToDelivered(owner, caseId);

        var pay = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/warranty-pays",
            new { membershipId = techId, amountRials = 350_000, reason = "کار ضمانتی" }));
        Assert.Equal(StaffBonusKinds.Warranty, pay.GetProperty("kind").GetString());

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.StaffBonuses.CountAsync(b => b.CaseId == caseId && b.Kind == StaffBonusKinds.Warranty));
        Assert.Equal(0, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == caseId && g.CommissionRials == 350_000));
    }

    [Fact]
    public async Task Assigned_tech_detail_hides_timeline_money_and_other_service_checklist()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 1_500_000 });
        await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/notes", new { text = "یادداشت داخلی مالی" });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "labor", title = "اجرت", unitPriceRials = 1_500_000 }));

        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician", displayName = "مکانیک" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var view = await Json(await tech.GetAsync($"/api/v1/cases/{caseId}"));

        Assert.True(view.GetProperty("serviceAccess").GetProperty("limitedDetail").GetBoolean());
        Assert.False(view.GetProperty("canSeeTimeline").GetBoolean());
        Assert.Empty(view.GetProperty("timeline").EnumerateArray());
        Assert.Equal(1_500_000, view.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Empty(view.GetProperty("billing").GetProperty("payments").EnumerateArray());
        var mySvc = Assert.Single(view.GetProperty("billing").GetProperty("myServices").EnumerateArray());
        Assert.Equal("روغن", mySvc.GetProperty("title").GetString());
        Assert.Equal(1_500_000, mySvc.GetProperty("agreedPriceRials").GetInt64());
        Assert.Equal(0, view.GetProperty("pendingReceipts").GetInt32());
        Assert.False(view.TryGetProperty("estimatedAmountRials", out var est) && est.ValueKind is JsonValueKind.Number);

        var oilRow = view.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == "روغن");
        Assert.False(oilRow.TryGetProperty("summaryOnly", out _));
        Assert.Equal(1_500_000, oilRow.GetProperty("agreedPriceRials").GetInt64());
        Assert.False(oilRow.GetProperty("access").GetProperty("canRecordSelf").GetBoolean());
        var brakes = view.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == "ترمز");
        Assert.True(brakes.GetProperty("summaryOnly").GetBoolean());
        Assert.False(brakes.TryGetProperty("agreedPriceRials", out _));
        Assert.False(brakes.TryGetProperty("checklist", out _));
    }

    [Fact]
    public async Task Assigned_technician_sees_price_but_only_manager_can_patch_it()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 1_500_000 });

        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician", displayName = "مکانیک" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var oilAccess = (await Json(await tech.GetAsync($"/api/v1/cases/{caseId}/services/{oil}")))
            .GetProperty("access");
        Assert.True(oilAccess.GetProperty("canSeePrice").GetBoolean());
        Assert.False(oilAccess.GetProperty("canEditPrice").GetBoolean());

        var patch = await tech.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });
        Assert.Equal(HttpStatusCode.Forbidden, patch.StatusCode);

        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 }))
            .EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Service_assign_creates_notification_and_case_list_tag()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician", displayName = "تکنسین" })))
            .GetProperty("id").GetGuid();

        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            Assert.Equal(1, await db.Notifications.CountAsync(n => n.CaseId == caseId && n.Type == NotificationTypes.ServiceAssigned));
            Assert.Equal(1, await db.NotificationRecipients.CountAsync(r => r.MembershipId == techMemId && r.ReadAt == null));
        }

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var row = Assert.Single((await Json(await tech.GetAsync("/api/v1/cases?mine=true"))).EnumerateArray());
        Assert.True(row.GetProperty("hasNewService").GetBoolean());

        await Json(await tech.GetAsync($"/api/v1/cases/{caseId}"));
        row = Assert.Single((await Json(await tech.GetAsync("/api/v1/cases?mine=true"))).EnumerateArray());
        Assert.False(row.GetProperty("hasNewService").GetBoolean());
    }

    [Fact]
    public async Task View_all_alone_does_not_unlock_full_service_prices()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });

        var mobile = ArteApiFactory.NewMobile();
        (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "apprentice", displayName = "کارآموز" })).EnsureSuccessStatusCode();
        // view_all is no longer a default for an apprentice; grant it to test what it does not unlock.
        var staff = await Json(await owner.GetAsync("/api/v1/staff"));
        var appId = staff.EnumerateArray().Single(x => x.GetProperty("mobile").GetString() == mobile).GetProperty("id").GetGuid();
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { permissions = new[] { "cases.view_all", "cases.work" } })).EnsureSuccessStatusCode();
        var (apprentice, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(apprentice, tenantId);
        var view = await Json(await apprentice.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.True(view.GetProperty("serviceAccess").GetProperty("limitedDetail").GetBoolean());
        Assert.Empty(view.GetProperty("timeline").EnumerateArray());
        foreach (var s in view.GetProperty("services").EnumerateArray())
        {
            Assert.True(s.GetProperty("summaryOnly").GetBoolean());
            Assert.False(s.TryGetProperty("agreedPriceRials", out _));
        }
    }

    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static MultipartFormDataContent Png(string? purpose = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(TinyPng);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "p.png");
        if (purpose is not null) form.Add(new StringContent(purpose), "purpose");
        return form;
    }

    [Fact]
    public async Task Assigned_tech_can_download_work_photo_but_not_payment_receipt()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techMemId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician" })))
            .GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techMemId } }))
            .EnsureSuccessStatusCode();

        var photoId = (await Json(await owner.PostAsync($"/api/v1/cases/{caseId}/attachments", Png()))).GetProperty("id").GetGuid();
        var receiptId = (await Json(await owner.PostAsync($"/api/v1/cases/{caseId}/attachments", Png("receipt")))).GetProperty("id").GetGuid();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync($"/api/v1/attachments/{photoId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync($"/api/v1/attachments/{receiptId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.DeleteAsync($"/api/v1/attachments/{receiptId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await tech.PatchAsJsonAsync($"/api/v1/attachments/{receiptId}", new { caption = "x" })).StatusCode);

        // Work photo upload is allowed for the assigned technician.
        Assert.Equal(HttpStatusCode.Created, (await tech.PostAsync($"/api/v1/cases/{caseId}/attachments", Png())).StatusCode);
    }

    [Fact]
    public async Task New_customer_service_on_reopened_case_gets_one_new_wage_grant()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techA, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 400_000 });
        var (techB, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 550_000 });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/performers", new { membershipId = techA }));
        await ApproveService(owner, caseId, oil);
        var delivered = await WalkToDelivered(owner, caseId);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var firstGrantId = await db.CaseServiceWageGrants.Where(g => g.CaseId == caseId).Select(g => g.Id).SingleAsync();

        var reopen = delivered.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{reopen.GetProperty("id").GetGuid()}",
            new { reason = "کار تازه مشتری" }));

        var created = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { title = "باتری", agreedPriceRials = 3_000_000 }));
        var battery = created.GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{battery}/performers", new { membershipId = techB }));
        await ApproveService(owner, caseId, battery);
        // Prior oil service stays approved; reopen left stages open — walk delivery again.
        await WalkToDelivered(owner, caseId);

        var grants = await db.CaseServiceWageGrants.Where(g => g.CaseId == caseId).ToListAsync();
        Assert.Equal(2, grants.Count);
        Assert.Contains(grants, g => g.Id == firstGrantId && g.MembershipId == techA && g.CommissionRials == 400_000);
        Assert.Contains(grants, g => g.MembershipId == techB && g.CommissionRials == 550_000 && g.CaseServiceId == battery);
    }

    [Fact]
    public async Task New_performer_on_already_paid_service_is_refused_without_warranty_path()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (techA, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 300_000 });
        var (techB, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 300_000 });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/performers", new { membershipId = techA }));
        await ApproveService(owner, caseId, oil);
        var delivered = await WalkToDelivered(owner, caseId);

        var reopen = delivered.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{reopen.GetProperty("id").GetGuid()}",
            new { reason = "اصلاح ضمانتی" }));

        var refused = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/performers", new { membershipId = techB });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("service_wage_already_granted", await refused.Content.ReadAsStringAsync());

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == caseId));
    }

    [Fact]
    public async Task Same_performer_two_work_types_use_different_agreements()
    {
        var (owner, tenantId) = await api.NewBusinessAsync(businessType: "multi");
        await owner.PutAsJsonAsync("/api/v1/settings/business", new
        {
            requireFinalReview = false,
            offeredServiceKeys = new[] { "oil.engine", "car.brakes" },
        });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 100_000 });

        await Json(await owner.PutAsJsonAsync($"/api/v1/staff/{techId}/work-type-pays/oil.engine",
            new { commissionType = "fixed_per_case", commissionFixedRials = 400_000, commissionBase = "case_total" }));
        await Json(await owner.PutAsJsonAsync($"/api/v1/staff/{techId}/work-type-pays/car.brakes",
            new { commissionType = "percent", commissionPercent = 10, commissionBase = "case_total" }));

        var (caseId, _) = await OpenCase(owner, []);
        var oil = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { catalogKey = "oil.engine", agreedPriceRials = 5_000_000 }));
        var brakes = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { catalogKey = "car.brakes", agreedPriceRials = 2_000_000 }));
        var oilId = oil.GetProperty("id").GetGuid();
        var brakesId = brakes.GetProperty("id").GetGuid();
        Assert.Equal("oil.engine", oil.GetProperty("catalogKey").GetString());
        Assert.Equal("car.brakes", brakes.GetProperty("catalogKey").GetString());

        var oilPerf = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oilId}/performers", new { membershipId = techId }));
        var brakesPerf = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakesId}/performers", new { membershipId = techId }));
        Assert.Equal(400_000, oilPerf.GetProperty("expectedWageRials").GetInt64());
        Assert.Equal(200_000, brakesPerf.GetProperty("expectedWageRials").GetInt64());

        // Changing the agreement later must not rewrite the already-snapshotted performer rows.
        await Json(await owner.PutAsJsonAsync($"/api/v1/staff/{techId}/work-type-pays/oil.engine",
            new { commissionType = "fixed_per_case", commissionFixedRials = 999_000, commissionBase = "case_total" }));
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(400_000, await db.CaseServicePerformers.Where(p => p.CaseServiceId == oilId).Select(p => p.ExpectedWageRials).SingleAsync());
        Assert.Equal(200_000, await db.CaseServicePerformers.Where(p => p.CaseServiceId == brakesId).Select(p => p.ExpectedWageRials).SingleAsync());
    }

    [Fact]
    public async Task Work_type_override_still_respects_service_wage_cap()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "oil.engine" } });
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "none" });
        await Json(await owner.PutAsJsonAsync($"/api/v1/staff/{techId}/work-type-pays/oil.engine",
            new { commissionType = "fixed_per_case", commissionFixedRials = 1_500_000, commissionBase = "case_total" }));

        var (caseId, _) = await OpenCase(owner, []);
        var oil = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services",
            new { catalogKey = "oil.engine", agreedPriceRials = 1_000_000 }));
        var over = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil.GetProperty("id").GetGuid()}/performers",
            new { membershipId = techId });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Contains("wage_cap_exceeded", await over.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Concurrent_performer_posts_never_exceed_wage_cap()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (a, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 700_000 });
        var (b, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 700_000 });
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 1_000_000 });

        // Two fixed 700k wages vs a 1M cap: optimistic concurrency on CaseService.Version + cap check keep the sum ≤ cap.
        var results = await Task.WhenAll(
            owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = a }),
            owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = b }));
        Assert.Contains(results, r => r.IsSuccessStatusCode);
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Conflict);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var active = await db.CaseServicePerformers.Where(p => p.CaseServiceId == svc && p.VoidedAt == null).ToListAsync();
        Assert.Single(active);
        Assert.True(active.Sum(p => p.ExpectedWageRials) <= 1_000_000);
    }

    [Fact]
    public async Task Second_service_may_start_before_first_finishes_no_order_lock()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");

        await SetServiceStatus(owner, caseId, oil, "in_progress");
        // No server-side lock: second service can start while the first is unfinished.
        var second = await SetServiceStatus(owner, caseId, brakes, "in_progress");
        Assert.Equal("in_progress", second.GetProperty("status").GetString());

        var list = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services"));
        var ordered = list.EnumerateArray().OrderBy(s => s.GetProperty("sortOrder").GetInt32()).ToArray();
        Assert.Equal(oil, ordered[0].GetProperty("id").GetGuid());
        Assert.Equal(brakes, ordered[1].GetProperty("id").GetGuid());
        Assert.Equal("in_progress", ordered[0].GetProperty("status").GetString());
        Assert.Equal("in_progress", ordered[1].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Case_services_progress_is_equal_average_excluding_cancelled()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز", "باتری"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        var battery = ServiceId(detail, "باتری");

        Assert.Equal(0, detail.GetProperty("servicesProgressPercent").GetDecimal());
        Assert.Equal("not_started", detail.GetProperty("servicesSummary").GetProperty("key").GetString());

        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { progressPercent = 0 })).EnsureSuccessStatusCode();
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{brakes}", new { progressPercent = 50 })).EnsureSuccessStatusCode();
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{battery}", new { progressPercent = 100 })).EnsureSuccessStatusCode();

        var mid = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(50m, mid.GetProperty("servicesProgressPercent").GetDecimal());

        await SetServiceStatus(owner, caseId, battery, "cancelled", reason: "انصراف");
        var afterCancel = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(25m, afterCancel.GetProperty("servicesProgressPercent").GetDecimal());
        // Cancelled out of summary; remaining still registered → not_started
        Assert.Equal("not_started", afterCancel.GetProperty("servicesSummary").GetProperty("key").GetString());

        await ApproveService(owner, caseId, oil);
        var afterApprove = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        // oil → 100 on approve; brakes still 50; battery cancelled → (100+50)/2 = 75
        Assert.Equal(75m, afterApprove.GetProperty("servicesProgressPercent").GetDecimal());
        Assert.Equal("not_started", afterApprove.GetProperty("servicesSummary").GetProperty("key").GetString());
        Assert.NotEqual("delivered", afterApprove.GetProperty("stage").GetProperty("key").GetString());
    }

    [Fact]
    public async Task Services_summary_updates_with_status_and_ignores_cancelled()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن", "ترمز"]);
        var oil = ServiceId(detail, "روغن");
        var brakes = ServiceId(detail, "ترمز");
        var stageBefore = detail.GetProperty("stage").GetProperty("key").GetString();

        await SetServiceStatus(owner, caseId, oil, "in_progress");
        var mid = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("in_progress", mid.GetProperty("servicesSummary").GetProperty("key").GetString());
        Assert.Equal(stageBefore, mid.GetProperty("stage").GetProperty("key").GetString());

        await SetServiceStatus(owner, caseId, oil, "waiting_part");
        var waiting = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("waiting", waiting.GetProperty("servicesSummary").GetProperty("key").GetString());

        await SetServiceStatus(owner, caseId, brakes, "cancelled", reason: "انصراف");
        var afterCancel = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("waiting", afterCancel.GetProperty("servicesSummary").GetProperty("key").GetString());
        Assert.Equal(stageBefore, afterCancel.GetProperty("stage").GetProperty("key").GetString());
    }

    [Fact]
    public async Task Service_price_claims_unlinked_same_title_labor_instead_of_duplicating()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        var title = detail.GetProperty("services").EnumerateArray()
            .Single(s => s.GetProperty("id").GetGuid() == svc).GetProperty("title").GetString()!;

        // Orphan labor like package intake (CaseServiceId null, zero price).
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "labor", title, unitPriceRials = 0 }));
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 5_000_000 }))
            .EnsureSuccessStatusCode();

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        var labors = after.GetProperty("billing").GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("kind").GetString() == "labor").ToList();
        Assert.Single(labors);
        Assert.Equal(svc, labors[0].GetProperty("caseServiceId").GetGuid());
        Assert.Equal(5_000_000, labors[0].GetProperty("lineTotalRials").GetInt64());
        Assert.Equal(5_000_000, after.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
    }

    [Fact]
    public async Task Service_price_syncs_to_invoice_labor_line_once()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");

        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 1_000_000 })).EnsureSuccessStatusCode();
        var afterPrice = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(1_000_000, afterPrice.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        var labor = afterPrice.GetProperty("billing").GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("kind").GetString() == "labor");
        Assert.Equal(svc, labor.GetProperty("caseServiceId").GetGuid());
        Assert.Equal(1_000_000, labor.GetProperty("lineTotalRials").GetInt64());

        // Same price again must not create a second labor row.
        var ver = afterPrice.GetProperty("services").EnumerateArray()
            .Single(s => s.GetProperty("id").GetGuid() == svc).GetProperty("version").GetUInt32();
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 1_000_000, version = ver }))
            .EnsureSuccessStatusCode();
        var still = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(1, still.GetProperty("billing").GetProperty("items").GetArrayLength());
        Assert.Equal(1_000_000, still.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());

        // Parts add on top; labor stays the synced service price (no double AgreedPrice).
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "part", title = "فیلتر", unitPriceRials = 500_000, quantity = 2, caseServiceId = svc }));
        Assert.Equal(2_000_000, billing.GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Equal(2, billing.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Linked_labor_and_parts_bill_once_and_drive_wage_cap()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (techId, _) = await AddTechWithPay(owner, new { commissionType = "percent", commissionPercent = 10, commissionBase = "case_total" });

        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        // Service price → synced labor; then parts — invoice total is items only (no second AgreedPrice).
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 1_000_000 })).EnsureSuccessStatusCode();
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "part", title = "فیلتر", unitPriceRials = 500_000, quantity = 2, caseServiceId = svc }));

        Assert.Equal(2_000_000, billing.GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.All(billing.GetProperty("items").EnumerateArray(),
            i => Assert.Equal(svc, i.GetProperty("caseServiceId").GetGuid()));

        // Cap = linked sale 2_000_000; 10% of that = 200_000 — under cap.
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = techId }));
        var svcDetail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}/services/{svc}"));
        Assert.Equal(2_000_000, svcDetail.GetProperty("saleRials").GetInt64());
        Assert.Equal(200_000, svcDetail.GetProperty("performers").EnumerateArray()
            .Single(p => p.GetProperty("isActive").GetBoolean()).GetProperty("expectedWageRials").GetInt64());

        var (rich, _) = await AddTechWithPay(owner, new { commissionType = "fixed_per_case", commissionFixedRials = 2_500_000 });
        var over = await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}/performers", new { membershipId = rich });
        Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
        Assert.Contains("wage_cap_exceeded", await over.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Service_price_shows_on_customer_tracking_when_amounts_enabled()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var svc = ServiceId(detail, "روغن");
        var code = detail.GetProperty("trackingCode").GetString()!;
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{svc}", new { agreedPriceRials = 2_500_000 })).EnsureSuccessStatusCode();

        var track = await Json(await api.Client().GetAsync($"/api/v1/track/{code}"));
        Assert.Equal(2_500_000, track.GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Equal("روغن", track.GetProperty("items").EnumerateArray().Single().GetProperty("title").GetString());
    }

    [Fact]
    public async Task Service_assigned_only_appears_in_mine_list_and_inbox()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician" }))).GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var list = await Json(await tech.GetAsync("/api/v1/cases?mine=true"));
        Assert.Contains(list.EnumerateArray(), c => c.GetProperty("id").GetGuid() == caseId);

        var inbox = await Json(await tech.GetAsync("/api/v1/inbox"));
        Assert.Contains(inbox.GetProperty("mine").EnumerateArray(), c => c.GetProperty("id").GetGuid() == caseId);
    }

    [Fact]
    public async Task Limited_viewer_sees_workshop_readonly_not_timeline()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, _) = await OpenCase(owner, ["روغن"]);
        const string diagnosis = "شمع خراب و کاربراتور نیاز به تنظیم";
        (await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}", new { diagnosis })).EnsureSuccessStatusCode();

        var oil = (await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"))).GetProperty("services").EnumerateArray().Single().GetProperty("id").GetGuid();
        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician" }))).GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var view = await Json(await tech.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal(diagnosis, view.GetProperty("diagnosis").GetString());
        Assert.False(view.GetProperty("canSeeTimeline").GetBoolean());
        Assert.Empty(view.GetProperty("timeline").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PatchAsJsonAsync($"/api/v1/cases/{caseId}", new { diagnosis = "x" })).StatusCode);
    }

    [Fact]
    public async Task Start_in_progress_creates_performer_for_assigned_technician()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (techId, mobile) = await AddTechWithPay(owner, new { commissionType = "percent", commissionPercent = 10, commissionBase = "case_total" });
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 2_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        await SetServiceStatus(tech, caseId, oil, "in_progress");

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var performer = await db.CaseServicePerformers.SingleAsync(p => p.CaseServiceId == oil && p.MembershipId == techId && p.VoidedAt == null);
        Assert.Equal(200_000, performer.ExpectedWageRials);
    }

    [Fact]
    public async Task Assigned_technician_can_save_my_service_note()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (techId, mobile) = await AddTechWithPay(owner, new { commissionType = "percent", commissionPercent = 10, commissionBase = "case_total" });
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        await owner.PatchAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}", new { agreedPriceRials = 1_000_000 });
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        await Json(await tech.PutAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/my-note", new { workNote = "فیلتر هم عوض شد" }));

        var svc = await Json(await tech.GetAsync($"/api/v1/cases/{caseId}/services/{oil}"));
        Assert.Equal("فیلتر هم عوض شد", svc.GetProperty("performers").EnumerateArray()
            .Single(p => p.GetProperty("isActive").GetBoolean()).GetProperty("workNote").GetString());
    }

    [Fact]
    public async Task Technician_cannot_record_performer_explicitly()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var oil = ServiceId(detail, "روغن");
        var mobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, role = "technician" }))).GetProperty("id").GetGuid();
        (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/assign", new { membershipIds = new[] { techId } }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await api.LoginAsync(mobile);
        await ArteApiFactory.SelectAsync(tech, tenantId);
        var res = await tech.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{oil}/performers", new { membershipId = techId });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Completing_all_services_does_not_auto_deliver_case()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false });
        var (caseId, detail) = await OpenCase(owner, ["روغن"]);
        var stageBefore = detail.GetProperty("stage").GetProperty("key").GetString();
        var svc = ServiceId(detail, "روغن");
        await ApproveService(owner, caseId, svc);

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("approved", after.GetProperty("services").EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal("ready_for_delivery", after.GetProperty("servicesSummary").GetProperty("key").GetString());
        Assert.Contains("آمادهٔ تحویل", after.GetProperty("servicesSummary").GetProperty("labelFa").GetString());
        // Stage unchanged; not delivered without an explicit transition.
        Assert.Equal(stageBefore, after.GetProperty("stage").GetProperty("key").GetString());
        Assert.NotEqual("delivered", after.GetProperty("stage").GetProperty("key").GetString());
    }

}

/// <summary>Pure commission helpers for case services (no API / Docker).</summary>
public sealed class CaseServiceCommissionTests
{
    [Fact]
    public void Commission_for_service_uses_agreed_price_when_no_linked_items()
    {
        var m = new Arte.Core.Identity.Membership
        {
            Role = Arte.Core.Identity.Roles.Technician,
            CommissionType = CommissionTypes.Percent, CommissionPercent = 10, CommissionBase = CommissionBases.CaseTotal,
        };
        var pay = Commission.ForService([], 2_000_000, m);
        Assert.Equal(2_000_000, pay.BaseRials);
        Assert.Equal(200_000, pay.CommissionRials);
    }

    [Fact]
    public void Cap_prefers_linked_item_sale_over_agreed_price()
    {
        var svc = new CaseService { Title = "t", AgreedPriceRials = 9_000_000 };
        Assert.Equal(9_000_000, Arte.Api.Cases.CaseServiceWages.CapRials(svc));
        Assert.Equal(9_000_000, Arte.Api.Cases.CaseServiceWages.CapRials(svc, []));

        var items = new[]
        {
            new CaseItem { Kind = ItemKinds.Labor, Title = "اجرت", UnitPriceRials = 1_000_000, Status = ItemStatuses.Used, Supplier = Suppliers.Shop },
            new CaseItem { Kind = ItemKinds.Part, Title = "قطعه", Quantity = 2, UnitPriceRials = 500_000, Status = ItemStatuses.Used, Supplier = Suppliers.Shop },
        };
        Assert.Equal(2_000_000, Arte.Api.Cases.CaseServiceWages.CapRials(svc, items));
        var pay = Commission.ForService(items, svc.AgreedPriceRials,
            new Commission.Terms(CommissionTypes.Percent, 10, null, CommissionBases.CaseTotal));
        Assert.Equal(2_000_000, pay.BaseRials);
        Assert.Equal(200_000, pay.CommissionRials);
    }

    [Fact]
    public void Work_type_terms_override_membership_default_without_equal_split()
    {
        var oil = new Commission.Terms(CommissionTypes.FixedPerCase, null, 400_000, CommissionBases.CaseTotal);
        var brakes = new Commission.Terms(CommissionTypes.Percent, 10, null, CommissionBases.CaseTotal);
        Assert.Equal(400_000, Commission.ForService([], 5_000_000, oil).CommissionRials);
        Assert.Equal(200_000, Commission.ForService([], 2_000_000, brakes).CommissionRials);
        Assert.Equal("oil.engine", Arte.Api.Cases.CaseServicePay.TryResolveCatalogKeyFromTitle("روغن موتور"));
        Assert.Null(Arte.Api.Cases.CaseServicePay.TryResolveCatalogKeyFromTitle("روغن"));
    }
}