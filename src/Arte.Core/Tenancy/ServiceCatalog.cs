using Arte.Core.Customers;

namespace Arte.Core.Tenancy;

/// <summary>
/// Platform catalog of business domains and offered services (doc 39 / 40).
/// Keys are stable; Persian titles are display-only. Experimental domains are for profile/catalog only —
/// they never feed intake ServicePicker or create new asset/workflow types in this slice.
/// </summary>
public static class ServiceCatalog
{
    public const int MaxOfferedServices = 80;
    /// <summary>Cap for intro-sample RequestedServices labels drawn from offered catalog titles.</summary>
    public const int MaxSampleRequestedServices = 3;

    public sealed record Domain(string Key, string TitleFa, bool Experimental);
    public sealed record Service(
        string Key,
        string DomainKey,
        string TitleFa,
        /// <summary>Asset kinds this service can appear for at intake; empty = profile-only (experimental non-vehicle).</summary>
        string[] VehicleKinds,
        /// <summary>Category names in vehicles.ts / intake lists this service unlocks; empty = not shown at intake.</summary>
        string[] IntakeCategories);

    public static readonly IReadOnlyList<Domain> Domains =
    [
        new("car_repair", "تعمیر و سرویس خودرو", false),
        new("car_body", "بدنه، صافکاری و رنگ خودرو", false),
        new("oil_service", "تعویض روغن و سرویس دوره‌ای", false),
        new("car_electrical", "برق و باتری خودرو", false),
        new("diagnostics", "دیاگ و عیب‌یابی", false),
        new("tires", "تایر، چرخ و جلوبندی", false),
        new("ac", "کولر و تهویهٔ خودرو", false),
        new("motorcycle", "تعمیر و سرویس موتورسیکلت", false),
        new("glass_accessories", "شیشه و تجهیزات خودرو", true),
        new("detailing", "دیتیلینگ و شست‌وشو", true),
        new("roadside", "امدادی/سیار و حمل وسیله", true),
        new("appliance_building", "تعمیر لوازم خانگی و خدمات ساختمانی", true),
    ];

    private static readonly string[] CarKinds = [AssetKinds.Car, AssetKinds.Suv, AssetKinds.Van, AssetKinds.Pickup];
    private static readonly string[] MotoKinds = [AssetKinds.Motorcycle];
    private static readonly string[] CarAndMoto = [.. CarKinds, .. MotoKinds];

    public static readonly IReadOnlyList<Service> Services =
    [
        // car_repair
        new("car.engine", "car_repair", "موتور", CarKinds, ["فنی و مکانیکی"]),
        new("car.gearbox", "car_repair", "گیربکس و کلاچ", CarKinds, ["گیربکس و کلاچ"]),
        new("car.brakes", "car_repair", "ترمز", CarKinds, ["ترمز"]),
        new("car.suspension", "car_repair", "جلوبندی و تعلیق", CarKinds, ["جلوبندی و تعلیق"]),
        new("car.technical_service", "car_repair", "سرویس فنی", CarKinds, ["فنی و مکانیکی"]),
        new("car.parts_replace", "car_repair", "تعویض قطعه", CarKinds, ["فنی و مکانیکی"]),

        // car_body
        new("car.body_work", "car_body", "صافکاری", CarKinds, ["بدنه"]),
        new("car.body_panel", "car_body", "تعویض قطعهٔ بدنه", CarKinds, ["بدنه"]),
        new("car.body_prep", "car_body", "آماده‌سازی", CarKinds, ["بدنه"]),
        new("car.paint", "car_body", "نقاشی/رنگ", CarKinds, ["بدنه"]),
        new("car.polish", "car_body", "پولیش و پرداخت", CarKinds, ["بدنه"]),

        // oil_service
        new("oil.engine", "oil_service", "روغن موتور", CarAndMoto, ["سرویس دوره‌ای"]),
        new("oil.gearbox", "oil_service", "روغن گیربکس", CarKinds, ["گیربکس و کلاچ", "سرویس دوره‌ای"]),
        new("oil.filters", "oil_service", "فیلترها", CarAndMoto, ["سرویس دوره‌ای"]),
        new("oil.periodic", "oil_service", "بازدید و سرویس دوره‌ای", CarAndMoto, ["سرویس دوره‌ای"]),

        // car_electrical
        new("elec.battery", "car_electrical", "تست/تعویض باتری", CarKinds, ["برق و الکترونیک"]),
        new("elec.alternator", "car_electrical", "دینام", CarKinds, ["برق و الکترونیک"]),
        new("elec.starter", "car_electrical", "استارت", CarKinds, ["برق و الکترونیک"]),
        new("elec.wiring", "car_electrical", "سیم‌کشی و روشنایی", CarKinds, ["برق و الکترونیک"]),

        // diagnostics
        new("diag.scan", "diagnostics", "تست تشخیصی و دیاگ", CarAndMoto, ["برق و الکترونیک", "فنی و مکانیکی", "برق"]),

        // tires
        new("tire.replace", "tires", "تعویض لاستیک", CarAndMoto, ["لاستیک و رینگ"]),
        new("tire.puncture", "tires", "پنچرگیری", CarAndMoto, ["لاستیک و رینگ"]),
        new("tire.balance", "tires", "بالانس", CarKinds, ["جلوبندی و تعلیق", "لاستیک و رینگ"]),
        new("tire.alignment", "tires", "میزان فرمان", CarKinds, ["جلوبندی و تعلیق"]),
        new("tire.rim", "tires", "رینگ", CarAndMoto, ["لاستیک و رینگ"]),

        // ac
        new("ac.diagnose", "ac", "عیب‌یابی کولر/بخاری", CarKinds, ["کولر و بخاری"]),
        new("ac.service", "ac", "سرویس کولر/بخاری", CarKinds, ["کولر و بخاری"]),
        new("ac.charge", "ac", "شارژ و تعمیر کولر", CarKinds, ["کولر و بخاری"]),

        // motorcycle
        new("moto.periodic", "motorcycle", "سرویس دوره‌ای موتور", MotoKinds, ["سرویس دوره‌ای"]),
        new("moto.engine", "motorcycle", "موتور موتورسیکلت", MotoKinds, ["فنی و مکانیکی"]),
        new("moto.drivetrain", "motorcycle", "زنجیر/CVT/انتقال قدرت", MotoKinds, ["انتقال قدرت"]),
        new("moto.brakes", "motorcycle", "ترمز موتور", MotoKinds, ["ترمز"]),
        new("moto.electrical", "motorcycle", "برق موتور", MotoKinds, ["برق"]),
        new("moto.tires", "motorcycle", "لاستیک موتور", MotoKinds, ["لاستیک و رینگ"]),
        new("moto.body", "motorcycle", "بدنه و قاب", MotoKinds, ["بدنه و قاب"]),

        // experimental — profile only
        new("glass.replace", "glass_accessories", "تعویض شیشه", CarKinds, []),
        new("glass.tint", "glass_accessories", "دودی", CarKinds, []),
        new("glass.audio", "glass_accessories", "صوتی و نصب تجهیزات", CarKinds, []),
        new("detail.wash", "detailing", "دیتیلینگ و شست‌وشو", CarAndMoto, []),
        new("detail.polish", "detailing", "پولیش تخصصی", CarAndMoto, []),
        new("road.assist", "roadside", "امداد و خدمات سیار", [], []),
        new("road.tow", "roadside", "حمل وسیله", [], []),
        new("appl.repair", "appliance_building", "تعمیر لوازم خانگی", [], []),
        new("build.visit", "appliance_building", "بازدید میدانی ساختمانی", [], []),
    ];

    public static readonly IReadOnlyDictionary<string, Service> ByKey =
        Services.ToDictionary(s => s.Key, StringComparer.Ordinal);

    public static readonly IReadOnlyDictionary<string, Domain> DomainByKey =
        Domains.ToDictionary(d => d.Key, StringComparer.Ordinal);

    /// <summary>
    /// Quick intake (doc 59): every <c>oil_service</c> and <c>tires</c> key, plus only <c>elec.battery</c> from electrical.
    /// </summary>
    public static bool IsQuickServiceKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || !ByKey.TryGetValue(key.Trim(), out var service)) return false;
        return service.DomainKey is "oil_service" or "tires" || service.Key == "elec.battery";
    }

    public static IReadOnlyList<string>? NormalizeKeys(IEnumerable<string>? keys, out string? error)
    {
        error = null;
        if (keys is null) return null;
        var list = keys.Select(k => k?.Trim() ?? "").Where(k => k.Length > 0).ToList();
        if (list.Count == 0) { error = "دست‌کم یک خدمت را انتخاب کنید."; return null; }
        if (list.Count != list.Distinct(StringComparer.Ordinal).Count())
        {
            error = "خدمت تکراری مجاز نیست.";
            return null;
        }
        if (list.Count > MaxOfferedServices) { error = $"حداکثر {MaxOfferedServices} خدمت می‌توانید انتخاب کنید."; return null; }
        var unknown = list.Where(k => !ByKey.ContainsKey(k)).ToList();
        if (unknown.Count > 0) { error = "یکی از خدمات انتخاب‌شده معتبر نیست."; return null; }
        return list;
    }

    /// <summary>
    /// Validates offered keys for a chosen business type (doc 62 §4.5): no experimental domains,
    /// every key's domain must be allowed for the type.
    /// </summary>
    public static string? ValidateKeysForBusinessType(string businessType, IReadOnlyList<string> keys)
    {
        if (!BusinessTypes.IsValid(businessType)) return "نوع کسب‌وکار نامعتبر است.";
        var allowed = BusinessTypes.DomainKeysFor(businessType).ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!ByKey.TryGetValue(key, out var s)) return "یکی از خدمات انتخاب‌شده معتبر نیست.";
            var domain = DomainByKey[s.DomainKey];
            if (domain.Experimental) return "حوزه‌های آزمایشی فعلاً قابل انتخاب نیستند.";
            if (!allowed.Contains(s.DomainKey)) return "این خدمت با نوع کسب‌وکار انتخاب‌شده سازگار نیست.";
        }
        return null;
    }

    /// <summary>Drops experimental keys; keeps order of the rest. Returns whether anything was removed.</summary>
    public static List<string> StripExperimental(IEnumerable<string> keys, out bool removed)
    {
        var list = new List<string>();
        removed = false;
        foreach (var key in keys)
        {
            if (!ByKey.TryGetValue(key, out var s)) continue;
            if (DomainByKey[s.DomainKey].Experimental) { removed = true; continue; }
            list.Add(key);
        }
        return list;
    }

    /// <summary>Keeps only keys whose domain is allowed for <paramref name="businessType"/>.</summary>
    public static List<string> FilterKeysForBusinessType(string businessType, IEnumerable<string> keys)
    {
        var allowed = BusinessTypes.DomainKeysFor(businessType).ToHashSet(StringComparer.Ordinal);
        return keys.Where(k => ByKey.TryGetValue(k, out var s) && allowed.Contains(s.DomainKey)).ToList();
    }

    /// <summary>True when any non-experimental offered domain is outside the type's allowed set.</summary>
    public static bool OfferedOutsideBusinessType(string businessType, IEnumerable<string>? offeredKeys)
    {
        if (offeredKeys is null) return false;
        var allowed = BusinessTypes.DomainKeysFor(businessType).ToHashSet(StringComparer.Ordinal);
        foreach (var key in offeredKeys)
        {
            if (!ByKey.TryGetValue(key, out var s)) continue;
            if (DomainByKey[s.DomainKey].Experimental) continue;
            if (!allowed.Contains(s.DomainKey)) return true;
        }
        return false;
    }

    /// <summary>
    /// Offered, non-experimental catalog services compatible with <paramref name="assetKind"/> for the
    /// intro sample. Catalog order; capped at <see cref="MaxSampleRequestedServices"/>.
    /// Fewer than two is fine — never invent unselected or incompatible services (ARTE-19 / doc 40).
    /// Use <see cref="Service.TitleFa"/> on Case.RequestedServices (labels), not catalog keys.
    /// </summary>
    public static IReadOnlyList<Service> CompatibleOfferedForAsset(
        IEnumerable<string>? offeredKeys, string assetKind, int max = MaxSampleRequestedServices)
    {
        if (offeredKeys is null || max <= 0) return [];
        var selected = offeredKeys.Where(ByKey.ContainsKey).ToHashSet(StringComparer.Ordinal);
        if (selected.Count == 0) return [];
        var list = new List<Service>(Math.Min(max, selected.Count));
        foreach (var s in Services)
        {
            if (!selected.Contains(s.Key)) continue;
            if (DomainByKey[s.DomainKey].Experimental) continue;
            if (s.VehicleKinds.Length == 0 || !s.VehicleKinds.Contains(assetKind, StringComparer.Ordinal)) continue;
            list.Add(s);
            if (list.Count >= max) break;
        }
        return list;
    }

    /// <summary>
    /// Vehicle kinds unlocked by non-experimental offered services that declare intake vehicle kinds.
    /// Experimental / profile-only keys never contribute. Empty means no operational vehicle kinds were
    /// derived — callers must not invent a default (doc 40: experimental domains do not create vehicle intake).
    /// </summary>
    public static string[] VehicleKindsFor(IEnumerable<string> serviceKeys)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in serviceKeys)
        {
            if (!ByKey.TryGetValue(key, out var s) || DomainByKey[s.DomainKey].Experimental) continue;
            foreach (var k in s.VehicleKinds) kinds.Add(k);
        }
        return kinds.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Legacy operational BusinessType when at least one non-experimental domain is present.
    /// Null when the selection is only experimental/profile-only — doc 40 does not define a fallback; do not invent one.
    /// </summary>
    public static string? TryBusinessTypeFor(IEnumerable<string> serviceKeys)
    {
        var keys = serviceKeys.Where(ByKey.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var domains = keys.Select(k => ByKey[k].DomainKey)
            .Where(d => !DomainByKey[d].Experimental)
            .ToHashSet(StringComparer.Ordinal);
        if (domains.Count == 0) return null;
        var hasMoto = domains.Contains("motorcycle");
        var hasCarish = domains.Overlaps(["car_repair", "car_body", "car_electrical", "diagnostics", "ac", "tires"]);
        var hasOil = domains.Contains("oil_service");
        if (hasMoto && !hasCarish && !hasOil) return BusinessTypes.MotorcycleRepair;
        if (hasOil && !hasCarish) return BusinessTypes.QuickService;
        if (hasCarish || hasOil) return BusinessTypes.CarRepair;
        if (hasMoto) return BusinessTypes.MotorcycleRepair;
        return null;
    }

    public static string ProfileSummary(IEnumerable<string> serviceKeys)
    {
        var keys = serviceKeys.Where(ByKey.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return "هنوز خدماتی برای این مجموعه مشخص نشده است.";
        var domainTitles = keys.Select(k => ByKey[k].DomainKey).Distinct(StringComparer.Ordinal)
            .Select(d => DomainByKey[d].TitleFa).ToList();
        var serviceTitles = keys.Select(k => ByKey[k].TitleFa).ToList();
        var shown = serviceTitles.Count <= 4 ? serviceTitles : [.. serviceTitles.Take(3), $"و {serviceTitles.Count - 3} مورد دیگر"];
        var domainPart = domainTitles.Count <= 3
            ? string.Join("، ", domainTitles)
            : string.Join("، ", domainTitles.Take(2)) + $" و {domainTitles.Count - 2} حوزهٔ دیگر";
        return $"مجموعهٔ شما در حوزهٔ {domainPart} خدمات {string.Join("، ", shown)} را ارائه می‌دهد.";
    }

    public static string DefaultShopPrefix(IEnumerable<string> serviceKeys)
    {
        var domains = serviceKeys.Where(ByKey.ContainsKey).Select(k => ByKey[k].DomainKey).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (domains.Count == 1 && domains.Contains("motorcycle")) return "موتورسازی";
        if (domains.Count == 1 && domains.Contains("oil_service")) return "آپاراتی";
        if (domains.Overlaps(["car_body"]) && !domains.Overlaps(["car_repair", "motorcycle"])) return "صافکاری";
        return "تعمیرگاه";
    }

    /// <summary>
    /// Intake category names unlocked for a vehicle kind by the tenant's offered keys.
    /// Experimental / empty-intake services never contribute. Null offeredKeys = legacy (caller uses full built-in).
    /// </summary>
    public static HashSet<string>? IntakeCategoriesFor(IEnumerable<string>? offeredKeys, string? vehicleKind)
    {
        if (offeredKeys is null) return null;
        var cats = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in offeredKeys)
        {
            if (!ByKey.TryGetValue(key, out var s)) continue;
            if (DomainByKey[s.DomainKey].Experimental) continue;
            if (s.IntakeCategories.Length == 0) continue;
            if (!string.IsNullOrEmpty(vehicleKind) && s.VehicleKinds.Length > 0 && !s.VehicleKinds.Contains(vehicleKind)) continue;
            foreach (var c in s.IntakeCategories) cats.Add(c);
        }
        return cats;
    }

    public static object CatalogDto() => new
    {
        Domains = Domains.Select(d => new { d.Key, d.TitleFa, d.Experimental }),
        Services = Services.Select(s => new
        {
            s.Key,
            s.DomainKey,
            s.TitleFa,
            s.VehicleKinds,
            Experimental = DomainByKey[s.DomainKey].Experimental,
            IntakeEligible = !DomainByKey[s.DomainKey].Experimental && s.IntakeCategories.Length > 0,
        }),
    };

    public static object ProfileDto(IEnumerable<string>? offeredKeys)
    {
        if (offeredKeys is null)
            return new { Configured = false, ServiceKeys = Array.Empty<string>(), Domains = Array.Empty<object>(), Services = Array.Empty<object>(), Summary = (string?)null };
        var keys = offeredKeys.Where(ByKey.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        var services = keys.Select(k =>
        {
            var s = ByKey[k];
            var d = DomainByKey[s.DomainKey];
            return new { s.Key, s.DomainKey, s.TitleFa, DomainTitleFa = d.TitleFa, d.Experimental };
        }).ToList();
        var domains = services.Select(s => s.DomainKey).Distinct(StringComparer.Ordinal)
            .Select(dk => { var d = DomainByKey[dk]; return new { d.Key, d.TitleFa, d.Experimental }; }).ToList();
        return new
        {
            Configured = true,
            ServiceKeys = keys,
            Domains = domains,
            Services = services,
            Summary = ProfileSummary(keys),
        };
    }
}
