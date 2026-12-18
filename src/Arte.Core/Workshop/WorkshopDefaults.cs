namespace Arte.Core.Workshop;

/// <summary>
/// A starting point for the intake checklists. The business edits it freely in Settings (add, rename, reorder, switch off);
/// it is only copied into a business when the manager asks for it.
/// </summary>
public static class WorkshopDefaults
{
    private static readonly (string Group, string Title)[] Common =
    [
        ("بدنه و ظاهر", "خط‌وخش و ضربه‌دیدگی بدنه و قاب‌ها"),
        ("بدنه و ظاهر", "وضعیت باک، رنگ و آرم‌ها"),
        ("بدنه و ظاهر", "آینه‌ها"),
        ("برق", "باتری و ترمینال‌ها"),
        ("برق", "استارت برقی"),
        ("برق", "چراغ جلو (کوتاه و بلند)"),
        ("برق", "چراغ ترمز و راهنماها"),
        ("برق", "بوق"),
        ("برق", "سوئیچ و قفل فرمان"),
        ("برق", "فیوزها و سیم‌کشی قابل مشاهده"),
        ("موتور", "روشن شدن و دور آرام"),
        ("موتور", "صدای غیرعادی موتور"),
        ("موتور", "نشتی روغن یا بنزین"),
        ("موتور", "سطح و رنگ روغن موتور"),
        ("موتور", "فیلتر هوا"),
        ("موتور", "شمع"),
        ("اگزوز", "اگزوز (صدا، نشتی، شل بودن)"),
        ("ترمز", "لنت یا کفشک ترمز جلو"),
        ("ترمز", "لنت یا کفشک ترمز عقب"),
        ("ترمز", "سطح روغن ترمز و دسته‌ها"),
        ("جلوبندی و تعلیق", "کمک‌فنر جلو (نشتی، نرمی)"),
        ("جلوبندی و تعلیق", "کمک‌فنر عقب"),
        ("جلوبندی و تعلیق", "بلبرینگ فرمان (لقی و سفتی)"),
        ("چرخ و لاستیک", "باد و آج لاستیک جلو"),
        ("چرخ و لاستیک", "باد و آج لاستیک عقب"),
        ("چرخ و لاستیک", "رینگ، پره‌ها و لقی چرخ‌ها"),
        ("کنترل‌ها", "گاز (کابل و برگشت)"),
        ("کنترل‌ها", "کیلومترشمار و چراغ‌های هشدار"),
    ];

    private static readonly (string Group, string Title)[] GearedOnly =
    [
        ("انتقال قدرت", "کلاچ (فاصله‌ی دسته، گرفتن و سُر خوردن)"),
        ("انتقال قدرت", "جابه‌جا شدن دنده‌ها و خلاص"),
        ("انتقال قدرت", "زنجیر و دنده‌ها (کشش، روغن‌کاری، فرسودگی)"),
    ];

    private static readonly (string Group, string Title)[] AutomaticOnly =
    [
        ("انتقال قدرت", "تسمه و گوی‌های CVT (صدا، لرزش، سُر خوردن)"),
        ("انتقال قدرت", "کلاچ سانتریفیوژ و بوش‌ها"),
        ("انتقال قدرت", "روغن گیربکس (در مدل‌هایی که دارند)"),
    ];

    /// <summary>Default car intake rows (doc 59 §8). None are required.</summary>
    private static readonly (string Group, string Title)[] CarRows =
    [
        ("پذیرش خودرو", "مدارک خودرو"),
        ("پذیرش خودرو", "سوئیچ و ریموت"),
        ("پذیرش خودرو", "لاستیک زاپاس"),
        ("پذیرش خودرو", "جک و آچار چرخ"),
        ("پذیرش خودرو", "ضبط و پخش"),
        ("پذیرش خودرو", "وسایل شخصی داخل خودرو"),
        ("پذیرش خودرو", "خط‌وخش و ضربه‌ی بدنه"),
        ("پذیرش خودرو", "شیشه‌ها و آینه‌ها"),
        ("پذیرش خودرو", "چراغ‌های هشدار داشبورد"),
        ("پذیرش خودرو", "وضعیت لاستیک‌ها"),
    ];

    /// <summary>The default checklist for a template key (motorcycle geared/automatic or car).</summary>
    public static IReadOnlyList<(string Group, string Title)> Checklist(string motorType) => motorType switch
    {
        MotorTypes.Car => CarRows,
        MotorTypes.Automatic => [.. Common, .. AutomaticOnly],
        _ => [.. Common, .. GearedOnly],
    };

    /// <summary>Car defaults are optional ticks; motorcycle defaults stay required.</summary>
    public static bool DefaultRequired(string motorType) => motorType != MotorTypes.Car;
}
