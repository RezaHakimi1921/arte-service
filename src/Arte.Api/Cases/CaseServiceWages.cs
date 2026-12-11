using System.Text.Json;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Per-service wages (ARTE-21): the cap (sum of active performers' expected wage ≤ the service's customer sale)
/// and the once-per-performer grant written at delivery. Wages come from each performer's own commission settings;
/// there is no equal split. Sale SSOT is linked <see cref="CaseItem"/> lines when any exist; otherwise the reference
/// <see cref="CaseService.AgreedPriceRials"/> (estimate) — never both at once (ARTE-22 / doc 40).
/// </summary>
public static class CaseServiceWages
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Ceiling for active performers on one service: billable sale of linked items when present,
    /// else agreed customer price (0 if unset). Matches <see cref="Commission.ForService"/> sale base for case_total.
    /// </summary>
    public static long CapRials(CaseService svc, IEnumerable<CaseItem>? linkedItems = null)
    {
        var linked = linkedItems?.Where(i => i.DeletedAt == null).ToList() ?? [];
        if (linked.Count > 0) return Commission.Base(linked, CommissionBases.CaseTotal);
        return svc.AgreedPriceRials ?? 0;
    }

    public static async Task<long> ActiveWageSumAsync(ArteDbContext db, Guid serviceId, Guid? exceptPerformerId, CancellationToken ct) =>
        await db.CaseServicePerformers.AsNoTracking()
            .Where(p => p.CaseServiceId == serviceId && p.VoidedAt == null && p.Id != exceptPerformerId)
            .SumAsync(p => (long?)p.ExpectedWageRials, ct) ?? 0;

    /// <summary>
    /// True when the case still has a live (non-cancelled) service: wages are then per service, not case-level.
    /// Cancelled-only cases fall back to the legacy assignee commission grant.
    /// </summary>
    public static Task<bool> CaseHasServicesAsync(ArteDbContext db, Guid caseId, CancellationToken ct) =>
        db.CaseServices.AsNoTracking().AnyAsync(s => s.CaseId == caseId && s.Status != CaseServiceStatuses.Cancelled, ct);

    /// <summary>
    /// Ensures an active performer row for <paramref name="membershipId"/> when wage budget allows.
    /// Returns the tracked row, or null when blocked by delivery grant / inactive member / wage cap.
    /// </summary>
    public static async Task<CaseServicePerformer?> EnsurePerformerAsync(
        ArteDbContext db, Case c, CaseService svc, Guid membershipId, Guid recordedBy, string? workNote,
        DateTimeOffset now, CancellationToken ct)
    {
        var existing = await db.CaseServicePerformers
            .SingleOrDefaultAsync(p => p.CaseServiceId == svc.Id && p.MembershipId == membershipId && p.VoidedAt == null, ct);
        if (existing is not null) return existing;
        if (await db.CaseServiceWageGrants.AnyAsync(g => g.CaseServiceId == svc.Id, ct))
            return null;

        var member = await db.Memberships.AsNoTracking().SingleOrDefaultAsync(x => x.Id == membershipId && x.IsActive, ct);
        if (member is null) return null;

        var items = await db.CaseItems.AsNoTracking().Where(i => i.CaseServiceId == svc.Id).ToListAsync(ct);
        var terms = await CaseServicePay.ResolveTermsAsync(db, member, svc.CatalogKey, ct);
        var pay = Commission.ForService(items, svc.AgreedPriceRials, terms);
        var allocated = await ActiveWageSumAsync(db, svc.Id, null, ct);
        var cap = CapRials(svc, items);
        if (allocated + pay.CommissionRials > cap)
            return null;

        var row = new CaseServicePerformer
        {
            TenantId = c.TenantId, CaseServiceId = svc.Id, MembershipId = membershipId,
            WorkNote = string.IsNullOrWhiteSpace(workNote) ? null : workNote.Trim(),
            RecordedAt = now, RecordedBy = recordedBy,
            WageBaseRials = pay.BaseRials, ExpectedWageRials = pay.CommissionRials,
            CommissionType = terms.Type, CommissionPercent = terms.Percent,
            CommissionFixedRials = terms.FixedRials, CommissionBase = terms.Base,
        };
        db.CaseServicePerformers.Add(row);
        svc.UpdatedAt = now;
        db.CaseServiceEvents.Add(new CaseServiceEvent
        {
            TenantId = c.TenantId, CaseServiceId = svc.Id, CaseId = c.Id,
            Type = CaseServiceEventTypes.PerformerRecorded, ActorUserId = recordedBy, OccurredAt = now,
            Data = JsonSerializer.SerializeToDocument(new { MembershipId = membershipId, WorkNote = workNote }, JsonOptions),
        });
        return row;
    }

    /// <summary>
    /// Active assignees become performers when work is underway or approved — including when a supervisor
    /// advances status for them (otherwise delivery finds no performers and staff-pay stays empty).
    /// </summary>
    public static async Task EnsureAssigneesAsPerformersAsync(
        ArteDbContext db, Case c, CaseService svc, Guid recordedBy, DateTimeOffset now, CancellationToken ct)
    {
        if (svc.Status == CaseServiceStatuses.Cancelled) return;
        var assigneeIds = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => a.CaseServiceId == svc.Id && a.UnassignedAt == null)
            .Select(a => a.MembershipId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var membershipId in assigneeIds)
            await EnsurePerformerAsync(db, c, svc, membershipId, recordedBy, workNote: null, now, ct);
    }

    /// <summary>
    /// Creates one <see cref="CaseServiceWageGrant"/> for every active (not voided) performer on a non-cancelled service
    /// that has none yet. Idempotent: reopen alone adds nothing. Services that already have any wage grant never get
    /// another ordinary grant on redelivery (warranty rework uses manual warranty pay). A brand-new customer service on
    /// a returned case still grants once for its own performers. Historical case-level grants are never touched.
    /// </summary>
    public static async Task GrantAtDeliveryAsync(ArteDbContext db, Case c, Guid actorUserId, DateTimeOffset now, CancellationToken ct)
    {
        // Safety net: if the shop advanced services without recording performers, assignees still get wages once.
        var liveServices = await db.CaseServices
            .Where(s => s.CaseId == c.Id && s.Status != CaseServiceStatuses.Cancelled)
            .ToListAsync(ct);
        foreach (var svc in liveServices)
            await EnsureAssigneesAsPerformersAsync(db, c, svc, actorUserId, now, ct);

        var liveIds = liveServices.Select(s => s.Id).ToHashSet();
        var fromDb = await db.CaseServicePerformers
            .Where(p => liveIds.Contains(p.CaseServiceId) && p.VoidedAt == null)
            .ToListAsync(ct);
        // Newly ensured rows are Added in this unit of work and not visible to a DB round-trip yet.
        var fromTracker = db.ChangeTracker.Entries<CaseServicePerformer>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .Where(p => liveIds.Contains(p.CaseServiceId) && p.VoidedAt == null)
            .ToList();
        var performers = fromDb.Concat(fromTracker).GroupBy(p => p.Id).Select(g => g.First()).ToList();
        if (performers.Count == 0) return;

        var ids = performers.Select(p => p.Id).ToList();
        var serviceIds = performers.Select(p => p.CaseServiceId).Distinct().ToList();
        var alreadyPerformers = (await db.CaseServiceWageGrants.AsNoTracking()
            .Where(g => ids.Contains(g.CaseServicePerformerId))
            .Select(g => g.CaseServicePerformerId)
            .ToListAsync(ct)).ToHashSet();
        // Any prior grant on the service blocks further ordinary wages for that service line (reopen / rework).
        var servicesAlreadyPaid = (await db.CaseServiceWageGrants.AsNoTracking()
            .Where(g => serviceIds.Contains(g.CaseServiceId))
            .Select(g => g.CaseServiceId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        foreach (var p in performers.Where(p => !alreadyPerformers.Contains(p.Id) && !servicesAlreadyPaid.Contains(p.CaseServiceId)))
        {
            db.CaseServiceWageGrants.Add(new CaseServiceWageGrant
            {
                TenantId = c.TenantId,
                CaseId = c.Id,
                CaseServiceId = p.CaseServiceId,
                CaseServicePerformerId = p.Id,
                MembershipId = p.MembershipId,
                BaseRials = p.WageBaseRials,
                CommissionRials = p.ExpectedWageRials,
                CommissionType = p.CommissionType,
                CommissionPercent = p.CommissionPercent,
                CommissionFixedRials = p.CommissionFixedRials,
                CommissionBase = p.CommissionBase,
                GrantedAt = now,
            });
            db.CaseServiceEvents.Add(new CaseServiceEvent
            {
                TenantId = c.TenantId,
                CaseServiceId = p.CaseServiceId,
                CaseId = c.Id,
                Type = CaseServiceEventTypes.WageGranted,
                ActorUserId = actorUserId,
                OccurredAt = now,
                // No amount in the event: the history is readable by everyone who sees the service.
                Data = JsonSerializer.SerializeToDocument(new { p.MembershipId }, JsonOptions),
            });
        }
    }
}
