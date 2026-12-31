using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Surveys;
using Arte.Core.Data;
using Arte.Core.Surveys;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Report hub (plan 50, phases 3–5): profit, losses, work, satisfaction.</summary>
[Collection(ApiCollection.Name)]
public sealed class ReportV2Tests(ArteApiFactory api)
{
    private static readonly string[] Routes = ["overview", "profit", "losses", "work", "satisfaction"];

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Q(DateTimeOffset from, DateTimeOffset to, string? extra = null)
    {
        var q = $"from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";
        return extra is null ? q : $"{q}&{extra}";
    }

    private static (DateTimeOffset From, DateTimeOffset To) Around(DateTimeOffset at) => (at.AddHours(-1), at.AddHours(1));

    private static async Task<JsonElement> DeliverAsync(HttpClient owner, Guid caseId)
    {
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "delivered")
        {
            var primary = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{primary}", new { allowCredit = true }));
        }
        return detail;
    }

    private async Task BackdateDeliveryAsync(Guid tenantId, Guid caseId, DateTimeOffset first)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var row = await db.Cases.SingleAsync(c => c.Id == caseId);
        row.FirstDeliveredAt = first;
        foreach (var line in await db.CaseItems.Where(i => i.CaseId == caseId).ToListAsync())
            line.UsedAt = first;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Routes_need_reports_view_show_profit_to_supervisor_with_reports_and_other_tenant_is_empty()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician", displayName = "مکانیک" }));
        var supervisorMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = supervisorMobile, role = "supervisor", displayName = "استاد" }));
        var (tech, _) = await api.LoginAsync(techMobile);
        var (supervisor, _) = await api.LoginAsync(supervisorMobile);
        var (other, _) = await api.NewBusinessAsync();
        var (from, to) = Around(DateTimeOffset.UtcNow);

        foreach (var route in Routes)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync($"/api/v1/reports/{route}?{Q(from, to)}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync($"/api/v1/reports/{route}?{Q(from, to)}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"/api/v1/reports/overview?{Q(to, from)}")).StatusCode);

        // Doc 66 §5: the owner grants profit and purchase cost to a senior; report access alone does not.
        var supRow = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(x => x.GetProperty("mobile").GetString() == supervisorMobile);
        (await owner.PatchAsJsonAsync($"/api/v1/staff/{supRow.GetProperty("id").GetGuid()}",
            new { permissions = new[] { "cases.view_all", "cases.work", "reports.view", "reports.profit" } })).EnsureSuccessStatusCode();
        var supProfit = await Json(await supervisor.GetAsync($"/api/v1/reports/profit?{Q(from, to)}"));
        Assert.Equal(JsonValueKind.Number, supProfit.GetProperty("approximateProfitRials").ValueKind);
        Assert.Equal(JsonValueKind.Number, supProfit.GetProperty("partsCostRials").ValueKind);
        Assert.Equal(JsonValueKind.Number, supProfit.GetProperty("staffPayRials").ValueKind);
        var supOverview = await Json(await supervisor.GetAsync($"/api/v1/reports/overview?{Q(from, to)}"));
        Assert.Equal(JsonValueKind.Object, supOverview.GetProperty("profit").ValueKind);

        var otherOverview = await Json(await other.GetAsync($"/api/v1/reports/overview?{Q(from, to)}"));
        Assert.Equal(0, otherOverview.GetProperty("work").GetProperty("deliveredCount").GetInt32());
        Assert.Equal(0, (await Json(await other.GetAsync($"/api/v1/reports/profit?{Q(from, to)}"))).GetProperty("salesRials").GetInt64());
        Assert.Equal(0, (await Json(await other.GetAsync($"/api/v1/reports/losses?{Q(from, to)}"))).GetProperty("customerDamages").GetProperty("count").GetInt32());
        Assert.Equal(0, (await Json(await other.GetAsync($"/api/v1/reports/work?{Q(from, to)}"))).GetProperty("delivered").GetInt32());
    }

    [Fact]
    public async Task Reopen_does_not_change_prior_month_profit_and_case_list_matches_gross()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "تحویل اول",
            newAsset = new { title = "پژو", kind = "car" },
        }));
        var id = created.GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه", unitCostRials = 1_000_000, unitPriceRials = 3_000_000,
        }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "labor", title = "اجرت", unitPriceRials = 2_000_000,
        }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 5_000_000, method = "cash" }));
        var delivered = await DeliverAsync(owner, id);
        var reopen = delivered.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{reopen.GetProperty("id").GetGuid()}", new { reason = "بازگشایی برای آزمون" }));

        var first = DateTimeOffset.UtcNow.AddDays(-40);
        await BackdateDeliveryAsync(tenantId, id, first);
        var (oldFrom, oldTo) = Around(first);

        var oldProfit = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(oldFrom, oldTo, "pageSize=100")}"));
        Assert.Equal(5_000_000, oldProfit.GetProperty("salesRials").GetInt64());
        Assert.Equal(2_000_000, oldProfit.GetProperty("laborAndServicesRials").GetInt64());
        Assert.Equal(3_000_000, oldProfit.GetProperty("partsSalesRials").GetInt64());
        Assert.Equal(1_000_000, oldProfit.GetProperty("partsCostRials").GetInt64());
        Assert.Equal(4_000_000, oldProfit.GetProperty("grossProfitRials").GetInt64());
        var listed = oldProfit.GetProperty("cases").GetProperty("items").EnumerateArray().Sum(i => i.GetProperty("profitRials").GetInt64());
        Assert.Equal(oldProfit.GetProperty("grossProfitRials").GetInt64(), listed);
        var oldOverview = await Json(await owner.GetAsync($"/api/v1/reports/overview?{Q(oldFrom, oldTo)}"));
        Assert.Equal(oldProfit.GetProperty("approximateProfitRials").GetInt64(), oldOverview.GetProperty("profit").GetProperty("approximateProfitRials").GetInt64());

        var (nowFrom, nowTo) = Around(DateTimeOffset.UtcNow);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "بعد از تحویل", unitCostRials = 500_000, unitPriceRials = 4_000_000,
        }));
        await DeliverAsync(owner, id);

        var stillOld = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(oldFrom, oldTo)}"));
        Assert.Equal(5_000_000, stillOld.GetProperty("salesRials").GetInt64());
        Assert.Equal(oldProfit.GetProperty("approximateProfitRials").GetInt64(), stillOld.GetProperty("approximateProfitRials").GetInt64());
        var nowProfit = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(nowFrom, nowTo)}"));
        Assert.Equal(4_000_000, nowProfit.GetProperty("salesRials").GetInt64());
        Assert.Equal(0, (await Json(await owner.GetAsync($"/api/v1/reports/overview?{Q(nowFrom, nowTo)}"))).GetProperty("work").GetProperty("deliveredCount").GetInt32());
    }

    [Fact]
    public async Task Compensation_shop_loss_is_not_double_counted_in_profit()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "جبران",
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        var damageId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages", new { amountRials = 500_000 }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه جبرانی", unitPriceRials = 900_000, unitCostRials = 200_000, status = "used",
            customerDamageId = damageId, compensationExcessMode = "shop_loss",
        }));
        await DeliverAsync(owner, id);
        var ownerId = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(s => s.GetProperty("role").GetString() == "owner").GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync("/api/v1/shop-losses", new { amountRials = 100_000, caseId = id, responsibleUserId = ownerId, internalNote = "زیان جدا" }));

        var (from, to) = Around(DateTimeOffset.UtcNow);
        var profit = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(from, to, "pageSize=100")}"));
        Assert.Equal(0, profit.GetProperty("salesRials").GetInt64());
        Assert.Equal(200_000, profit.GetProperty("partsCostRials").GetInt64());
        Assert.Equal(-200_000, profit.GetProperty("grossProfitRials").GetInt64());
        Assert.Equal(100_000, profit.GetProperty("shopLossRials").GetInt64());
        var staff = profit.GetProperty("staffPayRials").GetInt64();
        Assert.Equal(-200_000 - staff - 100_000, profit.GetProperty("approximateProfitRials").GetInt64());
        Assert.Equal(profit.GetProperty("grossProfitRials").GetInt64(),
            profit.GetProperty("cases").GetProperty("items").EnumerateArray().Sum(i => i.GetProperty("profitRials").GetInt64()));

        var losses = await Json(await owner.GetAsync($"/api/v1/reports/losses?{Q(from, to)}"));
        Assert.Equal(500_000, losses.GetProperty("customerDamages").GetProperty("pledgedRials").GetInt64());
        Assert.Equal(100_000, losses.GetProperty("shopLosses").GetProperty("countedInProfitRials").GetInt64());
        Assert.Equal(200_000, losses.GetProperty("compensationCost").GetProperty("totalRials").GetInt64());
        var linked = losses.GetProperty("shopLosses").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("linkedToCompensation").GetBoolean());
        Assert.Equal(400_000, linked.GetProperty("amountRials").GetInt64());
        var counted = losses.GetProperty("shopLosses").GetProperty("items").EnumerateArray()
            .Where(i => !i.GetProperty("linkedToCompensation").GetBoolean()).Sum(i => i.GetProperty("amountRials").GetInt64());
        Assert.Equal(100_000, counted);
        var card = (await Json(await owner.GetAsync($"/api/v1/reports/overview?{Q(from, to)}"))).GetProperty("losses").GetProperty("totalRials").GetInt64();
        Assert.Equal(300_000, card);
        Assert.NotEqual(500_000, card);
    }

    [Fact]
    public async Task Loss_in_Azar_on_a_Mehr_case_affects_only_Azar()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "مهر",
            newAsset = new { title = "پژو", kind = "car" },
        }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه مهر", unitCostRials = 1_000_000, unitPriceRials = 3_000_000,
        }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 3_000_000, method = "cash" }));
        await DeliverAsync(owner, id);
        var mehr = DateTimeOffset.UtcNow.AddDays(-40);
        await BackdateDeliveryAsync(tenantId, id, mehr);
        var (mehrFrom, mehrTo) = Around(mehr);
        var before = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(mehrFrom, mehrTo)}"));
        Assert.Equal(3_000_000, before.GetProperty("salesRials").GetInt64());
        Assert.Equal(0, before.GetProperty("shopLossRials").GetInt64());

        var ownerId = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(s => s.GetProperty("role").GetString() == "owner").GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync("/api/v1/shop-losses", new { amountRials = 70_000, caseId = id, responsibleUserId = ownerId, internalNote = "زیان آذر" }));

        var afterMehr = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(mehrFrom, mehrTo)}"));
        Assert.Equal(before.GetProperty("salesRials").GetInt64(), afterMehr.GetProperty("salesRials").GetInt64());
        Assert.Equal(before.GetProperty("approximateProfitRials").GetInt64(), afterMehr.GetProperty("approximateProfitRials").GetInt64());
        Assert.Equal(0, afterMehr.GetProperty("shopLossRials").GetInt64());

        var (azarFrom, azarTo) = Around(DateTimeOffset.UtcNow);
        var azar = await Json(await owner.GetAsync($"/api/v1/reports/profit?{Q(azarFrom, azarTo)}"));
        Assert.Equal(0, azar.GetProperty("salesRials").GetInt64());
        Assert.Equal(70_000, azar.GetProperty("shopLossRials").GetInt64());
        Assert.Equal(1, (await Json(await owner.GetAsync($"/api/v1/reports/losses?{Q(azarFrom, azarTo)}"))).GetProperty("shopLosses").GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await Json(await owner.GetAsync($"/api/v1/reports/losses?{Q(mehrFrom, mehrTo)}"))).GetProperty("shopLosses").GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Work_attributes_completed_services_to_performers_and_supervisor_sees_pay()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { requireFinalReview = false, offeredServiceKeys = new[] { "moto.engine" } });
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician", displayName = "شاگرد" }))).GetProperty("id").GetGuid();
        var supervisorMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = supervisorMobile, role = "supervisor", displayName = "استاد" }));
        var (supervisor, _) = await api.LoginAsync(supervisorMobile);

        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "کار",
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        var svc = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services", new { catalogKey = "moto.engine", agreedPriceRials = 1_000_000 }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services/{svc}/performers", new { membershipId = techId }));
        foreach (var status in new[] { "in_progress", "awaiting_review", "approved" })
            await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services/{svc}/status", new { status, reason = "آزمون" }));
        await DeliverAsync(owner, id);

        var dropped = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "لغو",
        }))).GetProperty("id").GetGuid();
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{dropped}"));
        var cancel = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("toStage").GetProperty("category").GetString() == "cancelled");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{dropped}/transitions/{cancel.GetProperty("id").GetGuid()}", new { reason = "انصراف مشتری" }));

        var responsible = (await Json(await owner.GetAsync($"/api/v1/cases/{id}"))).GetProperty("survey").GetProperty("responsible");
        Assert.Contains(responsible.EnumerateArray(), n => n.GetString() == "شاگرد");

        var (from, to) = Around(DateTimeOffset.UtcNow);
        var work = await Json(await supervisor.GetAsync($"/api/v1/reports/work?{Q(from, to)}"));
        Assert.Equal(1, work.GetProperty("delivered").GetInt32());
        Assert.Equal(1, work.GetProperty("cancelled").GetInt32());
        Assert.Equal(work.GetProperty("delivered").GetInt32(), work.GetProperty("deliveredCases").GetProperty("items").GetArrayLength());
        var people = work.GetProperty("byStaff").EnumerateArray().ToList();
        var performer = people.Single(p => p.GetProperty("name").GetString() == "شاگرد");
        Assert.Equal(1, performer.GetProperty("completedServices").GetInt32());
        Assert.Equal(JsonValueKind.Number, performer.GetProperty("incomeRials").ValueKind);
        Assert.Equal(1, people.Sum(p => p.GetProperty("completedServices").GetInt32()));
        Assert.DoesNotContain(people, p => p.GetProperty("name").GetString() == "مالک تست" && p.GetProperty("completedServices").GetInt32() > 0);
    }

    [Fact]
    public async Task Response_rate_is_answered_among_surveys_sent_in_range()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();

        async Task<(Guid Id, string Code)> Open()
        {
            var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
            {
                mobile = ArteApiFactory.NewMobile(), customerName = "سیما", request = "نظر",
                newAsset = new { title = "هوندا", kind = "motorcycle" },
            }))).GetProperty("id").GetGuid();
            var code = (await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"))).GetProperty("trackingCode").GetString()!;
            return (caseId, code);
        }

        var a = await Open();
        var b = await Open();
        var c = await Open();
        await DeliverAsync(owner, a.Id);
        await DeliverAsync(owner, b.Id);
        await DeliverAsync(owner, c.Id);
        var due = (await Json(await owner.GetAsync($"/api/v1/cases/{c.Id}"))).GetProperty("survey").GetProperty("dueAt").GetDateTimeOffset();
        // The sender returns every tenant's accepted SMS, including invites left by other tests.
        await api.Services.GetRequiredService<SurveySender>().RunOnceAsync(CancellationToken.None, SurveyRules.IntoSendingHours(due.AddMinutes(1)));
        foreach (var item in new[] { a, b, c })
            Assert.Equal("sent", (await Json(await owner.GetAsync($"/api/v1/cases/{item.Id}"))).GetProperty("survey").GetProperty("state").GetString());

        async Task Answer(string code, int rating)
        {
            var track = await Json(await api.Client().GetAsync($"/api/v1/track/{code}"));
            var answers = track.GetProperty("survey").GetProperty("questions").EnumerateArray()
                .Select(q => new { questionId = q.GetProperty("id").GetGuid(), rating }).ToArray();
            Assert.Equal(HttpStatusCode.NoContent, (await api.Client().PostAsJsonAsync($"/api/v1/track/{code}/survey", new { answers })).StatusCode);
        }

        await Answer(a.Code, 5);
        await Answer(c.Code, 2);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var invite = await db.SurveyInvites.SingleAsync(i => i.CaseId == c.Id);
            invite.SentAt = DateTimeOffset.UtcNow.AddDays(-40);
            await db.SaveChangesAsync();
        }

        var reopened = await Json(await owner.GetAsync($"/api/v1/cases/{b.Id}"));
        var reopen = reopened.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{b.Id}/transitions/{reopen.GetProperty("id").GetGuid()}", new { reason = "تحویل دوباره" }));
        await DeliverAsync(owner, b.Id);
        Assert.Equal("sent", (await Json(await owner.GetAsync($"/api/v1/cases/{b.Id}"))).GetProperty("survey").GetProperty("state").GetString());

        var sentAt = (await Json(await owner.GetAsync($"/api/v1/cases/{a.Id}"))).GetProperty("survey").GetProperty("sentAt").GetDateTimeOffset();
        var report = await Json(await owner.GetAsync($"/api/v1/reports/satisfaction?{Q(sentAt.AddMinutes(-5), sentAt.AddMinutes(5))}"));
        Assert.Equal(2, report.GetProperty("sent").GetInt32());
        Assert.Equal(1, report.GetProperty("responses").GetInt32());
        Assert.Equal(50, report.GetProperty("responseRatePercent").GetInt32());
    }
}
