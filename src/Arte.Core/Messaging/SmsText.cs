using System.Text;
using System.Text.RegularExpressions;

namespace Arte.Core.Messaging;

/// <summary>Tags a message text may contain, written {{Tag}}.</summary>
public static class SmsTags
{
    public const string CustomerName = "CustomerName";
    public const string CustomerLink = "CustomerLink";
    public const string WorkshopName = "WorkshopName";
    public const string CaseCode = "CaseCode";
    public const string Vehicle = "Vehicle";
    public const string Code = "Code";

    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>
    {
        [CustomerName] = "نام مشتری",
        [CustomerLink] = "لینک پیگیری یا نظرسنجی مشتری",
        [WorkshopName] = "نام تعمیرگاه / شعبه",
        [CaseCode] = "کد پرونده (CASE-123)",
        [Vehicle] = "وسیله‌ی نقلیه",
        [Code] = "کد ورود (فقط پیامک ورود)",
    };

    /// <summary>Sample values for the preview.</summary>
    public static readonly IReadOnlyDictionary<string, string> Samples = new Dictionary<string, string>
    {
        [CustomerName] = "رضا احمدی",
        [CustomerLink] = "service.artepersia.com/t/abcd234xyz",
        [WorkshopName] = "مکانیک موتور",
        [CaseCode] = "CASE-123",
        [Vehicle] = "موتور هوندا ۱۲۵",
        [Code] = "123456",
    };

    private static readonly Regex Pattern = new(@"\{\{\s*([A-Za-z]+)\s*\}\}", RegexOptions.Compiled);

    public static IEnumerable<string> Used(string text) => Pattern.Matches(text).Select(m => m.Groups[1].Value).Distinct();

    public static string Fill(string text, IReadOnlyDictionary<string, string> values) =>
        Pattern.Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : "");
}

/// <summary>The messages a branch can word itself, with the system default text of each.</summary>
public static class SmsTemplates
{
    public const int MaxLength = 400;

    public sealed record Definition(string Key, string Title, string Default, bool NeedsLink);

    /// <summary>Per-branch messages. The login code (auth.otp) is system-wide and not listed.</summary>
    public static readonly IReadOnlyList<Definition> Branch =
    [
        new(MessageKeys.CaseOpened, "هنگام پذیرش",
            "🚗 اطلاعیه پذیرش خودرو\n\n{{CustomerName}} عزیز،\nخودروی {{Vehicle}} در {{WorkshopName}} پذیرش شد.\n\nبرای مشاهده وضعیت پذیرش و پیگیری مراحل سرویس و تعمیر، از لینک زیر استفاده کنید:\n\n{{CustomerLink}}", true),
        new(MessageKeys.CaseReady, "آماده‌ی تحویل",
            "✅ خودرو آماده تحویل است\n\n{{CustomerName}} عزیز،\nخودروی {{Vehicle}} پس از انجام خدمات موردنظر، در {{WorkshopName}} آماده تحویل است.\n\nبرای مشاهده جزئیات خدمات انجام‌شده:\n\n{{CustomerLink}}", true),
        new(MessageKeys.CaseDelivered, "هنگام تحویل",
            "📋 اطلاعیه تحویل خودرو\n\n{{CustomerName}} عزیز،\nخودروی {{Vehicle}} به شما تحویل داده شد.\n\nسوابق خدمات، جزئیات تعمیرات و اطلاعات ضمانت از طریق لینک زیر در دسترس شماست:\n\n{{CustomerLink}}", true),
        new(MessageKeys.CaseLink, "ارسال دوباره‌ی لینک (از پرونده)",
            "🚗 پیگیری وضعیت خودرو\n\n{{CustomerName}} عزیز،\nبرای مشاهده آخرین وضعیت خودروی {{Vehicle}} و جزئیات خدمات ثبت‌شده در {{WorkshopName}}، از لینک زیر استفاده کنید:\n\n{{CustomerLink}}", true),
        new(MessageKeys.CaseWaitingPart, "منتظر قطعه‌ی مشتری",
            "🔧 اطلاعیه وضعیت تعمیر خودرو\n\n{{CustomerName}} عزیز،\nادامه مراحل تعمیر خودروی {{Vehicle}} در انتظار تأمین قطعه است.\n\nپس از فراهم شدن قطعه، مراحل کار ادامه خواهد یافت.\n\nبرای مشاهده آخرین وضعیت:\n\n{{CustomerLink}}", true),
        new(MessageKeys.SurveyRequest, "نظرسنجی بعد از تحویل",
            "⭐ ثبت نظر درباره خدمات\n\n{{CustomerName}} عزیز،\nاز انتخاب {{WorkshopName}} سپاسگزاریم.\n\nلطفاً تجربه خود از خدمات ارائه‌شده را از طریق لینک زیر با ما به اشتراک بگذارید. نظرات شما به بهبود کیفیت خدمات کمک می‌کند.\n\n{{CustomerLink}}", true),
        new(MessageKeys.StaffWorkFinished, "به استادکار: کار در انتظار بازبینی",
            "🔔 اعلام اتمام عملیات\n\nخودروی {{Vehicle}} با کد پذیرش {{CaseCode}}، مراحل سرویس و تعمیر را به پایان رسانده است.\n\nلطفاً جهت بررسی و بازبینی نهایی اقدام کنید.\n\n{{WorkshopName}}", false),
    ];

    public const string OtpDefault = "آرته سرویس\nکد ورود: {{Code}}\nدر اختیار کسی نگذارید.";

    public const string SignupAlertDefault = "آرته سرویس\nثبت‌نام جدید: {{WorkshopName}}\nمالک: {{CustomerName}}";

    /// <summary>CustomerName carries the last-success time (Tehran) or «نامشخص».</summary>
    public const string BackupStaleDefault = "آرته سرویس\nبک‌آپ کهنه یا ناموفق است.\nآخرین موفقیت: {{CustomerName}}";

    /// <summary>Welcome to the new shop owner (doc 62 §3.3). Editable via PlatformSmsText.</summary>
    public const string SignupWelcomeDefault =
        "آرته سرویس\n{{CustomerName}} عزیز، ثبت‌نام شما در آرته سرویس انجام شد.\nservice.artepersia.com";

    /// <summary>Digest multi-signup line goes in CustomerName; shop token unused.</summary>
    public const string SignupDigestSummaryDefault = "آرته سرویس\n{{CustomerName}}";

    public static Definition? Find(string key) => Branch.FirstOrDefault(d => d.Key == key);

    public static bool IsPlatformEditable(string key) => key == MessageKeys.SignupWelcome;

    public static string DefaultFor(string key) =>
        key == MessageKeys.AuthOtp ? OtpDefault
        : key == MessageKeys.SignupAlert ? SignupAlertDefault
        : key == MessageKeys.SignupWelcome ? SignupWelcomeDefault
        : key == MessageKeys.BackupStale ? BackupStaleDefault
        : Find(key)?.Default ?? "";

    /// <summary>Persian error for a text the admin cannot save, or null when it is fine.</summary>
    public static string? Validate(string key, string text)
    {
        if (IsPlatformEditable(key))
            return ValidatePlatform(key, text);
        var def = Find(key);
        if (def is null) return "این نوع پیام قابل تنظیم نیست.";
        if (string.IsNullOrWhiteSpace(text)) return "متن پیامک خالی است.";
        if (text.Length > MaxLength) return $"متن پیامک از {MaxLength} نویسه بلندتر است.";
        var unknown = SmsTags.Used(text).Where(t => !SmsTags.Titles.ContainsKey(t) || t == SmsTags.Code).ToList();
        if (unknown.Count > 0) return $"تگ ناشناخته: {string.Join("، ", unknown.Select(t => "{{" + t + "}}"))}";
        if (def.NeedsLink && !SmsTags.Used(text).Contains(SmsTags.CustomerLink)) return "این پیام باید {{CustomerLink}} را داشته باشد.";
        return null;
    }

    /// <summary>Same length/tag rules as branch templates; only <see cref="MessageKeys.SignupWelcome"/> for now.</summary>
    public static string? ValidatePlatform(string key, string text)
    {
        if (!IsPlatformEditable(key)) return "این نوع پیام قابل تنظیم نیست.";
        if (string.IsNullOrWhiteSpace(text)) return "متن پیامک خالی است.";
        if (text.Length > MaxLength) return $"متن پیامک از {MaxLength} نویسه بلندتر است.";
        var unknown = SmsTags.Used(text).Where(t => !SmsTags.Titles.ContainsKey(t) || t == SmsTags.Code).ToList();
        if (unknown.Count > 0) return $"تگ ناشناخته: {string.Join("، ", unknown.Select(t => "{{" + t + "}}"))}";
        return null;
    }
}

/// <summary>
/// How many billable parts a text takes. An estimate from the standard rules (GSM-7: 160 / 153 per part, anything
/// else, Persian included, is UCS-2: 70 / 67); the operator line has the last word.
/// </summary>
public static class SmsParts
{
    private const string Gsm7Basic =
        "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
    private const string Gsm7Extended = "^{}\\[~]|€\f";

    public static int Count(string body)
    {
        if (string.IsNullOrEmpty(body)) return 0;
        var gsmUnits = 0;
        var gsm = true;
        foreach (var ch in body)
        {
            if (Gsm7Basic.Contains(ch)) gsmUnits++;
            else if (Gsm7Extended.Contains(ch)) gsmUnits += 2;
            else { gsm = false; break; }
        }
        if (gsm) return gsmUnits <= 160 ? 1 : (int)Math.Ceiling(gsmUnits / 153.0);
        var units = Encoding.Unicode.GetByteCount(body) / 2;   // UTF-16 code units: an emoji counts 2
        return units <= 70 ? 1 : (int)Math.Ceiling(units / 67.0);
    }
}
