using Arte.Api.Billing;
using Arte.Core.Billing;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Reports;

/// <summary>Shared period bounds and the first-delivery sales query used by the old summary and the report hub.</summary>
internal static class ReportPeriod
{
    public const int MaxDays = 400;

    public static bool TryNormalize(DateTimeOffset from, DateTimeOffset to, out DateTimeOffset start, out DateTimeOffset end, out IResult? error)
    {
        start = from.ToUniversalTime();
        end = to.ToUniversalTime();
        if (end <= start || end - start > TimeSpan.FromDays(MaxDays))
        {
            error = Results.ValidationProblem(new Dictionary<string, string[]> { ["to"] = ["بازه نامعتبر است."] });
            return false;
        }
        error = null;
        return true;
    }

    public static (int Page, int PageSize) Page(int? page, int? pageSize)
    {
        var p = page is null or < 1 ? 1 : page.Value;
        var s = pageSize is null or < 1 ? 30 : Math.Min(pageSize.Value, 100);
        return (p, s);
    }

    /// <summary>
    /// Cases first-delivered in the range, and the lines attributed to it
    /// (same rules as <see cref="PeriodProfit.AttributesToPeriod"/>).
    /// </summary>
    public static async Task<PeriodSales> SalesAsync(ArteDbContext db, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var delivered = await db.Cases.AsNoTracking()
            .Where(c => !c.IsSample && c.FirstDeliveredAt >= from && c.FirstDeliveredAt < to)
            .Select(c => new { c.Id, First = c.FirstDeliveredAt!.Value })
            .ToListAsync(ct);
        var ids = delivered.Select(d => d.Id).ToList();
        var firstByCase = delivered.ToDictionary(d => d.Id, d => d.First);
        var caseItems = ids.Count == 0
            ? []
            : await db.CaseItems.AsNoTracking().Where(i => ids.Contains(i.CaseId)).ToListAsync(ct);
        var withDelivery = caseItems.Where(i =>
        {
            var first = firstByCase[i.CaseId];
            return i.UsedAt is null || i.UsedAt <= first;
        });
        var late = await db.CaseItems.AsNoTracking()
            .Where(i => i.UsedAt >= from && i.UsedAt < to)
            .Join(
                db.Cases.AsNoTracking().Where(c => !c.IsSample && c.FirstDeliveredAt != null),
                i => i.CaseId,
                c => c.Id,
                (i, c) => new { Item = i, First = c.FirstDeliveredAt })
            .Where(x => x.Item.UsedAt > x.First)
            .Select(x => x.Item)
            .ToListAsync(ct);
        var seen = new HashSet<Guid>();
        var items = new List<CaseItem>();
        foreach (var item in withDelivery.Concat(late))
            if (seen.Add(item.Id)) items.Add(item);
        return new PeriodSales(ids, items);
    }

    public static async Task<long> ReceivedAsync(ArteDbContext db, DateTimeOffset start, DateTimeOffset end, CancellationToken ct) =>
        await (
            from p in db.Payments
            join c in db.Cases on p.CaseId equals c.Id
            where p.PaidAt >= start && p.PaidAt < end && c.DeletedAt == null && !c.IsSample
            select (long?)p.AmountRials).SumAsync(ct) ?? 0;

    public static async Task<long> ReceivablesAsync(ArteDbContext db, CancellationToken ct)
    {
        var allDelivered = await (from c in db.Cases join s in db.Stages on c.StageId equals s.Id
                                  where s.Key == "delivered" && !c.IsSample select c.Id).ToListAsync(ct);
        return (await BillingEndpoints.Balances(db, allDelivered, ct)).Values.Where(v => v > 0).Sum();
    }

    /// <summary>Shop-loss ids that already reduced profit through the compensation part's purchase cost.</summary>
    public static async Task<HashSet<Guid>> CompensationLossIdsAsync(ArteDbContext db, CancellationToken ct)
    {
        var ids = await db.CaseItems.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(i => i.CompensationShopLossId != null)
            .Select(i => i.CompensationShopLossId!.Value)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }
}

internal sealed record PeriodSales(IReadOnlyList<Guid> DeliveredCaseIds, IReadOnlyList<CaseItem> Lines);
