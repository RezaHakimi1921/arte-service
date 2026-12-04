using Arte.Core.Cases;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;

namespace Arte.Tests;

/// <summary>
/// ARTE-22 part 1: catalog keys snapshot to a shared service-line template.
/// Distinct per-domain graphs are NOT approved in-repo (docs/40 missing); do not assert uniqueness by type.
/// </summary>
public sealed class ServiceWorkflowTemplateTests
{
    [Fact]
    public void Known_catalog_keys_share_service_execution_never_motorcycle_repair()
    {
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("oil.engine"));
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("car.body_work"));
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("moto.engine"));
        Assert.Equal(
            ServiceWorkflowTemplates.ResolveForCatalogKey("oil.engine"),
            ServiceWorkflowTemplates.ResolveForCatalogKey("car.body_work"));
        Assert.NotEqual(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.ResolveForCatalogKey("oil.engine"));
        Assert.NotEqual(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.ResolveForCatalogKey("moto.engine"));
        Assert.Null(ServiceWorkflowTemplates.ResolveForCatalogKey(null));
        Assert.Null(ServiceWorkflowTemplates.ResolveForCatalogKey("not.a.key"));
        Assert.DoesNotContain(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.Available);
        Assert.Single(ServiceWorkflowTemplates.Available);
    }

    [Fact]
    public void Shared_execution_rejects_invalid_edges()
    {
        Assert.True(ServiceWorkflowTemplates.AllowsStatusEdge(ServiceWorkflowTemplates.ServiceExecution,
            CaseServiceStatuses.Registered, CaseServiceStatuses.InProgress));
        Assert.False(ServiceWorkflowTemplates.AllowsStatusEdge(ServiceWorkflowTemplates.ServiceExecution,
            CaseServiceStatuses.Registered, CaseServiceStatuses.Approved));
        Assert.False(ServiceWorkflowTemplates.AllowsStatusEdge(ServiceWorkflowTemplates.ServiceExecution,
            CaseServiceStatuses.Approved, CaseServiceStatuses.InProgress));
        Assert.True(ServiceWorkflowTemplates.AllowsStatusEdge(null,
            CaseServiceStatuses.InProgress, CaseServiceStatuses.AwaitingReview));
        Assert.False(ServiceWorkflowTemplates.AllowsStatusEdge("unknown_future_template",
            CaseServiceStatuses.Registered, CaseServiceStatuses.InProgress));
    }

    [Fact]
    public void Catalog_mapping_table_is_shared_service_execution_only()
    {
        // Documents the current approved mapping: one shared template for every known catalog key.
        // When docs/40 defines distinct graphs, replace this with per-key expectations — do not invent stages here.
        foreach (var s in ServiceCatalog.Services)
        {
            Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey(s.Key));
            Assert.True(ServiceCatalog.DomainByKey.ContainsKey(s.DomainKey));
        }
    }
}
