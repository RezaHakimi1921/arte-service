using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Arte.Api.Cases;

public static class CaseServiceSync
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Creates <see cref="CaseService"/> rows for intake titles that do not already exist on the case (ordinal title match).
    /// When the title equals a <c>ServiceCatalog.TitleFa</c>, the stable catalog key is stored; otherwise CatalogKey stays null.
    /// </summary>
    public static async Task EnsureFromRequestedServicesAsync(
        ArteDbContext db, Case c, string[] titles, Guid userId, Arte.Core.Common.IClock clock, CancellationToken ct)
    {
        if (titles is not { Length: > 0 }) return;
        var now = clock.UtcNow;
        var rows = await db.CaseServices
            .Where(s => s.CaseId == c.Id && s.DeletedAt == null)
            .ToListAsync(ct);
        var have = new HashSet<string>(rows.Where(s => s.Status != CaseServiceStatuses.Cancelled).Select(s => s.Title), StringComparer.Ordinal);
        // A title put back on the request brings its cancelled service back instead of a duplicate row (doc 45).
        foreach (var raw in titles)
        {
            var title = raw.Trim();
            if (title.Length == 0 || have.Contains(title)) continue;
            var cancelled = rows.Where(s => s.Title == title && s.Status == CaseServiceStatuses.Cancelled)
                .OrderByDescending(s => s.UpdatedAt).FirstOrDefault();
            if (cancelled is null) continue;
            await CaseServiceLifecycle.RestoreAsync(db, c, cancelled, "requested_services", userId, now, ct);
            have.Add(title);
        }
        var sortBase = await db.CaseServices.Where(s => s.CaseId == c.Id).Select(s => (int?)s.SortOrder).MaxAsync(ct) ?? -1;
        foreach (var raw in titles)
        {
            var title = raw.Trim();
            if (title.Length == 0 || have.Contains(title)) continue;
            have.Add(title);
            sortBase++;
            var catalogKey = CaseServicePay.TryResolveCatalogKeyFromTitle(title);
            var svc = new CaseService
            {
                TenantId = c.TenantId,
                CaseId = c.Id,
                Title = title,
                CatalogKey = catalogKey,
                WorkflowTemplateKey = ServiceWorkflowTemplates.ResolveForCatalogKey(catalogKey),
                Status = CaseServiceStatuses.Registered,
                SortOrder = sortBase,
                CreatedAt = now,
                CreatedBy = userId,
                UpdatedAt = now,
            };
            db.CaseServices.Add(svc);
            db.CaseServiceEvents.Add(new CaseServiceEvent
            {
                TenantId = c.TenantId,
                CaseServiceId = svc.Id,
                CaseId = c.Id,
                Type = CaseServiceEventTypes.Created,
                ActorUserId = userId,
                OccurredAt = now,
                Data = JsonSerializer.SerializeToDocument(new { svc.Title, svc.CatalogKey, Source = "requested_services" }, JsonOptions),
            });
        }
    }
}
