using Arte.Api.Security;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

public static class SmsQueueEndpoints
{
    public sealed record CancelInput(Guid[]? Ids);

    public static void MapSmsQueue(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/v1/admin/sms/queue").RequirePlatformAdmin();
        admin.MapGet("/summary", SummaryAsync);
        admin.MapGet("", ListAsync);
        admin.MapPost("/cancel", CancelAsync);
    }

    private static async Task<IResult> SummaryAsync(ArteDbContext db, CancellationToken ct)
    {
        var rows = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.DeletedAt == null)
            .GroupBy(x => x.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var total = rows.Sum(r => r.Count);
        return Results.Ok(new
        {
            Total = total,
            ByStatus = rows.ToDictionary(r => r.Status, r => r.Count),
            Queued = rows.FirstOrDefault(r => r.Status == SmsOutboundStatuses.Queued)?.Count ?? 0,
            Sending = rows.FirstOrDefault(r => r.Status == SmsOutboundStatuses.Sending)?.Count ?? 0,
            Sent = rows.FirstOrDefault(r => r.Status == SmsOutboundStatuses.Sent)?.Count ?? 0,
            Failed = rows.FirstOrDefault(r => r.Status == SmsOutboundStatuses.Failed)?.Count ?? 0,
            Cancelled = rows.FirstOrDefault(r => r.Status == SmsOutboundStatuses.Cancelled)?.Count ?? 0,
        });
    }

    private static async Task<IResult> ListAsync(string? status, Guid? tenantId, ArteDbContext db, CancellationToken ct)
    {
        var q = db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (tenantId is { } tid) q = q.Where(x => x.TenantId == tid);

        var rows = await q.OrderBy(x => x.CreatedAt).Take(200)
            .Join(db.Tenants.AsNoTracking(), m => m.TenantId, t => t.Id, (m, t) => new
            {
                m.Id, m.TenantId, TenantName = t.Name, m.CaseId, m.MessageKey, m.Mobile,
                m.Status, m.Attempts, m.NextAttemptAt, m.LastError, m.CreatedAt, m.SentAt,
            }).ToListAsync(ct);

        return Results.Ok(rows.Select(m => new
        {
            m.Id, m.TenantId, m.TenantName, m.CaseId, m.MessageKey,
            MobileMasked = MaskMobile(m.Mobile),
            m.Status, m.Attempts, m.NextAttemptAt, m.LastError, m.CreatedAt, m.SentAt,
        }));
    }

    private static async Task<IResult> CancelAsync(CancelInput req, RequestUser me, SmsOutboundQueueService queue, Audit audit,
        ArteDbContext db, CancellationToken ct)
    {
        var ids = (req.Ids ?? []).Distinct().ToArray();
        if (ids.Length == 0) return Results.Problem(statusCode: 400, title: "حداقل یک پیام را انتخاب کنید.");
        if (ids.Length > SmsOutboundQueueService.MaxCancelBatch)
            return Results.Problem(statusCode: 400, title: $"حداکثر {SmsOutboundQueueService.MaxCancelBatch} پیام در هر درخواست.");

        try
        {
            var (cancelledIds, skipped) = await queue.CancelAsync(ids, me.RequiredUserId, ct);
            if (cancelledIds.Count > 0)
                await queue.PatchCaseSmsTimelineAfterCancelAsync(cancelledIds, ct);
            audit.Record("admin.sms_queue_cancel", null, me.RequiredUserId, $"{cancelledIds.Count} cancelled, {skipped} skipped");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Cancelled = cancelledIds.Count, Skipped = skipped });
        }
        catch (ArgumentOutOfRangeException)
        {
            return Results.Problem(statusCode: 400, title: $"حداکثر {SmsOutboundQueueService.MaxCancelBatch} پیام در هر درخواست.");
        }
    }

    private static string MaskMobile(string mobile)
    {
        if (string.IsNullOrEmpty(mobile) || mobile.Length < 7) return "***";
        return $"{mobile[..4]}***{mobile[^4..]}";
    }
}
