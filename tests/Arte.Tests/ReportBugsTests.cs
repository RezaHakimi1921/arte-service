using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class ReportBugsTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> DeliverAsync(HttpClient owner, Guid caseId)
    {
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "delivered")
        {
            var primary = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{primary}", new { }));
        }
        return detail;
    }

    [Fact]
    public async Task Summary_skips_samples_and_deleted_cases_and_counts_missing_purchase_price_as_profit()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "گزارش",
            newAsset = new { title = "پژو", kind = "car" },
        }));
        var id = created.GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "بدون خرید", unitPriceRials = 4_000_000,
        }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "با خرید", unitCostRials = 1_000_000, unitPriceRials = 3_000_000,
        }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 7_000_000, method = "cash" }));
        await DeliverAsync(owner, id);

        var dropped = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), request = "حذف",
        }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{dropped}/payments", new { amountRials = 9_000_000, method = "cash" }));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/cases/{dropped}")).StatusCode);

        var sample = await owner.PostAsync("/api/v1/onboarding/sample", null);
        Assert.Equal(HttpStatusCode.OK, sample.StatusCode);

        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).ToString("O"));
        var report = await Json(await owner.GetAsync($"/api/v1/reports/summary?from={from}&to={to}"));

        Assert.Equal(1, report.GetProperty("delivered").GetInt32());
        Assert.Equal(1, report.GetProperty("opened").GetInt32());
        Assert.Equal(7_000_000, report.GetProperty("salesRials").GetInt64());
        Assert.Equal(7_000_000, report.GetProperty("receivedRials").GetInt64());
        // 4,000,000 with no cost (full sale is profit) + 2,000,000 on the priced part.
        Assert.Equal(6_000_000, report.GetProperty("partsProfitRials").GetInt64());
        Assert.Equal(1, report.GetProperty("missingPurchasePriceCount").GetInt32());
        var missing = report.GetProperty("topItems").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "بدون خرید");
        Assert.Equal(4_000_000, missing.GetProperty("profitRials").GetInt64());
    }

    [Fact]
    public async Task Reopen_keeps_first_delivery_sales_and_late_parts_use_used_at()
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
        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var row = await db.Cases.SingleAsync(c => c.Id == id);
            row.FirstDeliveredAt = first;
            var lines = await db.CaseItems.Where(i => i.CaseId == id).ToListAsync();
            Assert.NotEmpty(lines);
            foreach (var line in lines) line.UsedAt = first;
            await db.SaveChangesAsync();
        }

        string Summary(DateTimeOffset from, DateTimeOffset to) =>
            $"/api/v1/reports/summary?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

        var oldReport = await Json(await owner.GetAsync(Summary(first.AddHours(-1), first.AddHours(1))));
        Assert.Equal(1, oldReport.GetProperty("delivered").GetInt32());
        Assert.Equal(5_000_000, oldReport.GetProperty("salesRials").GetInt64());

        var nowFrom = DateTimeOffset.UtcNow.AddDays(-1);
        var nowTo = DateTimeOffset.UtcNow.AddDays(1);
        var nowReport = await Json(await owner.GetAsync(Summary(nowFrom, nowTo)));
        Assert.Equal(0, nowReport.GetProperty("delivered").GetInt32());
        Assert.Equal(0, nowReport.GetProperty("salesRials").GetInt64());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "بعد از تحویل", unitCostRials = 500_000, unitPriceRials = 4_000_000,
        }));
        var withLate = await Json(await owner.GetAsync(Summary(nowFrom, nowTo)));
        Assert.Equal(0, withLate.GetProperty("delivered").GetInt32());
        Assert.Equal(4_000_000, withLate.GetProperty("salesRials").GetInt64());
        Assert.Equal(3_500_000, withLate.GetProperty("partsProfitRials").GetInt64());
        var stillOld = await Json(await owner.GetAsync(Summary(first.AddHours(-1), first.AddHours(1))));
        Assert.Equal(5_000_000, stillOld.GetProperty("salesRials").GetInt64());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 4_000_000, method = "cash" }));
        await DeliverAsync(owner, id);
        var afterSecond = await Json(await owner.GetAsync(Summary(nowFrom, nowTo)));
        Assert.Equal(0, afterSecond.GetProperty("delivered").GetInt32());
        Assert.Equal(4_000_000, afterSecond.GetProperty("salesRials").GetInt64());
        Assert.Equal(1, (await Json(await owner.GetAsync(Summary(first.AddHours(-1), first.AddHours(1))))).GetProperty("delivered").GetInt32());
    }
}
