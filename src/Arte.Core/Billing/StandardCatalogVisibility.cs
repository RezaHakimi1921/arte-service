using Arte.Core.Tenancy;

namespace Arte.Core.Billing;

/// <summary>
/// Which starter-catalog categories a shop should see, from its offered service keys (doc 64 §3.2).
/// Labor category is always included when filtering. Null offered keys = legacy, no category filter.
/// </summary>
public static class StandardCatalogVisibility
{
    public const int BrandMax = 40;
    public const string LaborCategory = "اجرت و خدمات";

    /// <summary>Service-catalog domain → starter StandardItem.Category values in the seed.</summary>
    private static readonly Dictionary<string, string[]> CategoriesByDomain = new(StringComparer.Ordinal)
    {
        ["motorcycle"] = ["روغن و فیلتر", "موتور", "ترمز", "انتقال قدرت", "برق", "چرخ"],
        ["oil_service"] = ["روغن و فیلتر"],
        ["tires"] = ["چرخ"],
        ["car_repair"] = ["روغن و فیلتر", "موتور", "ترمز", "جلوبندی و تعلیق", "کلاچ"],
        ["car_body"] = ["موتور"], // body work uses labor/general; keep minimal parts surface
        ["car_electrical"] = ["برق و کولر"],
        ["diagnostics"] = ["موتور", "برق و کولر"],
        ["ac"] = ["برق و کولر"],
    };

    /// <summary>
    /// Allowed StandardItem.Category values for the shop, or null when every active category for the vehicle kinds may show.
    /// </summary>
    public static HashSet<string>? AllowedCategories(IEnumerable<string>? offeredServiceKeys)
    {
        if (offeredServiceKeys is null) return null;
        var keys = offeredServiceKeys.Where(k => !string.IsNullOrWhiteSpace(k)).ToArray();
        if (keys.Length == 0) return null;

        var cats = new HashSet<string>(StringComparer.Ordinal) { LaborCategory };
        foreach (var key in keys)
        {
            if (!ServiceCatalog.ByKey.TryGetValue(key, out var svc)) continue;
            if (ServiceCatalog.DomainByKey[svc.DomainKey].Experimental) continue;
            if (CategoriesByDomain.TryGetValue(svc.DomainKey, out var list))
                foreach (var c in list) cats.Add(c);
        }
        return cats;
    }

    public static bool IsVisible(StandardItem item, IReadOnlyList<string> vehicleKinds, HashSet<string>? allowedCategories, HashSet<Guid> disabledStandardIds)
    {
        if (!item.IsActive) return false;
        if (!item.VehicleKinds.Intersect(vehicleKinds).Any()) return false;
        if (disabledStandardIds.Contains(item.Id)) return false;
        if (allowedCategories is not null && !allowedCategories.Contains(item.Category)) return false;
        return true;
    }

    public static string? NormalizeBrand(string? brand, out string? error)
    {
        error = null;
        if (brand is null) return null;
        var t = brand.Trim();
        if (t.Length == 0) return null;
        if (t.Length > BrandMax)
        {
            error = $"برند حداکثر {BrandMax} حرف.";
            return null;
        }
        return t;
    }
}
