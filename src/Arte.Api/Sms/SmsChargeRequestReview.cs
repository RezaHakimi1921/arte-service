using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>Shared approve/reject for manual charge requests (and linked <see cref="SmsOrder"/> rows).</summary>
internal static class SmsChargeRequestReview
{
    public sealed record ReviewInput(string? Note);

    public static async Task<IResult> ApproveAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, SmsWalletService wallet,
        IClock clock, Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var row = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
        if (row is null) return Results.NotFound();
        if (row.Status is SmsChargeRequestStates.Approved or SmsChargeRequestStates.Rejected)
            return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });

        if (row.Status == SmsChargeRequestStates.Approving && row.LedgerEntryId is { } linked)
        {
            await FinalizeApprovedAsync(db, id, linked, ct);
            await SyncOrderAfterCreditAsync(db, id, linked, me.RequiredUserId, now, ct);
            audit.Record("admin.sms_charge_approved", row.TenantId, me.RequiredUserId, $"{row.Parts} parts (resume)");
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { Id = id, Status = SmsChargeRequestStates.Approved, Parts = row.Parts });
        }

        if (row.Status == SmsChargeRequestStates.Pending)
        {
            var claimed = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == id && x.DeletedAt == null && x.Status == SmsChargeRequestStates.Pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsChargeRequestStates.Approving)
                    .SetProperty(x => x.ReviewedBy, me.RequiredUserId)
                    .SetProperty(x => x.ReviewedAt, now)
                    .SetProperty(x => x.ReviewNote, Cut(req.Note)), ct);
            if (claimed == 0)
                return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                    extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
        }
        else if (row.Status != SmsChargeRequestStates.Approving)
            return Results.NotFound();

        Guid ledgerId;
        try
        {
            var orderId = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(o => o.ChargeRequestId == id)
                .Select(o => (Guid?)o.Id)
                .FirstOrDefaultAsync(ct);
            if (orderId is { } oid)
                (_, ledgerId) = await wallet.CreditOrderAsync(oid, me.RequiredUserId, ct);
            else
                (_, ledgerId) = await wallet.CreditBranchForChargeRequestAsync(
                    row.TenantId, row.Parts, row.AmountRial, row.Id, me.RequiredUserId, ct);
        }
        catch (SmsWalletException ex)
        {
            await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == id && x.Status == SmsChargeRequestStates.Approving && x.LedgerEntryId == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsChargeRequestStates.Pending)
                    .SetProperty(x => x.ReviewedBy, (Guid?)null)
                    .SetProperty(x => x.ReviewedAt, (DateTimeOffset?)null)
                    .SetProperty(x => x.ReviewNote, (string?)null), ct);
            return Results.Problem(statusCode: 400, title: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }

        await FinalizeApprovedAsync(db, id, ledgerId, ct);
        await SyncOrderAfterCreditAsync(db, id, ledgerId, me.RequiredUserId, now, ct);
        audit.Record("admin.sms_charge_approved", row.TenantId, me.RequiredUserId, $"{row.Parts} parts");
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Id = id, Status = SmsChargeRequestStates.Approved, Parts = row.Parts });
    }

    public static async Task<IResult> RejectAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock,
        Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var n = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.Id == id && x.DeletedAt == null && x.Status == SmsChargeRequestStates.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsChargeRequestStates.Rejected)
                .SetProperty(x => x.ReviewedBy, me.RequiredUserId)
                .SetProperty(x => x.ReviewedAt, now)
                .SetProperty(x => x.ReviewNote, Cut(req.Note)), ct);
        if (n == 0)
        {
            var existing = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
            if (existing is null) return Results.NotFound();
            return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
        }
        var tid = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.Id == id).Select(x => x.TenantId).SingleAsync(ct);
        var linkedOrderId = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(o => o.ChargeRequestId == id)
            .Select(o => (Guid?)o.Id)
            .FirstOrDefaultAsync(ct);
        if (linkedOrderId is { } oid)
        {
            await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(o => o.Id == oid && o.Status == SmsOrderStatuses.Pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(o => o.Status, SmsOrderStatuses.Rejected)
                    .SetProperty(o => o.ReviewedBy, me.RequiredUserId)
                    .SetProperty(o => o.ReviewedAt, now)
                    .SetProperty(o => o.ReviewNote, Cut(req.Note)), ct);
            await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(p => p.OrderId == oid && p.Status == SmsOrderPaymentStatuses.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, SmsOrderPaymentStatuses.Failed), ct);
        }
        audit.Record("admin.sms_charge_rejected", tid, me.RequiredUserId, id.ToString("N"));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Id = id, Status = SmsChargeRequestStates.Rejected });
    }

    internal static Task<int> FinalizeApprovedAsync(ArteDbContext db, Guid id, Guid ledgerId, CancellationToken ct) =>
        db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.Id == id && x.DeletedAt == null
                        && (x.Status == SmsChargeRequestStates.Approving || x.Status == SmsChargeRequestStates.Approved))
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsChargeRequestStates.Approved)
                .SetProperty(x => x.LedgerEntryId, ledgerId), ct);

    internal static async Task SyncOrderAfterCreditAsync(ArteDbContext db, Guid chargeRequestId, Guid ledgerId, Guid? verifiedBy,
        DateTimeOffset now, CancellationToken ct)
    {
        var order = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(o => o.ChargeRequestId == chargeRequestId)
            .Select(o => new { o.Id, o.Status })
            .FirstOrDefaultAsync(ct);
        if (order is null) return;

        await db.SmsLedger.Where(l => l.Id == ledgerId && l.SourceType == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.SourceType, SmsLedgerSourceTypes.SmsOrder)
                .SetProperty(l => l.SourceId, order.Id), ct);

        if (order.Status == SmsOrderStatuses.Approved) return;

        await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == order.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, SmsOrderStatuses.Approved)
                .SetProperty(o => o.LedgerEntryId, ledgerId), ct);
        await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(p => p.OrderId == order.Id && p.Status == SmsOrderPaymentStatuses.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(p => p.Status, SmsOrderPaymentStatuses.Succeeded)
                .SetProperty(p => p.VerifiedBy, verifiedBy)
                .SetProperty(p => p.VerifiedAt, now), ct);
    }

    private static string? Cut(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(300, s.Trim().Length)];
}