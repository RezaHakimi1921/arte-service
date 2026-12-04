using Arte.Core.Billing;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Resolves the pay terms for a performer on one case service: per-work-type override when
/// <c>CatalogKey</c> is set and an agreement exists; otherwise the membership default (ARTE-21).
/// </summary>
public static class CaseServicePay
{
    public static string? NormalizeCatalogKey(string? catalogKey, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(catalogKey)) return null;
        var key = catalogKey.Trim();
        if (!ServiceCatalog.ByKey.ContainsKey(key))
        {
            error = "نوع کار معتبر نیست.";
            return null;
        }
        return key;
    }

    /// <summary>Exact TitleFa → catalog key; free-text intake labels that are not catalog titles stay null.</summary>
    public static string? TryResolveCatalogKeyFromTitle(string title)
    {
        var t = title.Trim();
        if (t.Length == 0) return null;
        foreach (var s in ServiceCatalog.Services)
        {
            if (string.Equals(s.TitleFa, t, StringComparison.Ordinal)) return s.Key;
        }
        return null;
    }

    public static async Task<Commission.Terms> ResolveTermsAsync(
        ArteDbContext db, Membership member, string? catalogKey, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(catalogKey))
        {
            var row = await db.MembershipWorkTypePays.AsNoTracking()
                .SingleOrDefaultAsync(x => x.MembershipId == member.Id && x.CatalogKey == catalogKey, ct);
            if (row is not null)
                return new Commission.Terms(row.CommissionType, row.CommissionPercent, row.CommissionFixedRials, row.CommissionBase);
        }
        return Commission.FromMembership(member);
    }

    public static bool TryValidateTerms(string type, decimal? percent, long? fixedRials, string? commissionBase,
        out Commission.Terms terms, out Dictionary<string, string[]> errors)
    {
        errors = new Dictionary<string, string[]>();
        terms = default;
        if (!CommissionTypes.All.Contains(type))
            errors["commissionType"] = ["نوع پورسانت نامعتبر است."];
        var baseKey = string.IsNullOrWhiteSpace(commissionBase) ? CommissionBases.CaseTotal : commissionBase.Trim();
        if (!CommissionBases.All.Contains(baseKey))
            errors["commissionBase"] = ["مبنای پورسانت نامعتبر است."];
        if (type == CommissionTypes.Percent && percent is not (> 0 and <= 100))
            errors["commissionPercent"] = ["درصد باید بین ۱ تا ۱۰۰ باشد."];
        if (type == CommissionTypes.FixedPerCase && fixedRials is not (> 0 and <= 100_000_000_000))
            errors["commissionFixedRials"] = ["مبلغ ثابت نامعتبر است."];
        if (errors.Count > 0) return false;
        terms = new Commission.Terms(
            type,
            type == CommissionTypes.Percent ? percent : null,
            type == CommissionTypes.FixedPerCase ? fixedRials : null,
            baseKey);
        return true;
    }
}
