using Arte.Core.Identity;

namespace Arte.Core.Billing;

public static class CommissionTypes
{
    public const string None = "none";
    /// <summary>A percentage of the commission base.</summary>
    public const string Percent = "percent";
    /// <summary>A fixed amount for every delivered case.</summary>
    public const string FixedPerCase = "fixed_per_case";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { None, Percent, FixedPerCase };
}

public static class CommissionBases
{
    /// <summary>Everything billed on the case (parts + labor + services). The default.</summary>
    public const string CaseTotal = "case_total";
    /// <summary>Only the work: labor and service lines.</summary>
    public const string Labor = "labor";
    /// <summary>Work plus the profit on parts (sale − purchase; parts without a purchase price count as zero profit).</summary>
    public const string LaborPlusPartsProfit = "labor_plus_parts_profit";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { CaseTotal, Labor, LaborPlusPartsProfit };
}

/// <summary>
/// What a staff member earns from one delivered case they were responsible for.
/// Only billable lines count (shop-supplied and fitted), exactly like the customer's bill.
/// Example (spec 08): parts sold 3,000,000 (bought 2,500,000) + labor 1,000,000, 20%:
/// case total → 800,000 · labor → 200,000 · labor + parts profit → 300,000.
/// </summary>
public static class Commission
{
    public sealed record Result(long BaseRials, long CommissionRials);

    /// <summary>Approved formula inputs (no new types). Used for membership default and per-work-type overrides.</summary>
    public readonly record struct Terms(string Type, decimal? Percent, long? FixedRials, string Base);

    public static Terms FromMembership(Membership m) =>
        new(m.CommissionType, m.CommissionPercent, m.CommissionFixedRials, m.CommissionBase);

    public static long Base(IEnumerable<CaseItem> items, string commissionBase)
    {
        var lines = items.Where(i => i.DeletedAt == null && i.Billable).ToList();
        var work = lines.Where(i => i.Kind is ItemKinds.Labor or ItemKinds.Service).Sum(i => i.LineTotalRials);
        return commissionBase switch
        {
            CommissionBases.Labor => work,
            CommissionBases.LaborPlusPartsProfit => work + lines
                .Where(i => i.Kind == ItemKinds.Part && i.UnitCostRials != null)
                .Sum(i => Math.Max(0, i.LineTotalRials - i.LineCostRials)),
            _ => lines.Sum(i => i.LineTotalRials),
        };
    }

    public static Result For(IEnumerable<CaseItem> items, Membership m)
    {
        var terms = FromMembership(m);
        var baseRials = Base(items, terms.Base);
        return new Result(baseRials, Apply(baseRials, terms.Type, terms.Percent, terms.FixedRials));
    }

    /// <summary>
    /// One performer's expected wage on ONE service (ARTE-21). The base is the service's own lines (items linked by
    /// <see cref="CaseItem.CaseServiceId"/>) when there are any; otherwise the service's agreed customer price.
    /// Same percent / fixed rules as <see cref="For"/>; no new formula types.
    /// </summary>
    public static Result ForService(IEnumerable<CaseItem> serviceItems, long? agreedPriceRials, Terms terms)
    {
        var linked = serviceItems.Where(i => i.DeletedAt == null).ToList();
        var baseRials = linked.Count > 0 ? Base(linked, terms.Base) : Math.Max(0, agreedPriceRials ?? 0);
        return new Result(baseRials, Apply(baseRials, terms.Type, terms.Percent, terms.FixedRials));
    }

    public static Result ForService(IEnumerable<CaseItem> serviceItems, long? agreedPriceRials, Membership m) =>
        ForService(serviceItems, agreedPriceRials, FromMembership(m));

    public static long Apply(long baseRials, string commissionType, decimal? percent, long? fixedRials) => commissionType switch
    {
        CommissionTypes.Percent when percent is { } p => (long)Math.Round(baseRials * p / 100m, MidpointRounding.AwayFromZero),
        CommissionTypes.FixedPerCase => fixedRials ?? 0,
        _ => 0,
    };
}
