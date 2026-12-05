using System.Text.Json;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Keeps one primary labor <see cref="CaseItem"/> in sync with <see cref="CaseService.AgreedPriceRials"/>
/// so the customer invoice / tracking link (CaseMoney) shows the price entered on the service (ARTE-22 / doc 40).
/// Sale SSOT remains CaseItems — AgreedPrice is not added a second time beside the labor line.
/// </summary>
public static class CaseServiceInvoiceSync
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Primary labor row for a service: linked labor whose title matches the service, else the oldest labor line.
    /// </summary>
    public static CaseItem? FindPrimaryLabor(IEnumerable<CaseItem> linkedItems, CaseService svc)
    {
        var labors = linkedItems
            .Where(i => i.DeletedAt == null && i.Kind == ItemKinds.Labor && i.CaseServiceId == svc.Id)
            .OrderBy(i => i.AddedAt)
            .ToList();
        if (labors.Count == 0) return null;
        return labors.FirstOrDefault(i => string.Equals(i.Title, svc.Title, StringComparison.Ordinal))
               ?? labors[0];
    }

    /// <summary>
    /// Create/update/soft-delete the primary labor line to match <paramref name="svc"/>.AgreedPriceRials.
    /// Call inside the same transaction as the service price change. Returns the labor row (or null if cleared).
    /// </summary>
    public static async Task<CaseItem?> SyncPrimaryLaborAsync(
        ArteDbContext db, Case c, CaseService svc, Guid actorUserId, DateTimeOffset now, CancellationToken ct)
    {
        var linked = await db.CaseItems
            .Where(i => i.CaseServiceId == svc.Id && i.CaseId == c.Id)
            .ToListAsync(ct);
        var primary = FindPrimaryLabor(linked, svc);
        var price = svc.AgreedPriceRials;

        if (price is null or <= 0)
        {
            if (primary is null) return null;
            primary.DeletedAt = now;
            primary.DeletedBy = actorUserId;
            primary.UpdatedAt = now;
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = c.TenantId, CaseId = c.Id, Type = CaseEventTypes.ItemRemoved,
                ActorUserId = actorUserId, OccurredAt = now,
                Data = JsonSerializer.SerializeToDocument(new { primary.Id, primary.Title, primary.Kind, Source = "service_price_sync" }, Json),
            });
            return null;
        }

        if (primary is null)
        {
            primary = new CaseItem
            {
                TenantId = c.TenantId,
                CaseId = c.Id,
                CaseServiceId = svc.Id,
                Kind = ItemKinds.Labor,
                Title = svc.Title,
                Quantity = 1,
                UnitPriceRials = price.Value,
                Supplier = Suppliers.Shop,
                Status = ItemStatuses.Used,
                PerformedBy = c.AssigneeId,
                AddedBy = actorUserId,
                AddedAt = now,
                UpdatedAt = now,
            };
            db.CaseItems.Add(primary);
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = c.TenantId, CaseId = c.Id, Type = CaseEventTypes.ItemAdded,
                ActorUserId = actorUserId, OccurredAt = now,
                Data = JsonSerializer.SerializeToDocument(new
                {
                    primary.Kind, primary.Title, primary.Quantity, primary.Supplier, primary.Status,
                    primary.CaseServiceId, Total = primary.LineTotalRials, Source = "service_price_sync",
                }, Json),
            });
            return primary;
        }

        var changed = primary.UnitPriceRials != price.Value
                      || !string.Equals(primary.Title, svc.Title, StringComparison.Ordinal)
                      || primary.Quantity != 1
                      || primary.Status != ItemStatuses.Used;
        if (!changed) return primary;

        primary.UnitPriceRials = price.Value;
        primary.Title = svc.Title;
        primary.Quantity = 1;
        primary.Status = ItemStatuses.Used;
        primary.Supplier = Suppliers.Shop;
        primary.UpdatedAt = now;
        if (primary.DeletedAt is not null)
        {
            primary.DeletedAt = null;
            primary.DeletedBy = null;
        }
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = CaseEventTypes.ItemUpdated,
            ActorUserId = actorUserId, OccurredAt = now,
            Data = JsonSerializer.SerializeToDocument(new
            {
                primary.Title, primary.Quantity, primary.Status, primary.Supplier,
                primary.CaseServiceId, Total = primary.LineTotalRials, Source = "service_price_sync",
            }, Json),
        });
        return primary;
    }

    /// <summary>Cap preview as if primary labor already matched <paramref name="agreedPriceRials"/>.</summary>
    public static long CapPreviewRials(CaseService svc, IReadOnlyList<CaseItem> linkedSnapshot, long? agreedPriceRials)
    {
        var primary = FindPrimaryLabor(linkedSnapshot, svc);
        var others = linkedSnapshot
            .Where(i => i.DeletedAt == null && (primary is null || i.Id != primary.Id))
            .ToList();
        if (agreedPriceRials is > 0)
        {
            others.Add(new CaseItem
            {
                Kind = ItemKinds.Labor,
                Title = svc.Title,
                Quantity = 1,
                UnitPriceRials = agreedPriceRials.Value,
                Status = ItemStatuses.Used,
                Supplier = Suppliers.Shop,
                CaseServiceId = svc.Id,
            });
        }
        return CaseServiceWages.CapRials(new CaseService { Title = svc.Title, AgreedPriceRials = agreedPriceRials }, others);
    }
}
