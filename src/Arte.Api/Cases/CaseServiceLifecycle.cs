using System.Text.Json;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Cancel / restore of a <see cref="CaseService"/> and the two-way link with <see cref="Case.RequestedServices"/> (doc 45).
/// The customer's requested list and the case's services are one list: removing on either side removes on both,
/// and every removal is a visible <see cref="CaseEvent"/> on the case timeline.
/// </summary>
public static class CaseServiceLifecycle
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What happens to non-labor items linked to a cancelled service.</summary>
    public static class ItemsActions
    {
        /// <summary>Keep the rows on the invoice, unlinked from the service (default: a fitted part may still be paid for).</summary>
        public const string Detach = "detach";
        /// <summary>Soft-delete the rows from the invoice.</summary>
        public const string Remove = "remove";

        public static bool IsValid(string? v) => v is null or Detach or Remove;
    }

    public const string RemovedFromRequestReason = "حذف از درخواست مشتری";

    /// <summary>Returns a Persian error (409) when the service cannot be cancelled, otherwise null.</summary>
    public static async Task<string?> CannotCancelAsync(ArteDbContext db, CaseService svc, CancellationToken ct)
    {
        if (svc.Status == CaseServiceStatuses.Cancelled) return null;
        if (await db.CaseServiceWageGrants.AnyAsync(g => g.CaseServiceId == svc.Id, ct))
            return $"دستمزد خدمت «{svc.Title}» در تحویل ثبت شده و قابل لغو نیست.";
        return null;
    }

    /// <summary>
    /// Cancels <paramref name="svc"/> in the caller's transaction: labor lines of the service leave the invoice,
    /// other linked items follow <paramref name="itemsAction"/>, the title leaves the customer's requested list,
    /// and the service + case timelines record it. Call <see cref="CannotCancelAsync"/> first.
    /// </summary>
    public static async Task CancelAsync(ArteDbContext db, Case c, CaseService svc, string reason, string? itemsAction,
        string source, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (svc.Status == CaseServiceStatuses.Cancelled) return;
        var from = svc.Status;
        svc.Status = CaseServiceStatuses.Cancelled;
        svc.UpdatedAt = now;
        CaseServiceEndpoints.AddServiceEvent(db, c, svc, CaseServiceEventTypes.Cancelled, actor, now,
            new { From = from, To = svc.Status, Reason = reason, Source = source });

        var action = itemsAction ?? ItemsActions.Detach;
        var linked = await db.CaseItems.Where(i => i.CaseServiceId == svc.Id && i.CaseId == c.Id).ToListAsync(ct);
        var removed = 0;
        var detached = 0;
        foreach (var item in linked)
        {
            if (item.Kind == ItemKinds.Labor || action == ItemsActions.Remove)
            {
                item.DeletedAt = now;
                item.DeletedBy = actor;
                item.UpdatedAt = now;
                await DamageEndpoints.SoftDeleteCompensationLossAsync(db, item.CompensationShopLossId, actor, now, ct);
                removed++;
                AddCaseEvent(db, c, CaseEventTypes.ItemRemoved, actor, now,
                    new { item.Id, item.Title, item.Kind, Source = "service_cancelled" });
            }
            else
            {
                item.CaseServiceId = null;
                item.UpdatedAt = now;
                detached++;
                AddCaseEvent(db, c, CaseEventTypes.ItemUpdated, actor, now,
                    new { item.Id, item.Title, Detached = svc.Title, Source = "service_cancelled" });
            }
        }

        if (c.RequestedServices.Contains(svc.Title, StringComparer.Ordinal))
            c.RequestedServices = c.RequestedServices.Where(t => !string.Equals(t, svc.Title, StringComparison.Ordinal)).ToArray();

        AddCaseEvent(db, c, CaseEventTypes.ServiceRemoved, actor, now,
            new { Title = svc.Title, Reason = reason, Source = source, ItemsRemoved = removed, ItemsDetached = detached });
    }

    /// <summary>Brings a cancelled service back as «registered», re-adds its title to the requested list and its price line.</summary>
    public static async Task RestoreAsync(ArteDbContext db, Case c, CaseService svc, string source, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (svc.Status != CaseServiceStatuses.Cancelled) return;
        svc.Status = CaseServiceStatuses.Registered;
        svc.UpdatedAt = now;
        CaseServiceEndpoints.AddServiceEvent(db, c, svc, CaseServiceEventTypes.StatusChanged, actor, now,
            new { From = CaseServiceStatuses.Cancelled, To = svc.Status, Source = source });
        AddRequestedTitle(c, svc.Title);
        if (svc.AgreedPriceRials is > 0)
            await CaseServiceInvoiceSync.SyncPrimaryLaborAsync(db, c, svc, actor, now, ct);
        AddCaseEvent(db, c, CaseEventTypes.ServiceRestored, actor, now, new { Title = svc.Title, Source = source });
    }

    /// <summary>Keeps the customer's requested list in step with a service added on the case.</summary>
    public static void AddRequestedTitle(Case c, string title)
    {
        if (c.RequestedServices.Contains(title, StringComparer.Ordinal)) return;
        // Same limits as the intake form (20 titles × 60 chars), so a later edit of the request still validates.
        if (title.Length > 60 || c.RequestedServices.Length >= 20) return;
        c.RequestedServices = [.. c.RequestedServices, title];
    }

    internal static void AddCaseEvent(ArteDbContext db, Case c, string type, Guid actor, DateTimeOffset at, object data) =>
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = type, ActorUserId = actor, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, Json),
        });
}
