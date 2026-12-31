using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Who may see / change the services of a case (ARTE-21).
/// - Case coordinator (<see cref="Case.AssigneeId"/>) and supervisors (cases.create / cases.assign) manage and review every service.
/// - cases.view_all alone (e.g. an apprentice) may list cases but does <em>not</em> unlock full service detail, prices or checklists.
/// - A simple technician sees case essentials plus a title/status/order summary of other services; full detail only for
///   services they are actively assigned to, and they may change only those.
/// </summary>
public static class CaseServiceAccess
{
    /// <summary>Permission-only: cases.create or cases.assign (a supervisor / manager).</summary>
    public static bool CanManageServices(Membership m) =>
        m.Has(Permissions.CasesCreate) || m.Has(Permissions.CasesAssign);

    public static bool IsCaseCoordinator(Membership m, Case c) => c.AssigneeId == m.Id;

    /// <summary>Write access to every service of the case: supervisor permission or the case coordinator.</summary>
    public static bool CanManageOnCase(Membership m, Case c) => CanManageServices(m) || IsCaseCoordinator(m, c);

    /// <summary>Adds a service: only the coordinator or cases.create / cases.assign — never any technician who merely sees the case.</summary>
    public static bool CanAddService(Membership m, Case c) => CanManageOnCase(m, c);

    /// <summary>
    /// Full case command-centre (timeline, survey follow-up, notes surface): manager, senior (create/assign), or the case coordinator.
    /// cases.view_all alone is not enough.
    /// </summary>
    public static bool CanSeeFullCaseDetail(Membership m, Case c) => CanManageOnCase(m, c);

    /// <summary>
    /// Payments, balances, receipt counts: coordinator, payment clerks, or supervisors who manage the case.
    /// A service-assigned technician without those rights keeps the minimal billing stub.
    /// </summary>
    public static bool CanSeeCaseMoney(Membership m, Case c) =>
        CanManageOnCase(m, c) || m.Has(Permissions.PaymentsRecord);

    /// <summary>Payment receipts and other sensitive attachments — same gate as case money.</summary>
    public static bool CanAccessSensitiveAttachment(Membership m, Case c) => CanSeeCaseMoney(m, c);

    /// <summary>Full (non-summary) detail of every service of the case — never from cases.view_all alone.</summary>
    public static bool CanSeeAllServicesInFull(Membership m, Case c) => CanManageOnCase(m, c);

    /// <summary>Full detail of this one service.</summary>
    public static bool CanSeeService(Membership m, Case c, bool hasActiveAssignmentOnThisService) =>
        CanSeeAllServicesInFull(m, c) || hasActiveAssignmentOnThisService;

    public static bool CanWorkOnService(Membership m, Case c, bool hasActiveAssignmentOnThisService) =>
        m.Has(Permissions.CasesWork) && (CanManageOnCase(m, c) || hasActiveAssignmentOnThisService);

    /// <summary>Agreed customer price is part of the full detail (the assigned technician may edit it).</summary>
    public static bool CanSeeServicePrice(Membership m, Case c, bool hasActiveAssignmentOnThisService) =>
        !m.IsApprentice && CanSeeService(m, c, hasActiveAssignmentOnThisService);

    /// <summary>Expected wage of every performer: managers only. A performer always sees their own.</summary>
    public static bool CanSeeAllWages(Membership m) =>
        CanManageServices(m) || m.Has(Permissions.ReportsView);

    public static bool IsSensitiveAttachmentPurpose(string purpose) =>
        purpose is AttachmentPurposes.Receipt or AttachmentPurposes.CustomerReceipt;

    public static IQueryable<Case> ApplyCaseListVisibility(IQueryable<Case> cases, ArteDbContext db, Membership m, bool? mine)
    {
        if (CaseAccess.CanSeeAll(m) && mine != true) return cases;
        // «مال من»: مسئول پرونده یا حداقل یک سپردن فعال روی خدمت (نه فقط AssigneeId).
        var mentor = m.IsApprentice ? m.MentorId : null;
        return cases.Where(c => c.AssigneeId == m.Id
            || (mentor != null && mine != true && c.AssigneeId == mentor)
            || db.CaseServiceAssignments.Any(a => a.MembershipId == m.Id && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == c.Id && s.DeletedAt == null)));
    }

    public static Task<bool> CanSeeCaseAsync(ArteDbContext db, Membership m, Case c, CancellationToken ct) =>
        CaseAccess.CanSee(m, c)
            ? Task.FromResult(true)
            : HasAnyActiveAssignmentOnCaseAsync(db, m.Id, c.Id, ct);

    public static Task<bool> HasActiveAssignmentOnServiceAsync(ArteDbContext db, Guid membershipId, Guid caseServiceId, CancellationToken ct) =>
        db.CaseServiceAssignments.AsNoTracking()
            .AnyAsync(a => a.CaseServiceId == caseServiceId && a.MembershipId == membershipId && a.UnassignedAt == null, ct);

    public static Task<bool> HasAnyActiveAssignmentOnCaseAsync(ArteDbContext db, Guid membershipId, Guid caseId, CancellationToken ct) =>
        db.CaseServiceAssignments.AsNoTracking()
            .AnyAsync(a => a.MembershipId == membershipId && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == caseId && s.DeletedAt == null), ct);

    /// <summary>Services of this case the member holds an active assignment on.</summary>
    public static async Task<HashSet<Guid>> AssignedServiceIdsOnCaseAsync(ArteDbContext db, Membership m, Case c, CancellationToken ct)
    {
        var mine = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => a.MembershipId == m.Id && a.UnassignedAt == null
                && db.CaseServices.Any(s => s.Id == a.CaseServiceId && s.CaseId == c.Id && s.DeletedAt == null))
            .Select(a => a.CaseServiceId)
            .ToListAsync(ct);
        return mine.ToHashSet();
    }

    /// <summary>Open cases where the member is assignee or holds an active service assignment.</summary>
    public static async Task<HashSet<Guid>> ActiveAssignedCaseIdsAsync(ArteDbContext db, Guid membershipId, CancellationToken ct)
    {
        var ids = await (
            from a in db.CaseServiceAssignments.AsNoTracking()
            where a.MembershipId == membershipId && a.UnassignedAt == null
            join s in db.CaseServices.AsNoTracking() on a.CaseServiceId equals s.Id
            where s.DeletedAt == null
            select s.CaseId).Distinct().ToListAsync(ct);
        return ids.ToHashSet();
    }
}
