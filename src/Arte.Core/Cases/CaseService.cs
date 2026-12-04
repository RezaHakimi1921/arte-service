using System.Text.Json;
using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Cases;

/// <summary>
/// Lifecycle of one service line inside a case (doc 39 / ARTE-21).
/// Case-level workflow stage stays on <see cref="Case"/>; delivery requires every non-cancelled service approved.
/// </summary>
public static class CaseServiceStatuses
{
    public const string Registered = "registered";
    public const string Ready = "ready";
    public const string InProgress = "in_progress";
    public const string AwaitingReview = "awaiting_review";
    public const string Approved = "approved";
    public const string WaitingPart = "waiting_part";
    public const string WaitingCustomer = "waiting_customer";
    public const string Paused = "paused";
    public const string ReturnedForFix = "returned_for_fix";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Registered, Ready, InProgress, AwaitingReview, Approved,
        WaitingPart, WaitingCustomer, Paused, ReturnedForFix, Cancelled,
    };

    /// <summary>Services that still block case delivery.</summary>
    public static bool BlocksDelivery(string status) =>
        status != Approved && status != Cancelled;
}

public static class CaseServiceEventTypes
{
    public const string Created = "case_service.created";
    public const string Updated = "case_service.updated";
    public const string StatusChanged = "case_service.status_changed";
    public const string Assigned = "case_service.assigned";
    public const string Unassigned = "case_service.unassigned";
    public const string PerformerRecorded = "case_service.performer_recorded";
    public const string PerformerVoided = "case_service.performer_voided";
    public const string WageGranted = "case_service.wage_granted";
    public const string Cancelled = "case_service.cancelled";
}

/// <summary>
/// One independent service on a case. Title/price are snapshots — catalog edits must not rewrite history.
/// Assignments (who may work) and performers (who actually did the work) are separate tables.
/// </summary>
public sealed class CaseService : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    /// <summary>Display title snapshot (usually from intake RequestedServices / catalog TitleFa).</summary>
    public required string Title { get; set; }
    /// <summary>
    /// Stable platform catalog key (<see cref="Arte.Core.Tenancy.ServiceCatalog"/>), when known.
    /// Pay agreements for a performer×work-type use this — never the free-text title. Null = membership default pay.
    /// </summary>
    public string? CatalogKey { get; set; }
    /// <summary>
    /// Snapshot of the service-line workflow template key at create time
    /// (<see cref="Arte.Core.Workflows.ServiceWorkflowTemplates"/>). Null on legacy rows — transition graph stays the
    /// shared minimal flow; never rewritten by migration. Never the case-level motorcycle template.
    /// </summary>
    public string? WorkflowTemplateKey { get; set; }
    public string? Description { get; set; }
    /// <summary>Agreed customer price for this service line (rials); null until set.</summary>
    public long? AgreedPriceRials { get; set; }
    public string Status { get; set; } = CaseServiceStatuses.Registered;
    /// <summary>0–100 progress hint for the management card.</summary>
    public short ProgressPercent { get; set; }
    public int SortOrder { get; set; }
    public bool ChecklistEnabled { get; set; }
    public JsonDocument? Checklist { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Version { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}

/// <summary>Active or historical assignment of a membership to a case service. Unassign soft-closes the row.</summary>
public sealed class CaseServiceAssignment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseServiceId { get; set; }
    public Guid MembershipId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid AssignedBy { get; set; }
    public DateTimeOffset? UnassignedAt { get; set; }
    public Guid? UnassignedBy { get; set; }

    public bool IsActive => UnassignedAt is null;
}

/// <summary>
/// Actual performer of work on a service — never inferred from Case.AssigneeId or from assignment alone (ARTE-21).
/// Void keeps the row for audit; does not hard-delete.
/// </summary>
public sealed class CaseServicePerformer : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseServiceId { get; set; }
    public Guid MembershipId { get; set; }
    /// <summary>Optional note of what was done.</summary>
    public string? WorkNote { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>Commission base (rials) the wage was computed on, snapshot at record time.</summary>
    public long WageBaseRials { get; set; }
    /// <summary>
    /// Wage this performer is expected to earn on this service, snapshot at record time from the membership's commission
    /// settings. The sum over active performers never exceeds <see cref="CaseService.AgreedPriceRials"/>.
    /// </summary>
    public long ExpectedWageRials { get; set; }
    public string CommissionType { get; set; } = "none";
    public decimal? CommissionPercent { get; set; }
    public long? CommissionFixedRials { get; set; }
    public string CommissionBase { get; set; } = "case_total";

    public bool IsActive => VoidedAt is null;
}

/// <summary>
/// Wage earned for one performer on one service, written once at the first delivery after the performer was recorded
/// (unique per <see cref="CaseServicePerformerId"/>). Never rewrites <c>CaseCommissionGrant</c>. A service that already
/// has any wage grant does not receive further ordinary grants on reopen/redelivery (warranty pay is separate);
/// a brand-new customer service on a returned case still grants once for its own performers.
/// </summary>
public sealed class CaseServiceWageGrant : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public Guid CaseServiceId { get; set; }
    public Guid CaseServicePerformerId { get; set; }
    public Guid MembershipId { get; set; }
    public long BaseRials { get; set; }
    public long CommissionRials { get; set; }
    public required string CommissionType { get; set; }
    public decimal? CommissionPercent { get; set; }
    public long? CommissionFixedRials { get; set; }
    public required string CommissionBase { get; set; }
    public DateTimeOffset GrantedAt { get; set; }
}

/// <summary>Append-only history for one case service.</summary>
public sealed class CaseServiceEvent : ITenantOwned
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseServiceId { get; set; }
    public Guid CaseId { get; set; }
    public required string Type { get; set; }
    public Guid? ActorUserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public JsonDocument? Data { get; set; }
}
