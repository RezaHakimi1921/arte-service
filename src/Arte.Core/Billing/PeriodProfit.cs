namespace Arte.Core.Billing;

/// <summary>
/// One profit definition for a date range, shared by the case money rules and the reports.
/// Sales follow first delivery. A line used after first delivery is counted in its UsedAt period,
/// so a later compensation part does not rewrite the month the case was first delivered.
/// Staff pay is income before deductions. A shop loss created from a compensation part is not subtracted
/// again: that part's purchase cost is already in parts cost and its sale is zero.
/// Fixed shop costs (rent, bills) are not recorded and are not subtracted.
/// </summary>
public static class PeriodProfit
{
    public const string FixedCostsNote = "اجاره، قبض و هزینه‌های دیگر مغازه ثبت نمی‌شوند و کم نشده‌اند.";

    public sealed record Result(
        long SalesRials,
        long LaborAndServicesRials,
        long PartsSalesRials,
        long PartsCostRials,
        long GrossProfitRials,
        long StaffPayRials,
        long ShopLossRials,
        long ApproximateProfitRials,
        int MissingPurchasePriceCount,
        long DiscountRials);

    /// <summary>
    /// Whether a line on a first-delivered case belongs to [from, to).
    /// Late use (UsedAt after first delivery) follows UsedAt; every other line follows first delivery.
    /// </summary>
    public static bool AttributesToPeriod(DateTimeOffset firstDeliveredAt, DateTimeOffset? usedAt, DateTimeOffset from, DateTimeOffset to)
    {
        var late = usedAt is { } u && u > firstDeliveredAt;
        if (late) return usedAt >= from && usedAt < to;
        return firstDeliveredAt >= from && firstDeliveredAt < to;
    }

    public static Result Compute(IEnumerable<CaseItem> lines, long staffPayBeforeDeductions, long shopLossRialsExcludingCompensation)
    {
        var billable = lines.Where(i => i.DeletedAt is null && i.Billable).ToList();
        var sales = billable.Sum(i => i.LineTotalRials);
        var labor = billable.Where(i => i.Kind is ItemKinds.Labor or ItemKinds.Service).Sum(i => i.LineTotalRials);
        var parts = billable.Where(i => i.Kind == ItemKinds.Part).Sum(i => i.LineTotalRials);
        var cost = billable.Where(i => i.Kind == ItemKinds.Part).Sum(i => i.LineCostRials);
        var discount = billable.Sum(i => i.AppliedDiscountRials);
        var missing = CaseMoney.MissingPurchasePriceCount(billable);
        var gross = sales - cost;
        var staff = staffPayBeforeDeductions;
        var loss = shopLossRialsExcludingCompensation;
        return new Result(sales, labor, parts, cost, gross, staff, loss, gross - staff - loss, missing, discount);
    }

    /// <summary>Sale, purchase cost and profit of one case's lines inside the period.</summary>
    public static (long SalesRials, long CostRials, long ProfitRials) ForCase(IEnumerable<CaseItem> lines)
    {
        var row = Compute(lines, 0, 0);
        return (row.SalesRials, row.PartsCostRials, row.GrossProfitRials);
    }
}
