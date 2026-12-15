using Arte.Core.Tenancy;

namespace Arte.Core.Licensing;

public static class LicenseOrderKinds
{
    public const string Purchase = "purchase";
    public const string AddonUpgrade = "addon_upgrade";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Purchase, AddonUpgrade };
}

public static class LicenseOrderStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
        { Pending, Approved, Rejected, Cancelled };
}

/// <summary>
/// A branch's request to buy a package or add a feature mid-period, paid by receipt.
/// One pending order per branch. Amounts are rials, snapshotted at submit time. Never hard-deleted.
/// </summary>
public sealed class LicenseOrder : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public required string Kind { get; set; }
    public Guid? PackageId { get; set; }
    public required string PackageName { get; set; }
    public string[] Features { get; set; } = [];
    public int Months { get; set; }
    public long ListPriceRials { get; set; }
    public long DiscountRials { get; set; }
    public long FinalPriceRials { get; set; }
    /// <summary>Customer-visible price before the festival cut. Null when the festival discount did not apply.</summary>
    public long? PreFestivalPriceRials { get; set; }
    public int? FestivalDiscountPercent { get; set; }
    public long FestivalDiscountRials { get; set; }
    public required string Status { get; set; }
    public string? ReceiptPath { get; set; }
    public string? ContentType { get; set; }
    public long? SizeBytes { get; set; }
    /// <summary>Lowercase hex SHA-256 of the receipt bytes.</summary>
    public string? ReceiptSha256 { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? RejectReason { get; set; }
    /// <summary>The licence created (purchase) or the first licence the add-on was applied to.</summary>
    public Guid? LicenseId { get; set; }
    /// <summary>Comma-separated licence ids touched by an add-on approval, so a later cancel can take the feature back.</summary>
    public string? AffectedLicenseIds { get; set; }
}

/// <summary>Prorated add-on price for the days left on current and future paid/gift periods (doc 54 §5).</summary>
public static class LicenseAddonPricing
{
    public sealed record Slice(Guid LicenseId, int Months, double TotalDays, double RemainingDays, long ListRials, long FinalRials);

    public sealed record Quote(long ListPriceRials, long FinalPriceRials, long DiscountRials, IReadOnlyList<Slice> Slices);

    public static Quote? ForPeriods(
        IReadOnlyList<(License License, int Months)> periods,
        DateTimeOffset now,
        IReadOnlyDictionary<(int Months, string ProductKey), long> finalPriceByMonthsAndKey,
        long addonMonthlyRials)
    {
        if (periods.Count == 0) return null;
        var slices = new List<Slice>();
        foreach (var (lic, months) in periods)
        {
            var totalDays = Math.Max(1d, (lic.EndsAt - lic.StartsAt).TotalDays);
            var remaining = lic.StartsAt > now ? totalDays : Math.Max(0d, (lic.EndsAt - now).TotalDays);
            if (remaining <= 0) continue;
            long list;
            long final;
            if (finalPriceByMonthsAndKey.TryGetValue((months, LicensePricing.FullProductKey), out var full)
                && finalPriceByMonthsAndKey.TryGetValue((months, LicensePricing.CoreProductKey), out var core)
                && full >= core)
            {
                var delta = full - core;
                list = delta;
                final = (long)Math.Round(delta * (decimal)remaining / (decimal)totalDays, MidpointRounding.AwayFromZero);
            }
            else
            {
                list = addonMonthlyRials * Math.Max(months, 1);
                final = (long)Math.Round(addonMonthlyRials * (decimal)remaining / 30m, MidpointRounding.AwayFromZero);
            }
            if (final < 0) final = 0;
            slices.Add(new Slice(lic.Id, months, totalDays, remaining, list, final));
        }
        if (slices.Count == 0) return null;
        var listSum = slices.Sum(s => s.ListRials);
        var finalSum = slices.Sum(s => s.FinalRials);
        return new Quote(listSum, finalSum, Math.Max(0, listSum - finalSum), slices);
    }
}
