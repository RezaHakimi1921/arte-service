using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

public static class SmsBranchQueueEndpoints
{
    public const long LowBalanceRial = 100_000;

    public sealed record CancelInput(Guid[]? Ids);

    public static void MapSmsBranchQueue(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/sms/queue").RequireTenant();
        g.MapGet("/summary", SummaryAsync);
        g.MapGet("", ListAsync);
        g.MapGet("/cancelled", CancelledAsync);
        g.MapPost("/cancel", CancelAsync);
    }

    internal static bool IsOwnerOrSupervisor(Membership m) =>
        m.Role is Roles.Owner or Roles.Supervisor;

    private static IResult? RequireOwnerOrSupervisor(RequestUser me)
    {
        if (!IsOwnerOrSupervisor(me.RequiredMembership))
            return Results.Problem(statusCode: 403, title: "این بخش فقط برای مدیر یا مکانیک ارشد است.");
        return null;
    }

    private static async Task<IResult> SummaryAsync(RequestUser me, ArteDbContext db, SmsWalletService wallet, CancellationToken ct)
    {
        if (RequireOwnerOrSupervisor(me) is { } deny) return deny;
        var tid = me.RequiredMembership.TenantId;
        var counts = await db.SmsOutboundMessages.AsNoTracking()
            .Where(x => x.DeletedAt == null && (x.Status == SmsOutboundStatuses.Queued || x.Status == SmsOutboundStatuses.Sending))
            .GroupBy(x => x.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var queued = counts.FirstOrDefault(c => c.Key == SmsOutboundStatuses.Queued)?.Count ?? 0;
        var sending = counts.FirstOrDefault(c => c.Key == SmsOutboundStatuses.Sending)?.Count ?? 0;
        var parts = await wallet.BranchBalanceAsync(tid, ct);
        var status = await wallet.StatusAsync(ct);
        var valueRial = parts * status.SalePricePerPartRial;
        var alert = valueRial <= 0 ? "empty" : valueRial < LowBalanceRial ? "low" : "none";
        return Results.Ok(new
        {
            Queued = queued,
            Sending = sending,
            Wallet = new { Parts = parts, status.SalePricePerPartRial, ValueRial = valueRial },
            Alert = alert,
        });
    }

    private static async Task<IResult> ListAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        if (RequireOwnerOrSupervisor(me) is { } deny) return deny;
        var rows = await (
            from m in db.SmsOutboundMessages.AsNoTracking()
            where m.DeletedAt == null
                  && (m.Status == SmsOutboundStatuses.Queued || m.Status == SmsOutboundStatuses.Sending)
            join c in db.Cases.AsNoTracking() on m.CaseId equals c.Id into cases
            from c in cases.DefaultIfEmpty()
            orderby m.CreatedAt
            select new
            {
                m.Id,
                m.CaseId,
                CaseNumber = c != null ? (int?)c.Number : null,
                m.MessageKey,
                m.Mobile,
                m.Status,
                m.LastError,
                m.CreatedAt,
                m.NextAttemptAt,
            }).Take(200).ToListAsync(ct);

        return Results.Ok(rows.Select(m => new
        {
            m.Id,
            m.CaseId,
            m.CaseNumber,
            m.MessageKey,
            MobileMasked = MaskMobile(m.Mobile),
            m.Status,
            m.LastError,
            m.CreatedAt,
            m.NextAttemptAt,
        }));
    }

    private static async Task<IResult> CancelledAsync(RequestUser me, ArteDbContext db, IClock clock, IConfiguration config, CancellationToken ct)
    {
        if (RequireOwnerOrSupervisor(me) is { } deny) return deny;
        var tid = me.RequiredMembership.TenantId;
        var keep = SmsOutboundCancelledPurge.Retention(config);
        var since = clock.UtcNow - keep;
        var rows = await (
            from m in db.SmsOutboundMessages.AsNoTracking()
            where m.DeletedAt == null && m.Status == SmsOutboundStatuses.Cancelled && m.CancelledAt != null && m.CancelledAt >= since
            join c in db.Cases.AsNoTracking() on m.CaseId equals c.Id into cases
            from c in cases.DefaultIfEmpty()
            orderby m.CancelledAt descending
            select new
            {
                m.Id,
                m.CaseId,
                CaseNumber = c != null ? (int?)c.Number : null,
                m.MessageKey,
                m.Mobile,
                m.CancelledAt,
                m.CancelledBy,
            }).Take(200).ToListAsync(ct);

        var byIds = rows.Where(r => r.CancelledBy != null).Select(r => r.CancelledBy!.Value).Distinct().ToList();
        var names = await db.Memberships.AsNoTracking()
            .Where(m => m.TenantId == tid && byIds.Contains(m.UserId))
            .Select(m => new { m.UserId, Name = m.DisplayName ?? m.User!.Mobile })
            .ToDictionaryAsync(x => x.UserId, x => x.Name, ct);

        return Results.Ok(rows.Select(r => new
        {
            r.Id,
            r.CaseId,
            r.CaseNumber,
            r.MessageKey,
            MobileMasked = MaskMobile(r.Mobile),
            r.CancelledAt,
            PurgeAt = r.CancelledAt + keep,
            CancelledByName = r.CancelledBy is { } by ? names.GetValueOrDefault(by) : null,
        }));
    }

    private static async Task<IResult> CancelAsync(CancelInput req, RequestUser me, SmsOutboundQueueService queue, Audit audit,
        ArteDbContext db, CancellationToken ct)
    {
        if (RequireOwnerOrSupervisor(me) is { } deny) return deny;
        var tid = me.RequiredMembership.TenantId;
        var ids = (req.Ids ?? []).Distinct().ToArray();
        if (ids.Length == 0) return Results.Problem(statusCode: 400, title: "حداقل یک پیام را انتخاب کنید.");
        if (ids.Length > SmsOutboundQueueService.MaxCancelBatch)
            return Results.Problem(statusCode: 400, title: $"حداکثر {SmsOutboundQueueService.MaxCancelBatch} پیام در هر درخواست.");

        // Must ignore tenant filter here: otherwise foreign ids look "missing" and CancelAsync
        // (which also ignores tenant) would cancel another shop's queue.
        var owned = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.DeletedAt == null)
            .Select(x => new { x.Id, x.TenantId })
            .ToListAsync(ct);
        if (owned.Count != ids.Length || owned.Any(x => x.TenantId != tid))
            return Results.NotFound();

        try
        {
            var (cancelled, skipped) = await queue.CancelAsync(ids, me.RequiredUserId, ct);
            audit.Record("sms.queue_cancel", tid, me.RequiredUserId, $"{cancelled} cancelled, {skipped} skipped");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Cancelled = cancelled, Skipped = skipped });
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