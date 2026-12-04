using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

public static class CaseServiceAccess
{
    public static bool CanManageServices(Membership m) =>
        m.Has(Permissions.CasesViewAll) || m.Has(Permissions.CasesCreate);

    public static bool IsCaseCoordinator(Membership m, Case c) => c.AssigneeId == m.Id;

    public static bool CanSeeService(Membership m, Case c, bool hasActiveAssignmentOnThisService) =>
        CanManageServices(m) || IsCaseCoordinator(m, c) || hasActiveAssignmentOnThisService;

    public static bool CanWorkOnService(Membership m, Case c, bool hasActiveAssignmentOnThisService) =>
        m.Has(Permissions.CasesWork) && CanSeeService(m, c, hasActiveAssignmentOnThisService);

    public static bool CanSeeServicePrice(Membership m) =>
        CanManageServices(m) || m.Has(Permissions.ReportsView);

    public static IQueryable<Case> ApplyCaseListVisibility(IQueryable<Case> cases, ArteDbContext db, Membership m, bool? mine)
    {
        if (CaseAccess.CanSeeAll(m) && mine != true) return cases;
        if (mine == true) return cases.Where(c => c.AssigneeId == m.Id);
        return cases.Where(c => c.AssigneeId == m.Id
            || db.CaseServiceAssignments.Any(a => a.MembershipId == m.Id && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == c.Id && s.DeletedAt == null)));
    }

    public static Task<bool> CanSeeCaseAsync(ArteDbContext db, Membership m, Case c, CancellationToken ct) =>
        CaseAccess.CanSeeAll(m) || c.AssigneeId == m.Id
            ? Task.FromResult(true)
            : HasAnyActiveAssignmentOnCaseAsync(db, m.Id, c.Id, ct);

    public static Task<bool> HasActiveAssignmentOnServiceAsync(ArteDbContext db, Guid membershipId, Guid caseServiceId, CancellationToken ct) =>
        db.CaseServiceAssignments.AsNoTracking()
            .AnyAsync(a => a.CaseServiceId == caseServiceId && a.MembershipId == membershipId && a.UnassignedAt == null, ct);

    public static Task<bool> HasAnyActiveAssignmentOnCaseAsync(ArteDbContext db, Guid membershipId, Guid caseId, CancellationToken ct) =>
        db.CaseServiceAssignments.AsNoTracking()
            .AnyAsync(a => a.MembershipId == membershipId && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == caseId && s.DeletedAt == null), ct);

    public static async Task<HashSet<Guid>> VisibleServiceIdsOnCaseAsync(ArteDbContext db, Membership m, Case c, CancellationToken ct)
    {
        if (CanManageServices(m) || IsCaseCoordinator(m, c))
        {
            var all = await db.CaseServices.AsNoTracking()
                .Where(s => s.CaseId == c.Id)
                .Select(s => s.Id)
                .ToListAsync(ct);
            return all.ToHashSet();
        }

        var mine = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => a.MembershipId == m.Id && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == c.Id && s.DeletedAt == null))
            .Select(a => a.CaseServiceId)
            .ToListAsync(ct);
        return mine.ToHashSet();
    }
}