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

    /// <summary>True when the case has at least one (non-deleted) service: wages are then per service, not case-level.</summary>
    public static Task<bool> CaseHasServicesAsync(ArteDbContext db, Guid caseId, CancellationToken ct) =>
        db.CaseServices.AsNoTracking().AnyAsync(s => s.CaseId == caseId, ct);

    /// <summary>
    /// Creates one <see cref="CaseServiceWageGrant"/> for every active (not voided) performer on a non-cancelled service
    /// that has none yet. Idempotent: reopen alone adds nothing. Services that already have any wage grant never get
    /// another ordinary grant on redelivery (warranty rework uses manual warranty pay). A brand-new customer service on
    /// a returned case still grants once for its own performers. Historical case-level grants are never touched.
    /// </summary>
    public static async Task GrantAtDeliveryAsync(ArteDbContext db, Case c, Guid actorUserId, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await (
            from p in db.CaseServicePerformers.AsNoTracking()
            join s in db.CaseServices.AsNoTracking() on p.CaseServiceId equals s.Id
            where s.CaseId == c.Id && s.Status != CaseServiceStatuses.Cancelled && p.VoidedAt == null
            select new { Performer = p, Service = s }).ToListAsync(ct);
        if (rows.Count == 0) return;

        var ids = rows.Select(r => r.Performer.Id).ToList();
        var serviceIds = rows.Select(r => r.Service.Id).Distinct().ToList();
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

        foreach (var r in rows.Where(r => !alreadyPerformers.Contains(r.Performer.Id) && !servicesAlreadyPaid.Contains(r.Service.Id)))
        {
            var p = r.Performer;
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
