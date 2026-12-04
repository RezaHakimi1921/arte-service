using Arte.Core.Cases;
using Arte.Core.Tenancy;

namespace Arte.Core.Workflows;

/// <summary>
/// Service-line workflow templates (ARTE-22 / doc 39 §5.3). Separate from case-level
/// <see cref="WorkflowTemplates"/> — never assign <see cref="WorkflowTemplates.MotorcycleRepair"/> to a CaseService.
/// <para>
/// Honest scope: until <c>docs/40-*.md</c> (approved product text for per-type graphs) is in the repository,
/// every known catalog key maps to the same shared template. That is <em>not</em> “distinct workflows per service type”.
/// </para>
/// </summary>
public static class ServiceWorkflowTemplates
{
    /// <summary>Shared minimal execution flow from doc 39 §5.3 (matches <see cref="CaseServiceStatuses"/>).</summary>
    public const string ServiceExecution = "service_execution";

    public static readonly IReadOnlySet<string> Available = new HashSet<string>(StringComparer.Ordinal)
    {
        ServiceExecution,
    };

    /// <summary>
    /// Resolve the service workflow template from a stable catalog key.
    /// Free-text / unknown keys return null — caller keeps the same shared edges without inventing a template name.
    /// Never returns the case-level motorcycle template. Currently always <see cref="ServiceExecution"/> for known keys.
    /// </summary>
    public static string? ResolveForCatalogKey(string? catalogKey)
    {
        if (string.IsNullOrWhiteSpace(catalogKey)) return null;
        if (!ServiceCatalog.ByKey.ContainsKey(catalogKey)) return null;
        // Distinct per-domain templates require docs/40 in-repo; do not invent stage lists here.
        return ServiceExecution;
    }

    /// <summary>Whether the status edge is allowed on the template (null/legacy uses the same shared graph).</summary>
    public static bool AllowsStatusEdge(string? templateKey, string from, string to)
    {
        if (from == to) return true;
        // Unknown future templates: refuse rather than invent edges.
        if (templateKey is not null && !Available.Contains(templateKey)) return false;
        return SharedExecutionAllows(from, to);
    }

    /// <summary>
    /// Doc 39 §5.3 edges used by <see cref="ServiceExecution"/> and by legacy rows with null template key.
    /// Permission (supervisor vs worker) is enforced by the caller — this only answers the graph.
    /// </summary>
    public static bool SharedExecutionAllows(string from, string to)
    {
        if (from == to) return true;

        if (to == CaseServiceStatuses.Cancelled) return true;
        if (to == CaseServiceStatuses.Approved) return from == CaseServiceStatuses.AwaitingReview;
        if (to == CaseServiceStatuses.ReturnedForFix) return from == CaseServiceStatuses.Approved;

        if (from == CaseServiceStatuses.ReturnedForFix && to == CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.Registered && to is CaseServiceStatuses.Ready or CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.Ready && to == CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.InProgress && to == CaseServiceStatuses.AwaitingReview) return true;
        if (WorkerTargets.Contains(to) && from is CaseServiceStatuses.InProgress or CaseServiceStatuses.Ready
            or CaseServiceStatuses.Registered or CaseServiceStatuses.WaitingPart or CaseServiceStatuses.WaitingCustomer
            or CaseServiceStatuses.Paused)
            return true;

        return false;
    }

    private static readonly HashSet<string> WorkerTargets = new(StringComparer.Ordinal)
    {
        CaseServiceStatuses.Ready, CaseServiceStatuses.InProgress, CaseServiceStatuses.AwaitingReview,
        CaseServiceStatuses.WaitingPart, CaseServiceStatuses.WaitingCustomer, CaseServiceStatuses.Paused,
    };
}
