namespace Arte.Core.Licensing;

/// <summary>One platform row (Id = 1). Off until an admin turns it on (doc 60).</summary>
public sealed class FestivalSettings
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; }
    /// <summary>How many in-stats founding branches may take the gift.</summary>
    public int Capacity { get; set; } = 100;
    public int FreeMonths { get; set; } = 6;
    public int DiscountPercent { get; set; } = 50;
    /// <summary>Calendar months of discount after the gift ends. Null means no end date.</summary>
    public int? DiscountMonths { get; set; } = 12;
    /// <summary>Product codes that do not receive the festival discount. Snapshotted onto each winner.</summary>
    public string[] ExcludedProductCodes { get; set; } = [];
    /// <summary>Optional card copy. Empty means the site builds the locked sentences from the numbers.</summary>
    public string? CardTitle { get; set; }
    public string? CardBody { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class FestivalNotes
{
    public const string Gift = "festival-100";
}

/// <summary>Pure discount rules. The tenant snapshot is the only input — later admin edits do not apply.</summary>
public static class FestivalDiscount
{
    public static bool WindowOpen(DateTimeOffset now, int? percent, DateTimeOffset? until, bool unlimited)
    {
        if (percent is null or < 1) return false;
        if (unlimited) return true;
        return until is { } end && now < end;
    }

    /// <summary>Rials taken off the customer-visible price (<c>FinalPriceRials</c>), rounded half away from zero.</summary>
    public static long CutRials(long customerPriceRials, int percent)
    {
        if (customerPriceRials <= 0 || percent <= 0) return 0;
        if (percent >= 100) return customerPriceRials;
        return (long)Math.Round(customerPriceRials * (decimal)percent / 100m, MidpointRounding.AwayFromZero);
    }

    public static bool ProductExcluded(IEnumerable<string>? orderCodes, IEnumerable<string>? excluded)
    {
        if (orderCodes is null || excluded is null) return false;
        var block = excluded as IReadOnlySet<string> ?? new HashSet<string>(excluded, StringComparer.Ordinal);
        foreach (var code in orderCodes)
            if (block.Contains(code)) return true;
        return false;
    }
}
