using Arte.Core.Cases;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;

namespace Arte.Tests;

public sealed class ServiceWorkflowTemplateTests
{
    [Fact]
    public void Catalog_services_resolve_to_service_execution_never_motorcycle_repair()
    {
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("oil.engine"));
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("car.body_work"));
        Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey("moto.engine"));
        Assert.NotEqual(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.ResolveForCatalogKey("oil.engine"));
        Assert.NotEqual(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.ResolveForCatalogKey("moto.engine"));
        Assert.Null(ServiceWorkflowTemplates.ResolveForCatalogKey(null));
        Assert.Null(ServiceWorkflowTemplates.ResolveForCatalogKey("not.a.key"));
        Assert.DoesNotContain(WorkflowTemplates.MotorcycleRepair, ServiceWorkflowTemplates.Available);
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
        // Legacy null template still uses the shared graph, not motorcycle case stages.
        Assert.True(ServiceWorkflowTemplates.AllowsStatusEdge(null,
            CaseServiceStatuses.InProgress, CaseServiceStatuses.AwaitingReview));
        Assert.False(ServiceWorkflowTemplates.AllowsStatusEdge("unknown_future_template",
            CaseServiceStatuses.Registered, CaseServiceStatuses.InProgress));
    }

    [Fact]
    public void Every_non_experimental_catalog_key_has_a_resolvable_template()
    {
        foreach (var s in ServiceCatalog.Services.Where(s => !ServiceCatalog.DomainByKey[s.DomainKey].Experimental))
        {
            Assert.Equal(ServiceWorkflowTemplates.ServiceExecution, ServiceWorkflowTemplates.ResolveForCatalogKey(s.Key));
        }
    }
}
