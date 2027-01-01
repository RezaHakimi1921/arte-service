namespace Arte.Core.Tenancy;

/// <summary>What kind of shop this is (doc 62 §4). Owner picks it; domains/services follow.</summary>
public static class BusinessTypes
{
    public const string MotorcycleRepair = "motorcycle_repair";   // موتورسازی
    public const string CarRepair = "car_repair";                 // تعمیرگاه خودرو
    public const string QuickService = "quick_service";           // تعویض روغن و آپاراتی
    public const string Multi = "multi";                           // چندکاره
    public const string Other = "other";                           // سایر

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        MotorcycleRepair, CarRepair, QuickService, Multi, Other,
    };

    public static readonly IReadOnlyDictionary<string, string> TitlesFa = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [MotorcycleRepair] = "موتورسازی",
        [CarRepair] = "تعمیرگاه خودرو",
        [QuickService] = "تعویض روغن و آپاراتی",
        [Multi] = "چندکاره",
        [Other] = "سایر",
    };

    /// <summary>Non-experimental service-catalog domain keys allowed for this business type (doc 62 §4.3).</summary>
    public static IReadOnlyList<string> DomainKeysFor(string type) => type switch
    {
        MotorcycleRepair => ["motorcycle", "oil_service", "tires"],
        CarRepair => ["car_repair", "car_body", "car_electrical", "diagnostics", "tires", "ac", "oil_service"],
        QuickService => ["oil_service", "tires", "car_electrical"],
        Multi or Other => ServiceCatalog.Domains.Where(d => !d.Experimental).Select(d => d.Key).ToArray(),
        _ => [],
    };

    public static string[] DefaultVehicleKinds(string type) => type switch
    {
        MotorcycleRepair => ["motorcycle"],
        CarRepair => ["car", "suv", "van", "pickup"],
        QuickService => ["car", "suv", "van", "pickup", "motorcycle"],
        _ => ["car", "suv", "van", "pickup", "motorcycle"],
    };

    public static bool IsValid(string? type) => type is not null && All.Contains(type);
}

/// <summary>Which intake button is primary (doc 59). <see cref="Auto"/> follows the shop's offered services.</summary>
public static class PrimaryIntakes
{
    public const string Auto = "auto";
    public const string Quick = "quick";
    public const string Full = "full";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Auto, Quick, Full };
}

/// <summary>
/// A brand: the branches (businesses) that belong together, e.g. «آرمان روغن» with two shops. Created and changed only by
/// the platform admin. Each branch keeps its own data, licence and staff; the brand only groups them.
/// </summary>
public sealed class Organization
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Tenant
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public required string Vertical { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public long LastCaseNumber { get; set; }
    /// <summary>The branch's own «how did you find us» choices; null means the defaults.</summary>
    public string[]? CustomerSources { get; set; }
    /// <summary>Business setting: every new case must be assigned to someone at intake.</summary>
    public bool RequireAssigneeOnIntake { get; set; } = true;
    /// <summary>Which intake is the main button: <see cref="PrimaryIntakes"/>.</summary>
    public string PrimaryIntake { get; set; } = PrimaryIntakes.Auto;
    /// <summary>Business setting: a «منتظر تأیید مشتری» step after diagnosis. Off by default: the customer already asked for the work.</summary>
    public bool RequireCustomerApproval { get; set; }
    /// <summary>Business setting: the master checks finished work before the customer is told it is ready.</summary>
    public bool RequireFinalReview { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Platform admin switch: an inactive branch cannot be used at all (data is kept).</summary>
    public bool IsActive { get; set; } = true;
    public string? DeactivatedReason { get; set; }
    /// <summary>The brand this branch belongs to (null: a single shop).</summary>
    public Guid? OrganizationId { get; set; }

    public string BusinessType { get; set; } = BusinessTypes.MotorcycleRepair;
    /// <summary>Free text when <see cref="BusinessType"/> is <see cref="BusinessTypes.Other"/> (≤ ۸۰).</summary>
    public string? OtherActivityText { get; set; }
    /// <summary>Vehicle kinds this shop takes in (asset kinds); intake offers only these.</summary>
    public string[] VehicleKinds { get; set; } = ["car", "suv", "van", "pickup", "motorcycle"];
    /// <summary>
    /// Stable keys from <see cref="ServiceCatalog"/> that this shop offers.
    /// Null = legacy tenant that has not configured a profile yet (intake falls back to the built-in vehicle lists).
    /// Empty is not stored; signup and settings require at least one key when configuring.
    /// </summary>
    public string[]? OfferedServiceKeys { get; set; }

    // ── What the customer is told, and what their tracking page shows ──
    /// <summary>Master switch for SMS to customers (each SMS costs the platform credit).</summary>
    public bool CustomerSmsEnabled { get; set; } = true;
    public bool SmsOnOpened { get; set; } = true;
    public bool SmsOnReady { get; set; } = true;
    public bool SmsOnDelivered { get; set; } = true;
    /// <summary>Tracking page: every stage with its time (off: only the current status).</summary>
    public bool TrackShowStages { get; set; } = true;
    /// <summary>Tracking page: the parts and labor list.</summary>
    public bool TrackShowItems { get; set; } = true;
    /// <summary>Tracking page: total, paid and balance.</summary>
    public bool TrackShowAmounts { get; set; } = true;
    /// <summary>New photos start as visible to the customer (each photo can still be switched).</summary>
    public bool PhotosVisibleByDefault { get; set; }
    /// <summary>Business setting: a card-to-card payment must come with a photo of its receipt.</summary>
    public bool RequireTransferReceipt { get; set; }
    /// <summary>Business setting: work (repairing) or buying parts may only start once a payment is recorded.</summary>
    public bool RequirePaymentBeforeWork { get; set; }
    /// <summary>Business setting (doc 59 §8): show the car intake checklist for non-motorcycle vehicles. Off by default.</summary>
    public bool CarChecklistEnabled { get; set; }
    /// <summary>Business setting: use inspection checklists on cases at all. Off hides them and new cases get none.</summary>
    public bool ChecklistsEnabled { get; set; } = true;

    // ── Shop contact shown at the bottom of the tracking page ──
    /// <summary>Tracking page: show the shop's phone number with a call button.</summary>
    public bool TrackShowPhone { get; set; } = true;
    public string? InstagramId { get; set; }
    /// <summary>The shop's logo: a file under the storage root (relative path). Shown on the customer page where the generic wrench icon would be.</summary>
    public string? LogoPath { get; set; }
    public string? MapNeshanUrl { get; set; }
    public string? MapGoogleUrl { get; set; }
    public string? MapWazeUrl { get; set; }
    public string? MapBaladUrl { get; set; }
    /// <summary>https URL of the shop's website; shown on the customer tracking contact list.</summary>
    public string? WebsiteUrl { get; set; }

    // ── Automatic messages beyond the three customer SMS ──
    /// <summary>SMS to the customer when the case waits for a part the customer brings.</summary>
    public bool SmsOnWaitingPart { get; set; }
    /// <summary>SMS to the master when someone else marks work as finished (ready for his review).</summary>
    public bool SmsToMasterOnFinished { get; set; }

    // ── Customer satisfaction survey (a paid add-on) ──
    /// <summary>The add-on is on for this business. Only the platform admin changes it.</summary>
    public bool SurveyEnabled { get; set; }
    /// <summary>Business setting: send the survey SMS after delivery.</summary>
    public bool SurveySendOn { get; set; } = true;
    /// <summary>Minutes after delivery (then moved into sending hours, 08:00–23:00).</summary>
    public int SurveyDelayMinutes { get; set; } = 30;
    /// <summary>Low satisfaction: the average or any answer below this many stars (2–5, default 3). Only these notify.</summary>
    public int SurveyAlertBelow { get; set; } = 3;

    // ── Signup channel & platform stats (doc 58 §7 / §8.1) ──
    /// <summary>When true, platform stats/monitoring/analytics skip this branch (existing shops + admin-made).</summary>
    public bool ExcludeFromStats { get; set; }
    /// <summary>Captured from the landing URL at sign-up (optional).</summary>
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    /// <summary>Referrer host only (no full URL / query), optional.</summary>
    public string? ReferrerHost { get; set; }
    /// <summary>User answer to «از کجا آشنا شدید؟» — see <see cref="AcquisitionSources"/>.</summary>
    public string? AcquisitionSource { get; set; }
    /// <summary>Free text when <see cref="AcquisitionSource"/> is <see cref="AcquisitionSources.Other"/>.</summary>
    public string? AcquisitionOther { get; set; }

    // ── Festival snapshot (doc 60). Set once at claim; later admin edits do not rewrite it. ──
    /// <summary>When the branch won a festival slot. Null for everyone else, including admin-made branches.</summary>
    public DateTimeOffset? FoundingAt { get; set; }
    public int? FestivalFreeMonths { get; set; }
    public int? FestivalDiscountPercent { get; set; }
    /// <summary>Discount applies while <c>now &lt; FestivalDiscountUntil</c>, unless <see cref="FestivalDiscountUnlimited"/>.</summary>
    public DateTimeOffset? FestivalDiscountUntil { get; set; }
    public bool FestivalDiscountUnlimited { get; set; }
    /// <summary>Product codes copied from festival settings at claim time.</summary>
    public string[] FestivalExcludedProductCodes { get; set; } = [];

    // ── Signup SMS digest / welcome (doc 62 §3) ──
    /// <summary>When Arte owners were told about this signup (digest). Null = not yet alerted.</summary>
    public DateTimeOffset? SignupAlertedAt { get; set; }
    /// <summary>When the owner received signup.welcome. Null = not yet sent.</summary>
    public DateTimeOffset? WelcomeSentAt { get; set; }
}

/// <summary>Fixed keys for «از کجا با آرته آشنا شدید؟» at sign-up (doc 58 §7).</summary>
public static class AcquisitionSources
{
    public const string Instagram = "instagram";
    public const string Friend = "friend";
    public const string Google = "google";
    public const string Sms = "sms";
    public const string InPerson = "in_person";
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Instagram, Friend, Google, Sms, InPerson, Other,
    };

    public static readonly IReadOnlyDictionary<string, string> TitlesFa = new Dictionary<string, string>
    {
        [Instagram] = "اینستاگرام",
        [Friend] = "دوست یا همکار",
        [Google] = "جستجوی گوگل",
        [Sms] = "پیامک",
        [InPerson] = "مراجعهٔ حضوری",
        [Other] = "سایر",
    };
}
