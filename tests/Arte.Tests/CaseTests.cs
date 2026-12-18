using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class CaseTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> Open(HttpClient client, object? extra = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["mobile"] = ArteApiFactory.NewMobile(),
            ["customerName"] = "علی رضایی",
            ["newAsset"] = new { title = "Honda CG 125", identifier = "12345" },
            ["request"] = "موتور هنگام گرم شدن خاموش می‌شود",
            ["odometerKm"] = 23400,
        };
        if (extra is not null)
            foreach (var p in extra.GetType().GetProperties()) body[p.Name] = p.GetValue(extra);
        var created = await Json(await client.PostAsJsonAsync("/api/v1/cases", body));
        return await Json(await client.GetAsync($"/api/v1/cases/{created.GetProperty("id").GetGuid()}"));
    }

    private static Guid Primary(JsonElement detail) =>
        detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid();

    private static Guid TransitionTo(JsonElement detail, string stageName) =>
        detail.GetProperty("transitions").EnumerateArray()
            .First(t => t.GetProperty("toStage").GetProperty("name").GetString() == stageName).GetProperty("id").GetGuid();

    private static async Task<JsonElement> Run(HttpClient client, JsonElement detail, Guid transition, string? reason = null) =>
        await Json(await client.PostAsJsonAsync($"/api/v1/cases/{detail.GetProperty("id")}/transitions/{transition}", new { reason }));

    private static string StageKey(JsonElement detail) => detail.GetProperty("stage").GetProperty("key").GetString()!;

    [Fact]
    public async Task Quick_create_makes_customer_motorcycle_and_numbered_case_with_timeline()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var first = await Open(owner);
        var second = await Open(owner);

        Assert.Equal("received", StageKey(first));
        Assert.Equal(1, first.GetProperty("number").GetInt64());
        Assert.Equal(2, second.GetProperty("number").GetInt64());
        Assert.Equal("Honda CG 125", first.GetProperty("asset").GetProperty("title").GetString());
        Assert.Contains(first.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.opened");
    }

    [Fact]
    public async Task Full_happy_path_through_the_motorcycle_workflow()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        foreach (var expected in new[] { "diagnosing", "repairing", "review", "ready", "delivered" })
        {
            c = await Run(owner, c, Primary(c));
            Assert.Equal(expected, StageKey(c));
        }
        Assert.Equal("with_customer", c.GetProperty("custodyStatus").GetString());
        Assert.NotEqual(JsonValueKind.Null, c.GetProperty("closedAt").ValueKind);
    }

    [Fact]
    public async Task Assigned_technician_finishes_their_own_job_but_cannot_touch_others()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, displayName = "حسین", role = "technician" })))
            .GetProperty("id").GetGuid();
        var mine = await Open(owner, new { assigneeId = techId });
        var other = await Open(owner);
        var (tech, _) = await api.LoginAsync(techMobile);

        var list = await Json(await tech.GetAsync("/api/v1/cases"));
        Assert.Single(list.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync($"/api/v1/cases/{other.GetProperty("id")}")).StatusCode);

        var c = await Json(await tech.GetAsync($"/api/v1/cases/{mine.GetProperty("id")}"));
        c = await Run(tech, c, TransitionTo(c, "در حال تعمیر"));
        c = await Run(tech, c, Primary(c)); // پایان کار → بررسی استاد
        Assert.Equal("review", StageKey(c));
        // The technician cannot approve their own work.
        Assert.Empty(c.GetProperty("transitions").EnumerateArray());

        var ownerView = await Json(await owner.GetAsync($"/api/v1/cases/{mine.GetProperty("id")}"));
        ownerView = await Run(owner, ownerView, Primary(ownerView)); // تأیید؛ اطلاع به مشتری
        Assert.Equal("ready", StageKey(ownerView));
        var deliver = Primary(ownerView);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await tech.PostAsJsonAsync($"/api/v1/cases/{mine.GetProperty("id")}/transitions/{deliver}", new { })).StatusCode);
    }

    [Fact]
    public async Task Optional_steps_follow_the_business_settings()
    {
        var (owner, _) = await api.NewBusinessAsync();

        // No review: finishing the repair goes straight to "ready".
        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false })).EnsureSuccessStatusCode();
        var c = await Open(owner);
        c = await Run(owner, c, Primary(c));                         // عیب‌یابی
        Assert.Equal("repairing", StageKey(c = await Run(owner, c, Primary(c)))); // approval off → main step is repair
        c = await Run(owner, c, Primary(c));
        Assert.Equal("ready", StageKey(c));

        // Customer approval on: diagnosis leads to waiting for the customer.
        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireCustomerApproval = true, requireFinalReview = true })).EnsureSuccessStatusCode();
        var d = await Open(owner);
        d = await Run(owner, d, Primary(d));
        d = await Run(owner, d, Primary(d));
        Assert.Equal("awaiting_approval", StageKey(d));
        Assert.Equal("customer_approval", d.GetProperty("waitReason").GetString());
        d = await Run(owner, d, Primary(d));
        d = await Run(owner, d, Primary(d));
        Assert.Equal("review", StageKey(d));
    }

    [Fact]
    public async Task Upgrader_moves_an_old_business_onto_the_new_template()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var caseId = c.GetProperty("id").GetGuid();

        // Simulate the previous template: an active "testing" stage holding the case, approval switched on.
        using (var scope = api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<Arte.Core.Data.ArteDbContext>();
            var wf = await db.Workflows.Include(w => w.Stages).SingleAsync(w => w.IsDefault);
            var testing = new Arte.Core.Workflows.Stage { WorkflowId = wf.Id, Key = "testing", Name = "تست", Category = "active", Order = 5 };
            db.Stages.Add(testing);
            // The old template had no "review" stage at all: remove it, as production had it.
            var review = wf.Stages.Single(x => x.Key == "review");
            await db.Transitions.Where(t => t.FromStageId == review.Id || t.ToStageId == review.Id).ExecuteDeleteAsync();
            db.Stages.Remove(review);
            wf.Stages.Single(x => x.Key == "awaiting_approval").IsActive = true;
            await db.SaveChangesAsync();
            await db.Cases.Where(x => x.Id == caseId).ExecuteUpdateAsync(x => x.SetProperty(k => k.StageId, testing.Id));
        }

        (await owner.PutAsJsonAsync("/api/v1/settings/business", new { name = "تعمیرگاه تست" })).EnsureSuccessStatusCode();

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.Equal("review", StageKey(after));
        var keys = (await Json(await owner.GetAsync("/api/v1/workflow"))).GetProperty("stages").EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToList();
        Assert.DoesNotContain("testing", keys);
        Assert.DoesNotContain("awaiting_approval", keys);
    }

    [Fact]
    public async Task Case_number_can_be_searched_as_CASE_prefix()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await Open(owner);
        var second = await Open(owner);
        var hits = await Json(await owner.GetAsync("/api/v1/cases?q=CASE-2"));
        Assert.Equal(second.GetProperty("id").GetGuid(), Assert.Single(hits.EnumerateArray()).GetProperty("id").GetGuid());
        // Customer SMS is on by default: the SMS sent right after opening is the newest timeline event.
        Assert.Equal("customer.sms", hits[0].GetProperty("lastEvent").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Stale_transition_is_rejected_with_409()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var start = Primary(c);
        await Run(owner, c, start);
        var again = await owner.PostAsJsonAsync($"/api/v1/cases/{c.GetProperty("id")}/transitions/{start}", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Cancel_needs_a_reason()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var cancel = TransitionTo(c, "انصراف");
        var res = await owner.PostAsJsonAsync($"/api/v1/cases/{c.GetProperty("id")}/transitions/{cancel}", new { reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        c = await Run(owner, c, cancel, "مشتری منصرف شد");
        Assert.Equal("cancelled", StageKey(c));
    }

    [Fact]
    public async Task Delivered_case_can_be_reopened_under_warranty_with_a_reason()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        while (StageKey(c) != "delivered") c = await Run(owner, c, Primary(c));

        c = await Run(owner, c, TransitionTo(c, "پذیرش شد"), "همان صدا برگشت");
        Assert.Equal("received", StageKey(c));
        Assert.Equal(JsonValueKind.Null, c.GetProperty("closedAt").ValueKind);
        Assert.Contains(c.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.reopened");
    }

    [Fact]
    public async Task Reopen_is_blocked_when_warranty_until_has_passed()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var id = c.GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "labor", title = "تعمیر", unitPriceRials = 1_000_000, warrantyDays = 30 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments",
            new { amountRials = 1_000_000, method = "cash" }));
        while (StageKey(c) != "delivered") c = await Run(owner, c, Primary(c));
        Assert.NotEqual(JsonValueKind.Null, c.GetProperty("warrantyUntil").ValueKind);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<Arte.Core.Data.ArteDbContext>();
            var row = await db.Cases.SingleAsync(x => x.Id == id);
            row.WarrantyUntil = DateTimeOffset.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }

        var reopen = TransitionTo(await Json(await owner.GetAsync($"/api/v1/cases/{id}")), "پذیرش شد");
        var res = await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{reopen}", new { reason = "بعد از ضمانت" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("warranty_expired", await res.Content.ReadAsStringAsync());
        Assert.Equal("delivered", StageKey(await Json(await owner.GetAsync($"/api/v1/cases/{id}"))));
    }

    [Fact]
    public async Task New_case_can_point_to_a_recent_case_of_the_same_motorcycle()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        while (StageKey(c) != "delivered") c = await Run(owner, c, Primary(c));
        var assetId = c.GetProperty("asset").GetProperty("id").GetGuid();
        var mobile = c.GetProperty("customer").GetProperty("mobile").GetString();

        var suggestion = await Json(await owner.GetAsync($"/api/v1/cases/suggest-parent?assetId={assetId}"));
        Assert.Equal(c.GetProperty("id").GetGuid(), suggestion.GetProperty("id").GetGuid());

        var comeback = await Json(await owner.PostAsJsonAsync("/api/v1/cases",
            new { mobile, assetId, request = "همان مشکل", parentCaseId = c.GetProperty("id").GetGuid() }));
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{comeback.GetProperty("id")}"));
        Assert.Equal(c.GetProperty("number").GetInt64(), detail.GetProperty("parentCase").GetProperty("number").GetInt64());
        Assert.Equal("comeback", detail.GetProperty("relation").GetString());
    }

    [Fact]
    public async Task Intake_with_services_fuel_body_and_vehicle_details_but_no_plate()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            newAsset = new { title = "پژو ۲۰۶", kind = "car", attributes = new Dictionary<string, string> { ["brand"] = "پژو", ["model"] = "۲۰۶", ["year"] = "1398" } },
            requestedServices = new[] { "تعویض روغن", "ترمز" },
            fuelLevel = 2, bodyStatus = "damaged", bodyNotes = "خط روی درب جلو",
        }));
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{created.GetProperty("id")}"));
        Assert.Equal(2, c.GetProperty("requestedServices").GetArrayLength());
        Assert.Equal(2, c.GetProperty("fuelLevel").GetInt32());
        Assert.Equal("damaged", c.GetProperty("bodyStatus").GetString());
        Assert.Equal("پژو", c.GetProperty("asset").GetProperty("attributes").GetProperty("brand").GetString());

        // The plate is optional: work starts without it, and it can be added later.
        c = await Run(owner, c, Primary(c));
        Assert.Equal("diagnosing", StageKey(c));
    }

    [Fact]
    public async Task Free_typed_brand_and_model_are_stored_on_the_asset()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            request = "تست برند آزاد",
            newAsset = new
            {
                title = "Honda CB 125",
                kind = "motorcycle",
                attributes = new Dictionary<string, string> { ["brand"] = "Honda", ["model"] = "CB 125" },
            },
        }));
        var c = await Json(await owner.GetAsync($"/api/v1/cases/{created.GetProperty("id")}"));
        var attrs = c.GetProperty("asset").GetProperty("attributes");
        Assert.Equal("Honda", attrs.GetProperty("brand").GetString());
        Assert.Equal("CB 125", attrs.GetProperty("model").GetString());
        Assert.Equal("Honda CB 125", c.GetProperty("asset").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Waiting_for_parts_says_who_brings_them()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        c = await Run(owner, c, Primary(c)); // عیب‌یابی
        var parts = TransitionTo(c, "منتظر قطعه");

        var missing = await owner.PostAsJsonAsync($"/api/v1/cases/{c.GetProperty("id")}/transitions/{parts}", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Contains("wait_reason_required", await missing.Content.ReadAsStringAsync());

        c = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{c.GetProperty("id")}/transitions/{parts}", new { waitReason = "customer_parts" }));
        Assert.Equal("customer_parts", c.GetProperty("waitReason").GetString());

        // Leaving the waiting stage clears the reason.
        c = await Run(owner, c, Primary(c)); // قطعه رسید
        Assert.Equal(JsonValueKind.Null, c.GetProperty("waitReason").ValueKind);

        var inbox = await Json(await owner.GetAsync("/api/v1/inbox"));
        Assert.Contains(inbox.GetProperty("needsAction").EnumerateArray(),
            x => x.GetProperty("reasons").EnumerateArray().Any(r => r.GetProperty("code").GetString() == "unassigned"));
    }

    [Fact]
    public async Task Job_can_be_marked_stopped_and_shows_in_blocked_and_technician_inbox_is_their_own()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }))).GetProperty("id").GetGuid();
        var mine = await Open(owner, new { assigneeId = techId });
        await Open(owner);
        var (tech, _) = await api.LoginAsync(techMobile);

        var stopped = await Json(await tech.PostAsJsonAsync($"/api/v1/cases/{mine.GetProperty("id")}/wait", new { waitReason = "owner_decision" }));
        Assert.Equal("owner_decision", stopped.GetProperty("waitReason").GetString());

        var ownerInbox = await Json(await owner.GetAsync("/api/v1/inbox"));
        Assert.Contains(ownerInbox.GetProperty("blocked").EnumerateArray(), g => g.GetProperty("reason").GetString() == "owner_decision");

        var techInbox = await Json(await tech.GetAsync("/api/v1/inbox"));
        Assert.Single(techInbox.GetProperty("mine").EnumerateArray());
        Assert.Empty(techInbox.GetProperty("needsAction").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await tech.PostAsJsonAsync($"/api/v1/cases/{mine.GetProperty("id")}/wait", new { waitReason = "nonsense" })).StatusCode);
    }

    [Fact]
    public async Task Plate_lookup_finds_the_vehicle_and_owner_within_the_business_only()
    {
        var (a, _) = await api.NewBusinessAsync();
        var (b, _) = await api.NewBusinessAsync();
        var plate = $"{Random.Shared.Next(10, 99)}ب{Random.Shared.Next(100, 999)}-{Random.Shared.Next(10, 99)}";
        var c = await Json(await a.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "صاحب", request = "x",
            newAsset = new { title = "پژو ۲۰۶", identifier = plate, kind = "car" },
        }));
        Assert.NotEqual(Guid.Empty, c.GetProperty("id").GetGuid());

        var hit = await Json(await a.GetAsync($"/api/v1/assets/lookup?identifier={Uri.EscapeDataString(plate)}"));
        Assert.Equal("صاحب", hit.GetProperty("customer").GetProperty("fullName").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/v1/assets/lookup?identifier={Uri.EscapeDataString(plate)}")).StatusCode);
    }

    [Fact]
    public async Task Assignee_is_required_at_intake_unless_the_owner_turns_it_off()
    {
        var (owner, _) = await api.NewBusinessAsync(requireAssignee: true);
        var res = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), reportedProblems = new[] { "روشن نمی‌شود" } });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("assigneeId", await res.Content.ReadAsStringAsync());

        var me = await Json(await owner.GetAsync("/api/v1/me"));
        Assert.True(me.GetProperty("business").GetProperty("requireAssigneeOnIntake").GetBoolean());
        var staff = await Json(await owner.GetAsync("/api/v1/staff/assignable"));
        var ownerMember = staff[0].GetProperty("id").GetGuid();
        var ok = await Json(await owner.PostAsJsonAsync("/api/v1/cases",
            new { mobile = ArteApiFactory.NewMobile(), reportedProblems = new[] { "روشن نمی‌شود" }, assigneeId = ownerMember }));
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{ok.GetProperty("id")}"));
        Assert.Equal("روشن نمی‌شود", detail.GetProperty("reportedProblems")[0].GetString());

        // Problems and services are edited separately later.
        var edited = await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{ok.GetProperty("id")}",
            new { reportedProblems = new[] { "صدای غیرعادی" }, requestedServices = new[] { "تعویض روغن", "ترمز" } }));
        Assert.Equal(2, edited.GetProperty("requestedServices").GetArrayLength());
        Assert.Equal("صدای غیرعادی", edited.GetProperty("reportedProblems")[0].GetString());

        // A technician cannot change business settings.
        var techMobile = ArteApiFactory.NewMobile();
        await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" });
        var (tech, _) = await api.LoginAsync(techMobile);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PutAsJsonAsync("/api/v1/settings/business", new { requireAssigneeOnIntake = false })).StatusCode);
    }

    [Fact]
    public async Task Intake_needs_a_service_or_a_description()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var res = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile() });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var bad = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x", fuelLevel = 9 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Asset_of_another_customer_is_refused()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var res = await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), assetId = c.GetProperty("asset").GetProperty("id").GetGuid(), request = "x",
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Cases_never_cross_businesses()
    {
        var (a, _) = await api.NewBusinessAsync();
        var (b, _) = await api.NewBusinessAsync();
        var c = await Open(a);
        var id = c.GetProperty("id");

        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/v1/cases/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{Primary(c)}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync($"/api/v1/cases/{id}/notes", new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.DeleteAsync($"/api/v1/cases/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await b.GetAsync("/api/v1/cases"))).GetArrayLength());
    }

    [Fact]
    public async Task Case_soft_delete_and_restore_and_notes_and_dashboard()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await Open(owner);
        var id = c.GetProperty("id");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"/api/v1/cases/{id}/notes", new { text = "قطعه سفارش داده شد" })).StatusCode);
        var dash = await Json(await owner.GetAsync("/api/v1/dashboard"));
        Assert.Equal(1, dash.GetProperty("open").GetInt32());
        Assert.Equal(1, dash.GetProperty("unassigned").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/cases/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/cases/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await owner.GetAsync("/api/v1/dashboard"))).GetProperty("open").GetInt32());
        var restored = await Json(await owner.PostAsync($"/api/v1/cases/{id}/restore", null));
        Assert.Contains(restored.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.note_added");
    }

    [Fact]
    public async Task Technician_can_open_but_cannot_assign_or_change_price()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }))).GetProperty("id").GetGuid();
        var c = await Open(owner, new { assigneeId = techId });
        var (tech, _) = await api.LoginAsync(techMobile);
        var id = c.GetProperty("id");

        // A mechanic takes cars in (پذیرش), but cannot assign or change prices.
        Assert.Equal(HttpStatusCode.Created, (await tech.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/v1/cases/{id}/assign", new { assigneeId = (Guid?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PatchAsJsonAsync($"/api/v1/cases/{id}", new { estimatedAmountRials = 1 })).StatusCode);
        // A promised time in Tehran local time is accepted (stored as UTC).
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsJsonAsync($"/api/v1/cases/{id}",
            new { promisedAt = new DateTimeOffset(2026, 10, 3, 17, 0, 0, TimeSpan.FromHours(3.5)) })).StatusCode);
        // But they can record the diagnosis on their own job.
        Assert.Equal(HttpStatusCode.OK, (await tech.PatchAsJsonAsync($"/api/v1/cases/{id}", new { diagnosis = "شمع خراب" })).StatusCode);
    }

    [Fact]
    public async Task Request_types_default_to_other_support_multi_and_reject_invalid()
    {
        var (owner, _) = await api.NewBusinessAsync();

        var catalog = await Json(await owner.GetAsync("/api/v1/cases/request-types"));
        Assert.Equal(4, catalog.GetArrayLength());
        Assert.Equal("wrenching", catalog[0].GetProperty("key").GetString());
        Assert.Equal("سرویس و بازدید", catalog[0].GetProperty("title").GetString());
        Assert.Equal("تعمیر", catalog[2].GetProperty("title").GetString());
        Assert.Equal("other", catalog.EnumerateArray().Last().GetProperty("key").GetString());
        Assert.Equal("سایر درخواست", catalog.EnumerateArray().Last().GetProperty("title").GetString());

        var legacy = await Open(owner);
        Assert.Equal(1, legacy.GetProperty("requestTypes").GetArrayLength());
        Assert.Equal("other", legacy.GetProperty("requestTypes")[0].GetString());
        Assert.Equal("موتور هنگام گرم شدن خاموش می‌شود", legacy.GetProperty("request").GetString());

        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            request = "آچارکشی و تعمیر",
            requestTypes = new[] { "repair", "wrenching", "wrenching" },
            motorType = "geared",
        }));
        var multi = await Json(await owner.GetAsync($"/api/v1/cases/{created.GetProperty("id")}"));
        Assert.Equal(2, multi.GetProperty("requestTypes").GetArrayLength());
        Assert.Equal("wrenching", multi.GetProperty("requestTypes")[0].GetString());
        Assert.Equal("repair", multi.GetProperty("requestTypes")[1].GetString());

        var list = await Json(await owner.GetAsync("/api/v1/cases"));
        var card = list.EnumerateArray().First(c => c.GetProperty("id").GetGuid() == created.GetProperty("id").GetGuid());
        Assert.Equal(2, card.GetProperty("requestTypes").GetArrayLength());

        var patched = await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{created.GetProperty("id")}",
            new { requestTypes = new[] { "diagnosis", "other" } }));
        Assert.Equal("diagnosis", patched.GetProperty("requestTypes")[0].GetString());
        Assert.Equal("other", patched.GetProperty("requestTypes")[1].GetString());

        var bad = await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "x", requestTypes = new[] { "not-a-type" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("requestTypes", await bad.Content.ReadAsStringAsync());

        var empty = await owner.PatchAsJsonAsync($"/api/v1/cases/{created.GetProperty("id")}", new { requestTypes = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Create_with_only_explicit_request_types_succeeds()
    {
        var (owner, _) = await api.NewBusinessAsync();
        // Use «other» so default motorcycle checklist bindings do not require motorType;
        // this test is about empty content + explicit types (decision A), not checklist gates.
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            requestTypes = new[] { "other" },
        }));
        var id = created.GetProperty("id").GetGuid();
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Contains(detail.GetProperty("requestTypes").EnumerateArray(), x => x.GetString() == "other");
        Assert.Equal(0, detail.GetProperty("reportedProblems").GetArrayLength());
        Assert.Equal(0, detail.GetProperty("requestedServices").GetArrayLength());
        Assert.True(string.IsNullOrEmpty(detail.GetProperty("request").GetString()));
    }

    [Fact]
    public async Task Create_without_content_or_explicit_request_types_fails()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var res = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile() });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("ایراد", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_accepts_sendCustomerSms_false_and_still_opens_the_case()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            request = "بدون پیامک",
            requestTypes = new[] { "other" },
            sendCustomerSms = false,
        }));
        Assert.True(created.TryGetProperty("id", out _));
        Assert.True(!created.TryGetProperty("smsNotice", out var notice) || notice.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(notice.GetString()));
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{created.GetProperty("id")}"));
        Assert.Equal("بدون پیامک", detail.GetProperty("request").GetString());
    }

    [Fact]
    public async Task Empty_stored_request_types_read_as_other_without_losing_details()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var c = await Open(owner, new { reportedProblems = new[] { "روشن نمی‌شود" }, requestedServices = new[] { "تعویض روغن" } });
        var id = c.GetProperty("id").GetGuid();

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<Arte.Core.Data.ArteDbContext>();
            var row = await db.Cases.SingleAsync(x => x.Id == id);
            row.RequestTypes = [];
            await db.SaveChangesAsync();
        }

        var again = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal("other", again.GetProperty("requestTypes")[0].GetString());
        Assert.Equal("روشن نمی‌شود", again.GetProperty("reportedProblems")[0].GetString());
        Assert.Equal("تعویض روغن", again.GetProperty("requestedServices")[0].GetString());

        var (otherBiz, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await otherBiz.GetAsync($"/api/v1/cases/{id}")).StatusCode);
    }
}
