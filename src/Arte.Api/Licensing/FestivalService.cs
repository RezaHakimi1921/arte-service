using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Licensing;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

public readonly record struct FestivalOrderPrice(
    long FinalPriceRials, long? PreFestivalPriceRials, int? Percent, long FestivalDiscountRials);

/// <summary>Festival capacity, the six-month gift, and the snapshotted discount (doc 60).</summary>
public static class FestivalService
{
    /// <summary>Serialises slot claims so two sign-ups cannot both take the last place.</summary>
    public const int AdvisoryLockKey = 54055;

    public static async Task<FestivalSettings> EnsureAsync(ArteDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.FestivalSettings.SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (row is not null) return row;
        row = new FestivalSettings { Id = 1, UpdatedAt = now };
        db.FestivalSettings.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    public static async Task<int> SlotsUsedAsync(ArteDbContext db, CancellationToken ct) =>
        await db.Tenants.CountAsync(t => t.FoundingAt != null && !t.ExcludeFromStats, ct);

    /// <summary>
    /// Claims a slot onto <paramref name="tenant"/> when the festival is on, a place remains, and this mobile
    /// does not already hold an in-stats slot. Caller holds the transaction and saves. Returns the gift licence,
    /// or null when the branch stays on the normal trial.
    /// </summary>
    public static async Task<License?> TryClaimAsync(ArteDbContext db, Tenant tenant, Guid ownerUserId, DateTimeOffset now, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey}, {1})", ct);
        var settings = await db.FestivalSettings.SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (settings is not { Enabled: true }) return null;

        var used = await SlotsUsedAsync(db, ct);
        if (used >= settings.Capacity) return null;

        var mobile = await db.Users.Where(u => u.Id == ownerUserId).Select(u => u.Mobile).SingleAsync(ct);
        var mobileHoldsSlot = await (
            from m in db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            join u in db.Users on m.UserId equals u.Id
            join t in db.Tenants on m.TenantId equals t.Id
            where u.Mobile == mobile && m.Role == Roles.Owner && m.IsActive
                && t.FoundingAt != null && !t.ExcludeFromStats
            select t.Id).AnyAsync(ct);
        if (mobileHoldsSlot) return null;

        var codes = await db.LicenseProducts.AsNoTracking().Where(p => p.IsActive).Select(p => p.Code).ToListAsync(ct);
        if (!codes.Contains(LicenseFeatureCodes.Core)) codes.Add(LicenseFeatureCodes.Core);
        if (!codes.Contains(LicenseFeatureCodes.MediaSurvey)) codes.Add(LicenseFeatureCodes.MediaSurvey);
        var features = codes.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToArray();

        var giftEnd = now.AddMonths(settings.FreeMonths);
        tenant.FoundingAt = now;
        tenant.FestivalFreeMonths = settings.FreeMonths;
        tenant.FestivalDiscountPercent = settings.DiscountPercent;
        tenant.FestivalDiscountUnlimited = settings.DiscountMonths is null;
        tenant.FestivalDiscountUntil = settings.DiscountMonths is int months ? giftEnd.AddMonths(months) : null;
        tenant.FestivalExcludedProductCodes = settings.ExcludedProductCodes ?? [];

        return new License
        {
            TenantId = tenant.Id,
            Kind = LicenseKinds.Gift,
            Features = features,
            GrantAllCurrentAndFutureFeatures = true,
            StartsAt = now,
            EndsAt = giftEnd,
            PriceRials = 0,
            PlanName = "جشنواره ۱۰۰ نفر اول",
            Note = FestivalNotes.Gift,
            CreatedAt = now,
        };
    }

    public static async Task<FestivalOrderPrice> PriceAsync(ArteDbContext db, Guid tenantId, DateTimeOffset now,
        IReadOnlyList<string> productCodes, long customerPriceRials, CancellationToken ct)
    {
        var snap = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.FestivalDiscountPercent, t.FestivalDiscountUntil, t.FestivalDiscountUnlimited, t.FestivalExcludedProductCodes,
            })
            .SingleOrDefaultAsync(ct);
        if (snap is null
            || !FestivalDiscount.WindowOpen(now, snap.FestivalDiscountPercent, snap.FestivalDiscountUntil, snap.FestivalDiscountUnlimited)
            || FestivalDiscount.ProductExcluded(productCodes, snap.FestivalExcludedProductCodes))
            return new FestivalOrderPrice(customerPriceRials, null, null, 0);

        var cut = FestivalDiscount.CutRials(customerPriceRials, snap.FestivalDiscountPercent!.Value);
        if (cut <= 0) return new FestivalOrderPrice(customerPriceRials, null, null, 0);
        return new FestivalOrderPrice(customerPriceRials - cut, customerPriceRials, snap.FestivalDiscountPercent, cut);
    }

    /// <summary>Frees every in-stats festival slot held by this mobile. The gift licence stays.</summary>
    public static async Task<int> ReleaseMobileAsync(ArteDbContext db, string mobile, CancellationToken ct)
    {
        var ids = await (
            from m in db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            join u in db.Users on m.UserId equals u.Id
            join t in db.Tenants on m.TenantId equals t.Id
            where u.Mobile == mobile && m.Role == Roles.Owner && t.FoundingAt != null && !t.ExcludeFromStats
            select t.Id).Distinct().ToListAsync(ct);
        if (ids.Count == 0) return 0;
        return await db.Tenants.Where(t => ids.Contains(t.Id) && !t.ExcludeFromStats)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExcludeFromStats, true), ct);
    }
}
