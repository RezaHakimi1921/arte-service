namespace Arte.Core.Licensing;

/// <summary>Feature codes fixed in code; the admin assigns products that use these, never invents new codes.</summary>
public static class LicenseFeatureCodes
{
    public const string Core = "core";
    public const string MediaSurvey = "media_survey";
    // Later paid modules (booking, customer_club) are added here only. Gates check the code, never a package name.
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Core, MediaSurvey };
}

/// <summary>A sellable product (base or add-on). Platform-level; never hard-deleted.</summary>
public sealed class LicenseProduct
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Stable code from <see cref="LicenseFeatureCodes"/>.</summary>
    public required string Code { get; set; }
    public required string NameFa { get; set; }
    public long MonthlyPriceRials { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A purchasable bundle: one or more products for a fixed duration.
/// List price = sum(product monthly) × months; <see cref="FinalPriceRials"/> is what the customer pays.
/// </summary>
public sealed class LicensePackage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public int Months { get; set; }
    /// <summary>Sum of product monthly prices × months (rials), stored at save time.</summary>
    public long ListPriceRials { get; set; }
    public long FinalPriceRials { get; set; }
    public bool ShowOnSite { get; set; }
    public bool IsActiveForPurchase { get; set; } = true;
    public int SortOrder { get; set; }
    /// <summary>Sorted product codes joined with '+', e.g. "core" or "core+media_survey". Unique among active-for-purchase.</summary>
    public required string ProductKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<LicensePackageProduct> Products { get; set; } = [];
}

public sealed class LicensePackageProduct
{
    public Guid PackageId { get; set; }
    public LicensePackage? Package { get; set; }
    public Guid ProductId { get; set; }
    public LicenseProduct? Product { get; set; }
}

public static class LicensePricing
{
    public static readonly int[] AllowedMonths = [1, 3, 6, 9, 12];

    public static string ProductKeyOf(IEnumerable<string> codes) =>
        string.Join('+', codes.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal));

    public static long ListPriceRials(IEnumerable<long> monthlyPrices, int months) =>
        monthlyPrices.Sum() * months;

    /// <summary>Discount percent from list vs final, rounded to nearest integer (0–100).</summary>
    public static int DiscountPercent(long listRials, long finalRials)
    {
        if (listRials <= 0 || finalRials >= listRials) return 0;
        return (int)Math.Round(100.0 * (listRials - finalRials) / listRials, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// «معادل X ماه رایگان» from list vs final, floored to half-months (doc 49 §7).
    /// Null when under half a month of savings.
    /// </summary>
    public static decimal? FreeMonthsEquivalent(long listRials, long finalRials, int months)
    {
        if (months <= 0 || listRials <= 0 || finalRials >= listRials) return null;
        var monthlyList = listRials / (decimal)months;
        if (monthlyList <= 0) return null;
        var free = (listRials - finalRials) / monthlyList;
        var halved = Math.Floor(free * 2m) / 2m;
        return halved >= 0.5m ? halved : null;
    }

    public const string CoreProductKey = "core";
    public const string FullProductKey = "core+media_survey";
}

/// <summary>Display-only comparison row for the public pricing table (doc 49 §7). Never drives access.</summary>
public sealed class LicenseComparisonRow
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Title { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>✓ / ✗ / short Persian text for the free column.</summary>
    public required string FreeValue { get; set; }
    public required string CoreValue { get; set; }
    public required string FullValue { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
