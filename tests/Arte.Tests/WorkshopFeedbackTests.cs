using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

/// <summary>Doc 66 items 1–5: mechanic access, apprentice with a senior, acquisition source, finance visibility, staff documents.</summary>
[Collection(ApiCollection.Name)]
public sealed class WorkshopFeedbackTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(Guid Id, HttpClient Client)> MemberAsync(HttpClient owner, string role)
    {
        var mobile = ArteApiFactory.NewMobile();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile, displayName = role, role }))).GetProperty("id").GetGuid();
        return (id, (await api.LoginAsync(mobile)).Item1);
    }

    private static async Task<(Guid Id, JsonElement Detail)> OpenCase(HttpClient c, Guid? assigneeId = null, string? mobile = null)
    {
        var id = (await Json(await c.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = mobile ?? ArteApiFactory.NewMobile(), customerName = "مشتری", request = "سرویس",
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
            requestedServices = new[] { "روغن", "ترمز" }, assigneeId,
        }))).GetProperty("id").GetGuid();
        return (id, await Json(await c.GetAsync($"/api/v1/cases/{id}")));
    }

    private static Guid ServiceId(JsonElement detail, string title) =>
        detail.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("title").GetString() == title).GetProperty("id").GetGuid();

    private static async Task Assign(HttpClient owner, Guid caseId, Guid serviceId, Guid membershipId) =>
        Assert.True((await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/services/{serviceId}/assign", new { membershipIds = new[] { membershipId } })).IsSuccessStatusCode);

    private static async Task<Guid[]> CaseIds(HttpClient c) =>
        (await Json(await c.GetAsync("/api/v1/cases?all=true"))).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();

    // ───────── 1. mechanic ─────────

    [Fact]
    public async Task A_mechanic_lists_only_his_cases_and_cannot_open_others()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (mechId, mech) = await MemberAsync(owner, "technician");
        var (theirs, _) = await OpenCase(owner);
        var (mine, detail) = await OpenCase(owner);
        await Assign(owner, mine, ServiceId(detail, "روغن"), mechId);

        Assert.Equal([mine], await CaseIds(mech));
        Assert.Equal(HttpStatusCode.NotFound, (await mech.GetAsync($"/api/v1/cases/{theirs}")).StatusCode);
        // A service-only mechanic may read the damage list of his case (was 404).
        Assert.Equal(HttpStatusCode.OK, (await mech.GetAsync($"/api/v1/cases/{mine}/customer-damages")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mech.GetAsync($"/api/v1/cases/{theirs}/customer-damages")).StatusCode);
    }

    [Fact]
    public async Task A_mechanic_finds_a_known_customer_by_full_mobile_and_can_register_a_new_one()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (_, mech) = await MemberAsync(owner, "technician");
        var known = ArteApiFactory.NewMobile();
        await OpenCase(owner, mobile: known);

        var hit = await Json(await mech.GetAsync($"/api/v1/customers/lookup?mobile={known}"));
        Assert.Equal("مشتری", hit.GetProperty("fullName").GetString());
        Assert.Single(hit.GetProperty("assets").EnumerateArray());

        var fresh = ArteApiFactory.NewMobile();
        Assert.Equal(HttpStatusCode.NotFound, (await mech.GetAsync($"/api/v1/customers/lookup?mobile={fresh}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await mech.PostAsJsonAsync("/api/v1/customers", new { mobile = fresh, fullName = "تازه" })).StatusCode);
        // Browsing the whole list stays closed, and so does editing.
        Assert.Equal(HttpStatusCode.Forbidden, (await mech.GetAsync("/api/v1/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mech.DeleteAsync($"/api/v1/customers/{hit.GetProperty("id").GetGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Customer_lookup_never_crosses_businesses()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        await OpenCase(owner, mobile: mobile);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/customers/lookup?mobile={mobile}")).StatusCode);
    }

    // ───────── 2. apprentice ─────────

    [Fact]
    public async Task An_apprentice_sees_his_seniors_cases_and_his_own_services_without_money()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (seniorId, _) = await MemberAsync(owner, "supervisor");
        var (appId, apprentice) = await MemberAsync(owner, "apprentice");
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { mentorId = seniorId })).EnsureSuccessStatusCode();

        var (seniors, _) = await OpenCase(owner, assigneeId: seniorId);
        var (served, detail) = await OpenCase(owner);
        var oil = ServiceId(detail, "روغن");
        await Assign(owner, served, oil, appId);
        var (unrelated, _) = await OpenCase(owner);

        var ids = await CaseIds(apprentice);
        Assert.Equal(new[] { seniors, served }.Order(), ids.Order());
        Assert.Equal(HttpStatusCode.NotFound, (await apprentice.GetAsync($"/api/v1/cases/{unrelated}")).StatusCode);

        var own = await Json(await apprentice.GetAsync($"/api/v1/cases/{served}"));
        Assert.DoesNotContain("agreedPriceRials\":1", own.GetRawText());
        Assert.False(own.GetProperty("services").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == oil).GetProperty("access").GetProperty("canSeePrice").GetBoolean());
        // Works on his own service only.
        Assert.True((await apprentice.PostAsJsonAsync($"/api/v1/cases/{served}/services/{oil}/status", new { status = "in_progress" })).IsSuccessStatusCode);
        Assert.False((await apprentice.PostAsJsonAsync($"/api/v1/cases/{served}/services/{ServiceId(detail, "ترمز")}/status", new { status = "in_progress" })).IsSuccessStatusCode);
        var seniorCase = await Json(await apprentice.GetAsync($"/api/v1/cases/{seniors}"));
        Assert.False(seniorCase.GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await apprentice.GetAsync($"/api/v1/cases/{seniors}/customer-damages")).StatusCode);
    }

    [Fact]
    public async Task Only_an_apprentice_gets_a_senior_and_the_senior_must_be_one()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (mechId, _) = await MemberAsync(owner, "technician");
        var (seniorId, _) = await MemberAsync(owner, "supervisor");
        var (appId, _) = await MemberAsync(owner, "apprentice");
        var (other, _) = await api.NewBusinessAsync();
        var (foreignSenior, _) = await MemberAsync(other, "supervisor");

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { mentorId = mechId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { mentorId = foreignSenior })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PatchAsJsonAsync($"/api/v1/staff/{mechId}", new { mentorId = seniorId })).StatusCode);
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { mentorId = seniorId })).EnsureSuccessStatusCode();
        var row = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == appId);
        Assert.Equal(seniorId, row.GetProperty("mentorId").GetGuid());
    }

    // ───────── 3. acquisition source ─────────

    [Fact]
    public async Task Source_is_recorded_edited_with_history_filtered_and_reported()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (_, mech) = await MemberAsync(owner, "technician");
        var defaults = (await Json(await mech.GetAsync("/api/v1/acquisition-sources"))).GetProperty("items").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("اینستاگرام", defaults);

        var mobile = ArteApiFactory.NewMobile();
        var id = (await Json(await mech.PostAsJsonAsync("/api/v1/customers", new { mobile, acquisitionSource = "اینستاگرام" }))).GetProperty("id").GetGuid();
        (await mech.PutAsJsonAsync($"/api/v1/customers/{id}/source", new { source = "دوست یا آشنا" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/v1/customers/{id}/source", new { source = "چیز دیگر" })).StatusCode);

        var history = (await Json(await owner.GetAsync($"/api/v1/customers/{id}/source-history"))).EnumerateArray().ToList();
        Assert.Equal(2, history.Count);
        Assert.Equal("دوست یا آشنا", history[0].GetProperty("to").GetString());
        Assert.Equal("اینستاگرام", history[0].GetProperty("from").GetString());

        var listed = (await Json(await owner.GetAsync($"/api/v1/customers?source={Uri.EscapeDataString("دوست یا آشنا")}"))).EnumerateArray().ToList();
        Assert.Equal(id, Assert.Single(listed).GetProperty("id").GetGuid());

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-2).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(2).ToString("O"));
        var report = await Json(await owner.GetAsync($"/api/v1/reports/acquisition?from={from}&to={to}"));
        Assert.Equal(1, report.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("source").GetString() == "دوست یا آشنا").GetProperty("customers").GetInt32());
        Assert.Equal(HttpStatusCode.Forbidden, (await mech.GetAsync($"/api/v1/reports/acquisition?from={from}&to={to}")).StatusCode);

        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/v1/customers/{id}/source", new { source = "اینستاگرام" })).StatusCode);
        (await owner.PutAsJsonAsync("/api/v1/settings/acquisition-sources", new { items = new[] { "بنر", "اینستاگرام" } })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await mech.PutAsJsonAsync("/api/v1/settings/acquisition-sources", new { items = new[] { "x" } })).StatusCode);
    }

    // ───────── 4. finance ─────────

    [Fact]
    public async Task A_senior_with_reports_sees_profit_and_deposits_and_without_reports_does_not()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (seniorId, senior) = await MemberAsync(owner, "supervisor");
        var (caseId, _) = await OpenCase(owner);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items", new { kind = "part", title = "لنت", quantity = 1, unitCostRials = 500_000, unitPriceRials = 900_000 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 300_000, method = "cash" }));

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-2).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(2).ToString("O"));
        // Report access alone shows no purchase price or profit; the owner grants that separately.
        Assert.Equal(HttpStatusCode.Forbidden, (await senior.GetAsync($"/api/v1/reports/deposits?from={from}&to={to}")).StatusCode);
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{seniorId}", new { permissions = new[] { "cases.create", "cases.view_all", "cases.work", "reports.view", "reports.profit" } })).EnsureSuccessStatusCode();
        var profit = await Json(await senior.GetAsync($"/api/v1/reports/profit?from={from}&to={to}"));
        Assert.Equal(JsonValueKind.Number, profit.GetProperty("approximateProfitRials").ValueKind);
        var deposits = await Json(await senior.GetAsync($"/api/v1/reports/deposits?from={from}&to={to}"));
        Assert.Equal(300_000, deposits.GetProperty("totalRials").GetInt64());
        var detail = await Json(await senior.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.True(detail.GetProperty("billing").GetProperty("canSeeCost").GetBoolean());

        (await owner.PatchAsJsonAsync($"/api/v1/staff/{seniorId}", new { permissions = new[] { "cases.create", "cases.work" } })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await senior.GetAsync($"/api/v1/reports/deposits?from={from}&to={to}")).StatusCode);
        detail = await Json(await senior.GetAsync($"/api/v1/cases/{caseId}"));
        Assert.False(detail.GetProperty("billing").GetProperty("canSeeCost").GetBoolean());
    }

    // ───────── 5. staff documents ─────────

    private static MultipartFormDataContent Doc(Guid member, string kind, long? amount = null)
    {
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var form = new MultipartFormDataContent
        {
            { new StringContent(member.ToString()), "membershipId" },
            { new StringContent(kind), "kind" },
            { new StringContent("2026-12-30"), "handedOn" },
            { file, "file", "doc.jpg" },
        };
        if (amount is { } a) form.Add(new StringContent(a.ToString()), "amountRials");
        return form;
    }

    [Fact]
    public async Task Staff_documents_are_for_the_owner_and_the_apprentices_own_senior_with_full_history()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (seniorId, senior) = await MemberAsync(owner, "supervisor");
        var (_, otherSenior) = await MemberAsync(owner, "supervisor");
        var (appId, apprentice) = await MemberAsync(owner, "apprentice");
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{appId}", new { mentorId = seniorId })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/v1/staff-documents", Doc(appId, "safteh"))).StatusCode);
        var id = (await Json(await owner.PostAsync("/api/v1/staff-documents", Doc(appId, "safteh", 1_000_000_000)))).GetProperty("id").GetGuid();

        (await owner.PatchAsJsonAsync($"/api/v1/staff-documents/{id}", new { returnedOn = "2026-12-31", returnedTo = "خودش" })).EnsureSuccessStatusCode();

        var seen = (await Json(await senior.GetAsync($"/api/v1/staff-documents?membershipId={appId}"))).EnumerateArray().ToList();
        Assert.Equal(1_000_000_000, Assert.Single(seen).GetProperty("amountRials").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await senior.GetAsync($"/api/v1/staff-documents/{id}/file")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await senior.PostAsync("/api/v1/staff-documents", Doc(appId, "national_card"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await senior.DeleteAsync($"/api/v1/staff-documents/{id}")).StatusCode);

        foreach (var client in new[] { otherSenior, apprentice })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/staff-documents?membershipId={appId}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/staff-documents/{id}/file")).StatusCode);
        }
        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/staff-documents/{id}/file")).StatusCode);

        (await owner.DeleteAsync($"/api/v1/staff-documents/{id}")).EnsureSuccessStatusCode();
        Assert.Empty((await Json(await owner.GetAsync($"/api/v1/staff-documents?membershipId={appId}"))).EnumerateArray());
        (await owner.PostAsync($"/api/v1/staff-documents/{id}/restore", null)).EnsureSuccessStatusCode();

        var types = (await Json(await owner.GetAsync($"/api/v1/staff-documents/{id}/history"))).EnumerateArray()
            .Select(x => x.GetProperty("type").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "added", "returned", "viewed", "deleted", "restored" }, types);
    }
}
