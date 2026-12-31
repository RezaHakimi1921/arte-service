using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

public sealed record LicenseStatus(
    string State, int DaysLeft, DateTimeOffset? EndsAt, string? Kind,
    int FreeCasesUsed, int FreeCasesLimit, int FreeCasesLeft, bool OnCaseTrial,
    string[]? Features = null, bool MediaUnlimited = false,
    int PhotoCasesUsed = 0, int PhotoCasesLimit = LicensePolicy.TrialPhotoCaseLimit,
    int VideoCasesUsed = 0, int VideoCasesLimit = LicensePolicy.TrialVideoCaseLimit,
    bool Founding = false, DateTimeOffset? FoundingEndsAt = null, int? FoundingFreeMonths = null,
    int? FoundingDiscountPercent = null, DateTimeOffset? FoundingDiscountUntil = null,
    bool FoundingDiscountUnlimited = false, string[]? FoundingExcludedProductCodes = null);

public sealed record LicenseAccess(
    bool CanGrow, bool CanSendSms, string LockCode, string LockMessage,
    int FreeCasesUsed, int FreeCasesLimit, int FreeCasesLeft, bool OnCaseTrial,
    string? Kind, DateTimeOffset? EndsAt, string[] Features, bool MediaUnlimited,
    int PhotoCasesUsed, int PhotoCasesLimit, int VideoCasesUsed, int VideoCasesLimit);

/// <summary>Licence rules shared by sign-up, the enforcement middleware, /me and the admin panel.</summary>
public static class LicenseService
{
    public const string TrialCasesExhausted = "trial_cases_exhausted";
    public const string LicenseExpired = "license_expired";
    public const string FeatureNotInPlan = "feature_not_in_plan";
    public const string MediaQuotaExhausted = "media_quota_exhausted";
    /// <summary>Marker so the survey-gift backfill never grants a second year (doc 54, owner lock).</summary>
    public const string SurveyGiftBackfillNote = "backfill:survey-media-12m";

    /// <summary>The live licence that ends last, or null when the branch has none left.</summary>
    public static Task<License?> LatestAsync(ArteDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Licenses.AsNoTracking().Where(l => l.TenantId == tenantId)
            .OrderByDescending(l => l.EndsAt).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Latest paid/gift row for stacking a new grant. Case-based trial uses a far <c>EndsAt</c> and must not
    /// push purchases ~50 years out (doc 49 ب۱).
    /// </summary>
    public static Task<License?> LatestPaidOrGiftAsync(ArteDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Licenses.AsNoTracking()
            .Where(l => l.TenantId == tenantId && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift))
            .OrderByDescending(l => l.EndsAt).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Real cases of the branch, including soft-deleted ones (so deleting a case cannot refresh the free quota).
    /// Sample onboarding cases do not count.
    /// </summary>
    public static Task<int> CaseCountAsync(ArteDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter, ArteDbContext.TenantFilter])
            .CountAsync(c => c.TenantId == tenantId && !c.IsSample, ct);

    /// <summary>Paid or gift rows that are in force now. The trial's far EndsAt is not in this set.</summary>
    public static Task<List<License>> LivePaidOrGiftAsync(ArteDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct) =>
        db.Licenses.AsNoTracking()
            .Where(l => l.TenantId == tenantId && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift)
                && l.StartsAt <= now && now < l.EndsAt)
            .ToListAsync(ct);

    /// <summary>True when this branch has ever held a paid or gift licence, including a revoked one.</summary>
    public static Task<bool> EverPaidOrGiftAsync(ArteDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Licenses.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
            .AnyAsync(l => l.TenantId == tenantId && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift), ct);

    public static async Task<LicenseAccess> AccessAsync(ArteDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var used = await CaseCountAsync(db, tenantId, ct);
        var limit = LicensePolicy.TrialCaseLimit;
        var left = Math.Max(0, limit - used);

        // 1. A live paid/gift wins. Features are the union. There is no case cap and no fall-through to trial.
        var live = await LivePaidOrGiftAsync(db, tenantId, now, ct);
        if (live.Count > 0)
        {
            var features = await EffectiveFeaturesAsync(db, live, ct);
            var media = features.Contains(LicenseFeatureCodes.MediaSurvey);
            var headline = live.OrderByDescending(l => l.EndsAt).First();
            // Renewals and gifts queued behind the live one count: the shop sees the real last day.
            var queued = await db.Licenses.AsNoTracking()
                .Where(l => l.TenantId == tenantId && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift) && l.EndsAt > headline.EndsAt)
                .Select(l => new { l.StartsAt, l.EndsAt })
                .ToListAsync(ct);
            var until = LicensePolicy.CoveredUntil(headline.EndsAt, queued.Select(l => (l.StartsAt, l.EndsAt)));
            return Open(used, limit, left, onTrial: false, headline.Kind, until, features, media, 0, 0);
        }

        // 2. Trial rules only when this branch has never had a paid or gift licence.
        if (!await EverPaidOrGiftAsync(db, tenantId, ct))
        {
            var latest = await LatestAsync(db, tenantId, ct);
            if (latest is { Kind: LicenseKinds.Trial } && LicensePolicy.StateOf(latest.EndsAt, now).State != LicenseStates.Expired)
            {
                var (photos, videos) = await MediaCaseCountsAsync(db, tenantId, ct);
                if (used < limit)
                    return Open(used, limit, left, onTrial: true, latest.Kind, latest.EndsAt,
                        [LicenseFeatureCodes.Core], mediaUnlimited: false, photos, videos);
                return Locked(TrialCasesExhausted,
                    "۱۵ پرونده‌ی رایگان این تعمیرگاه تمام شده است. پرونده‌های فعلی را می‌توانید ادامه دهید؛ برای پذیرش و پیامک جدید اشتراک بخرید یا با پشتیبانی آرته تماس بگیرید.",
                    used, limit, 0, onTrial: true, latest.Kind, latest.EndsAt, photos, videos);
            }
        }

        // 3. Expired, or a paid/gift that has not started yet and the previous one has ended. No free cases.
        return Locked(LicenseExpired,
            "اعتبار اشتراک این تعمیرگاه تمام شده است. پرونده‌های فعلی را می‌توانید ادامه دهید؛ برای پذیرش جدید اشتراک را تمدید کنید.",
            used, limit, left, onTrial: false, LicenseKinds.Paid, null, 0, 0);
    }

    public static async Task<LicenseStatus> StatusAsync(ArteDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var access = await AccessAsync(db, tenantId, now, ct);
        var (state, days) = access.CanGrow
            ? LicensePolicy.StateOf(access.EndsAt, now)
            : (LicenseStates.Expired, 0);
        if (access is { OnCaseTrial: true, CanGrow: true })
            state = access.FreeCasesLeft <= 3 ? LicenseStates.Expiring : LicenseStates.Active;
        var founding = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.FoundingAt, t.FestivalFreeMonths, t.FestivalDiscountPercent,
                t.FestivalDiscountUntil, t.FestivalDiscountUnlimited, t.FestivalExcludedProductCodes,
            })
            .SingleOrDefaultAsync(ct);
        DateTimeOffset? foundingEnds = null;
        if (founding?.FoundingAt is not null)
        {
            foundingEnds = await db.Licenses.AsNoTracking()
                .Where(l => l.TenantId == tenantId && l.Note == FestivalNotes.Gift)
                .OrderByDescending(l => l.EndsAt)
                .Select(l => (DateTimeOffset?)l.EndsAt)
                .FirstOrDefaultAsync(ct);
        }
        return new LicenseStatus(state, days, access.EndsAt, access.Kind,
            access.FreeCasesUsed, access.FreeCasesLimit, access.FreeCasesLeft, access.OnCaseTrial,
            access.Features, access.MediaUnlimited,
            access.PhotoCasesUsed, access.PhotoCasesLimit, access.VideoCasesUsed, access.VideoCasesLimit,
            founding?.FoundingAt is not null, foundingEnds, founding?.FestivalFreeMonths,
            founding?.FestivalDiscountPercent, founding?.FestivalDiscountUntil,
            founding?.FestivalDiscountUnlimited ?? false, founding?.FestivalExcludedProductCodes);
    }

    /// <summary>A fresh survey invite is allowed on the free plan, or when a live paid/gift includes media_survey.</summary>
    public static bool AllowsFreshSurvey(LicenseAccess access) =>
        access.MediaUnlimited || (access.OnCaseTrial && access.CanSendSms);

    public static string[] FeaturesForGrant(IEnumerable<string>? packageCodes, bool hasPackage) 
    {
        if (hasPackage)
        {
            var codes = (packageCodes ?? []).Where(LicenseFeatureCodes.All.Contains).Distinct(StringComparer.Ordinal)
                .OrderBy(c => c, StringComparer.Ordinal).ToArray();
            return codes.Length == 0 ? [LicenseFeatureCodes.Core] : codes;
        }
        // A manual gift or legacy plan with no package keeps both capabilities (same as the migration).
        return [LicenseFeatureCodes.Core, LicenseFeatureCodes.MediaSurvey];
    }

    /// <summary>Distinct cases that already hold a photo or a video. Soft-deleted files and cases still count; samples and receipts do not.</summary>
    public static async Task<(int Photos, int Videos)> MediaCaseCountsAsync(ArteDbContext db, Guid tenantId, CancellationToken ct)
    {
        var rows = await (
            from a in db.CaseAttachments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter, ArteDbContext.TenantFilter])
            join c in db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter, ArteDbContext.TenantFilter]) on a.CaseId equals c.Id
            where a.TenantId == tenantId && c.TenantId == tenantId && !c.IsSample
                && a.Purpose != AttachmentPurposes.Receipt && a.Purpose != AttachmentPurposes.CustomerReceipt
            select new { a.CaseId, a.ContentType }).ToListAsync(ct);
        var photos = rows.Where(r => r.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.CaseId).Distinct().Count();
        var videos = rows.Where(r => r.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.CaseId).Distinct().Count();
        return (photos, videos);
    }

    public static async Task<bool> CaseHasMediaAsync(ArteDbContext db, Guid tenantId, Guid caseId, bool video, CancellationToken ct)
    {
        var rows = db.CaseAttachments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter, ArteDbContext.TenantFilter])
            .Where(a => a.TenantId == tenantId && a.CaseId == caseId
                && a.Purpose != AttachmentPurposes.Receipt && a.Purpose != AttachmentPurposes.CustomerReceipt);
        return video
            ? await rows.AnyAsync(a => a.ContentType.StartsWith("video/"), ct)
            : await rows.AnyAsync(a => a.ContentType.StartsWith("image/"), ct);
    }

    /// <summary>Held until the surrounding transaction commits, so two uploads cannot both pass the free quota.</summary>
    public static Task LockMediaQuotaAsync(ArteDbContext db, Guid tenantId, CancellationToken ct)
    {
        Span<byte> bytes = stackalloc byte[16];
        tenantId.TryWriteBytes(bytes);
        var key = BitConverter.ToInt32(bytes[..4]);
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({54054}, {key})", ct);
    }

    public static IResult? MediaBlocked(LicenseAccess access, bool video, bool caseAlreadyHas, int photos, int videos)
    {
        if (access.MediaUnlimited) return null;
        // A live trial keeps its photo/video quota even after the 15 free cases are used.
        if (!access.OnCaseTrial && !access.CanGrow)
            return Results.Problem(statusCode: 402, title: access.LockMessage,
                extensions: new Dictionary<string, object?> { ["code"] = access.LockCode });
        if (!access.OnCaseTrial)
            return Results.Problem(statusCode: 402,
                title: "عکس، فیلم و نظرسنجی تازه در پلن فعلی این شعبه نیست. برای فعال شدن، افزونه رسانه و نظرسنجی را بخرید.",
                extensions: new Dictionary<string, object?> { ["code"] = FeatureNotInPlan });
        var used = video ? videos : photos;
        var limit = video ? LicensePolicy.TrialVideoCaseLimit : LicensePolicy.TrialPhotoCaseLimit;
        if (!caseAlreadyHas && used >= limit)
        {
            var what = video ? "فیلم" : "عکس";
            return Results.Problem(statusCode: 402,
                title: $"سقف رایگان {what} ({limit} پرونده) پر شده است. حذف فایل سهمیه را برنمی‌گرداند. برای بدون سقف، افزونه رسانه و نظرسنجی را بخرید.",
                extensions: new Dictionary<string, object?> { ["code"] = MediaQuotaExhausted });
        }
        return null;
    }

    /// <summary>New shops: long-lived trial row; growth is gated by <see cref="LicensePolicy.TrialCaseLimit"/> cases.</summary>
    public static License Trial(Guid tenantId, DateTimeOffset now) => new()
    {
        TenantId = tenantId, Kind = LicenseKinds.Trial, StartsAt = now, EndsAt = now.AddYears(50),
        Features = [LicenseFeatureCodes.Core, LicenseFeatureCodes.MediaSurvey],
        Note = $"آزمایشی: {LicensePolicy.TrialCaseLimit} پرونده رایگان (شامل نظرسنجی)", CreatedAt = now,
    };

    /// <summary>
    /// A festival gift with <see cref="License.GrantAllCurrentAndFutureFeatures"/> unlocks every active catalog
    /// product, including ones added after the grant. Everyone else keeps the snapshotted codes.
    /// </summary>
    static async Task<string[]> EffectiveFeaturesAsync(ArteDbContext db, List<License> live, CancellationToken ct)
    {
        if (!live.Exists(l => l.GrantAllCurrentAndFutureFeatures))
            return UnionFeatures(live);
        var active = await db.LicenseProducts.AsNoTracking().Where(p => p.IsActive).Select(p => p.Code).ToListAsync(ct);
        // Never drop what the licences already hold (e.g. core) if the catalog is missing a row (doc 65 bug 5).
        return active.Concat(UnionFeatures(live)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();
    }

    static string[] UnionFeatures(IEnumerable<License> rows) =>
        rows.SelectMany(l => l.Features ?? []).Where(LicenseFeatureCodes.All.Contains)
            .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();

    static LicenseAccess Open(int used, int limit, int left, bool onTrial, string? kind, DateTimeOffset? ends,
        string[] features, bool mediaUnlimited, int photos, int videos) =>
        new(true, true, "", "", used, limit, left, onTrial, kind, ends, features, mediaUnlimited,
            photos, LicensePolicy.TrialPhotoCaseLimit, videos, LicensePolicy.TrialVideoCaseLimit);

    static LicenseAccess Locked(string code, string message, int used, int limit, int left, bool onTrial,
        string? kind, DateTimeOffset? ends, int photos, int videos) =>
        new(false, false, code, message, used, limit, left, onTrial, kind, ends, [LicenseFeatureCodes.Core], false,
            photos, LicensePolicy.TrialPhotoCaseLimit, videos, LicensePolicy.TrialVideoCaseLimit);

    /// <summary>
    /// Businesses created before licences existed get one trial from today, once: a business that ever had a
    /// licence (even a revoked one) is left alone, so a revoke is not undone by a restart.
    /// </summary>
    public static async Task<int> BackfillAsync(ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var licensed = db.Licenses.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).Select(l => l.TenantId);
        var missing = await db.Tenants.Where(t => !licensed.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        foreach (var id in missing) db.Licenses.Add(Trial(id, now));
        if (missing.Count > 0) await db.SaveChangesAsync(ct);
        return missing.Count;
    }

    /// <summary>
    /// One gift year of core + media_survey for branches the admin had already switched survey on,
    /// when they have no live paid/gift. Idempotent via <see cref="SurveyGiftBackfillNote"/>.
    /// Called once from startup (DataFixes); a later signup is not gifted.
    /// </summary>
    public static async Task<int> BackfillSurveyGiftsAsync(ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var tenants = await db.Tenants.AsNoTracking().Where(t => t.SurveyEnabled).Select(t => t.Id).ToListAsync(ct);
        var n = 0;
        foreach (var id in tenants)
        {
            if (await db.Licenses.AnyAsync(l => l.TenantId == id
                    && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift)
                    && l.StartsAt <= now && now < l.EndsAt, ct))
                continue;
            var marked = await db.Licenses.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
                .AnyAsync(l => l.TenantId == id && l.Note == SurveyGiftBackfillNote, ct);
            if (marked) continue;
            db.Licenses.Add(new License
            {
                TenantId = id, Kind = LicenseKinds.Gift,
                Features = [LicenseFeatureCodes.Core, LicenseFeatureCodes.MediaSurvey],
                StartsAt = now, EndsAt = now.AddMonths(12), PriceRials = 0,
                PlanName = "هدیه ۱۲ ماهه رسانه و نظرسنجی",
                Note = SurveyGiftBackfillNote, CreatedAt = now,
            });
            n++;
        }
        if (n > 0) await db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>The owner's price list (toman → rials), created once; afterwards prices are edited in the admin panel.</summary>
    public static async Task SeedPlansAsync(ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Plans.AnyAsync(ct)) return;
        (string Name, int Months, long Toman)[] plans =
        [
            ("یک ماهه", 1, 1_000_000), ("سه ماهه", 3, 2_500_000), ("شش ماهه", 6, 5_000_000),
            ("نه ماهه", 9, 7_500_000), ("یک ساله", 12, 10_000_000),
        ];
        var order = 0;
        foreach (var p in plans)
            db.Plans.Add(new Plan { Name = p.Name, Months = p.Months, PriceRials = p.Toman * 10, SortOrder = order++, CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Product + package catalog (doc 49 §3). Old <see cref="Plan"/> rows stay for history but are switched off
    /// once the catalog exists. Idempotent.
    /// </summary>
    public static async Task SeedLicenseCatalogAsync(ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        LicenseProduct core, addon;
        if (!await db.LicenseProducts.AnyAsync(ct))
        {
            core = new LicenseProduct
            {
                Code = LicenseFeatureCodes.Core, NameFa = "پایه", MonthlyPriceRials = 4_000_000L * 10,
                SortOrder = 0, CreatedAt = now, UpdatedAt = now,
            };
            addon = new LicenseProduct
            {
                Code = LicenseFeatureCodes.MediaSurvey, NameFa = "افزونه رسانه و نظرسنجی", MonthlyPriceRials = 2_000_000L * 10,
                SortOrder = 1, CreatedAt = now, UpdatedAt = now,
            };
            db.LicenseProducts.AddRange(core, addon);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            core = await db.LicenseProducts.SingleAsync(p => p.Code == LicenseFeatureCodes.Core, ct);
            addon = await db.LicenseProducts.SingleAsync(p => p.Code == LicenseFeatureCodes.MediaSurvey, ct);
        }

        if (!await db.LicensePackages.AnyAsync(ct))
        {
            // Final prices from doc 49 (million toman → rials).
            (string Name, int Months, long FinalToman, bool WithAddon, int Sort)[] rows =
            [
                ("پایه یک‌ماهه", 1, 4_000_000, false, 10),
                ("کامل یک‌ماهه", 1, 6_000_000, true, 11),
                ("پایه سه‌ماهه", 3, 10_000_000, false, 20),
                ("کامل سه‌ماهه", 3, 15_000_000, true, 21),
                ("پایه شش‌ماهه", 6, 20_000_000, false, 30),
                ("کامل شش‌ماهه", 6, 30_000_000, true, 31),
                ("پایه نه‌ماهه", 9, 30_000_000, false, 40),
                ("کامل نه‌ماهه", 9, 45_000_000, true, 41),
                ("پایه یک‌ساله", 12, 40_000_000, false, 50),
                ("کامل یک‌ساله", 12, 50_000_000, true, 51),
            ];
            foreach (var row in rows)
            {
                var products = row.WithAddon ? new[] { core, addon } : new[] { core };
                var key = LicensePricing.ProductKeyOf(products.Select(p => p.Code));
                var list = LicensePricing.ListPriceRials(products.Select(p => p.MonthlyPriceRials), row.Months);
                var pkg = new LicensePackage
                {
                    Name = row.Name, Months = row.Months, ListPriceRials = list,
                    FinalPriceRials = row.FinalToman * 10, ShowOnSite = true, IsActiveForPurchase = true,
                    SortOrder = row.Sort, ProductKey = key, CreatedAt = now, UpdatedAt = now,
                };
                foreach (var p in products)
                    pkg.Products.Add(new LicensePackageProduct { ProductId = p.Id });
                db.LicensePackages.Add(pkg);
            }
            await db.SaveChangesAsync(ct);
        }

        // Legacy plans are kept for old grants; new sales go through packages.
        var legacy = await db.Plans.Where(p => p.IsActive).ToListAsync(ct);
        if (legacy.Count > 0)
        {
            foreach (var p in legacy) { p.IsActive = false; p.UpdatedAt = now; }
            await db.SaveChangesAsync(ct);
        }

        if (!await db.LicenseComparisonRows.AnyAsync(ct))
        {
            (string Title, string Free, string Core, string Full)[] compare =
            [
                ("پذیرش و پرونده", "۱۵ پرونده", "✓", "✓"),
                ("لینک پیگیری مشتری", "✓", "✓", "✓"),
                ("فاکتور و پرداخت", "✓", "✓", "✓"),
                ("کارکنان و حقوق", "✓", "✓", "✓"),
                ("گزارش‌ها", "✓", "✓", "✓"),
                ("ثبت خسارت", "✓", "✓", "✓"),
                ("عکس", "۱۰ پرونده", "✗", "✓"),
                ("فیلم", "۵ پرونده", "✗", "✓"),
                ("نظرسنجی مشتری", "✓", "✗", "✓"),
            ];
            var order = 0;
            foreach (var row in compare)
            {
                db.LicenseComparisonRows.Add(new LicenseComparisonRow
                {
                    Title = row.Title, FreeValue = row.Free, CoreValue = row.Core, FullValue = row.Full,
                    SortOrder = order++, CreatedAt = now, UpdatedAt = now,
                });
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
