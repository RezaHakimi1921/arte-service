using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

public static class SmsOrderEndpoints
{
    public sealed record ReviewInput(string? Note);

    public static void MapSmsOrders(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/sms/catalog", ShopCatalogAsync).RequirePermission(Permissions.SettingsManage);
        app.MapGet("/api/v1/sms/orders", ListMineAsync).RequirePermission(Permissions.SettingsManage);
        app.MapPost("/api/v1/sms/orders", CreateAsync).RequirePermission(Permissions.SettingsManage);
        app.MapGet("/api/v1/sms/orders/{id:guid}/receipt", DownloadMineAsync).RequirePermission(Permissions.SettingsManage);

        var admin = app.MapGroup("/api/v1/admin/sms/orders").RequirePlatformAdmin();
        admin.MapGet("", ListAdminAsync);
        admin.MapGet("{id:guid}/receipt", DownloadAdminAsync);
        admin.MapPost("{id:guid}/approve", ApproveAsync);
        admin.MapPost("{id:guid}/reject", RejectAsync);
    }

    private static async Task<IResult> ShopCatalogAsync(ArteDbContext db, SmsWalletService wallet, CancellationToken ct)
    {
        var catalog = await SmsCatalogService.ReadAsync(db, ct);
        var status = await wallet.StatusAsync(ct);
        var packages = catalog.Packages.Where(p => p.IsActive).Select(p => new
        {
            p.Code,
            p.Title,
            p.AmountToman,
            p.SortOrder,
        }).ToList();
        return Results.Ok(new { catalog.TaxRateBp, status.SalePricePerPartRial, packages });
    }

    private static async Task<IResult> ListMineAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var rows = await db.SmsOrders.AsNoTracking()
            .Where(x => x.TenantId == tid)
            .OrderByDescending(x => x.CreatedAt)
            .Take(50)
            .Select(x => new
            {
                x.Id, x.PackageCode, x.Quantity, x.BaseAmountRial, x.TaxRateBp, x.TaxRial, x.TotalRial,
                x.UnitPriceRial, x.Parts, x.Status, x.Note, x.CreatedAt, x.ReviewedAt, x.ReviewNote,
            }).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> CreateAsync(HttpRequest request, RequestUser me, ArteDbContext db, SmsWalletService wallet,
        IClock clock, IConfiguration config, IHostEnvironment env, Audit audit, CancellationToken ct)
    {
        var sizeFeature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = AttachmentEndpoints.MaxBytes + 64 * 1024;
        if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است.");
        var form = await request.ReadFormAsync(ct);
        var (error, created) = await SmsOrderCreate.TryCreatePackageAsync(
            form, me.RequiredMembership.TenantId, me.RequiredUserId, db, wallet, clock, config, env, audit, ct);
        if (error is not null) return error;
        var order = await db.SmsOrders.AsNoTracking().SingleAsync(x => x.Id == created!.OrderId, ct);
        return Results.Created($"/api/v1/sms/orders/{order.Id}", OrderDto(order));
    }

    private static async Task<IResult> DownloadMineAsync(Guid id, RequestUser me, ArteDbContext db, IConfiguration config,
        IHostEnvironment env, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var payment = await db.SmsOrderPayments.AsNoTracking()
            .Where(p => p.OrderId == id && p.TenantId == tid && p.Method == SmsOrderPaymentMethods.ManualReceipt)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(ct);
        return payment is null ? Results.NotFound() : PaymentFileResult(payment, config, env);
    }

    private static async Task<IResult> ListAdminAsync(string? status, ArteDbContext db, CancellationToken ct)
    {
        var q = db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status == SmsOrderStatuses.Pending)
                q = q.Where(x => x.Status == SmsOrderStatuses.Pending);
            else
                q = q.Where(x => x.Status == status);
        }
        var rows = await q.OrderByDescending(x => x.CreatedAt).Take(100)
            .Join(db.Tenants.AsNoTracking(), o => o.TenantId, t => t.Id, (o, t) => new
            {
                o.Id, o.TenantId, TenantName = t.Name, o.PackageCode, o.Quantity, o.BaseAmountRial, o.TaxRateBp,
                o.TaxRial, o.TotalRial, o.UnitPriceRial, o.Parts, o.Status, o.Note, o.CreatedAt, o.ReviewedAt, o.ReviewNote,
            }).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> DownloadAdminAsync(Guid id, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var payment = await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(p => p.OrderId == id && p.Method == SmsOrderPaymentMethods.ManualReceipt)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(ct);
        return payment is null ? Results.NotFound() : PaymentFileResult(payment, config, env);
    }

    private static Task<IResult> ApproveAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, SmsWalletService wallet,
        IClock clock, Audit audit, CancellationToken ct) =>
        SmsOrderReview.ApproveOrderAsync(id, req.Note, me.RequiredUserId, db, wallet, clock, audit, ct);

    private static Task<IResult> RejectAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock,
        Audit audit, CancellationToken ct) =>
        SmsOrderReview.RejectOrderAsync(id, req.Note, me.RequiredUserId, db, clock, audit, ct);

    internal static object OrderDto(SmsOrder x) => new
    {
        x.Id, x.PackageCode, x.Quantity, x.BaseAmountRial, x.TaxRateBp, x.TaxRial, x.TotalRial,
        x.UnitPriceRial, x.Parts, x.Status, x.Note, x.CreatedAt, x.ReviewedAt, x.ReviewNote,
    };

    internal static IResult PaymentFileResult(SmsOrderPayment payment, IConfiguration config, IHostEnvironment env)
    {
        if (payment.StoragePath is null || payment.ContentType is null) return Results.NotFound();
        var root = SmsOrderCreate.ChargesRoot(config, env);
        var full = Path.GetFullPath(Path.Combine(root, payment.StoragePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return Results.NotFound();
        return Results.File(full, payment.ContentType, enableRangeProcessing: false);
    }
}

/// <summary>Approve/reject orders and keep linked charge requests in sync.</summary>
internal static class SmsOrderReview
{
    public static async Task<IResult> ApproveOrderAsync(Guid orderId, string? note, Guid adminId, ArteDbContext db,
        SmsWalletService wallet, IClock clock, Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var order = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return Results.NotFound();
        if (order.Status is SmsOrderStatuses.Approved or SmsOrderStatuses.Rejected)
            return Results.Problem(statusCode: 409, title: "این سفارش قبلاً بررسی شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });

        Guid? chargeId = order.ChargeRequestId;
        if (chargeId is { } cid)
        {
            var charge = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == cid && x.DeletedAt == null, ct);
            if (charge is not null)
            {
                if (charge.Status is SmsChargeRequestStates.Approved or SmsChargeRequestStates.Rejected)
                    return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                        extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });

                if (charge.Status == SmsChargeRequestStates.Approving && charge.LedgerEntryId is { } linked)
                {
                    await SmsChargeRequestReview.FinalizeApprovedAsync(db, cid, linked, ct);
                    await SmsChargeRequestReview.SyncOrderAfterCreditAsync(db, cid, linked, adminId, now, ct);
                    audit.Record("admin.sms_charge_approved", order.TenantId, adminId, $"{order.Parts} parts (resume)");
                    await db.SaveChangesAsync(ct);
                    return Results.Ok(new { Id = orderId, Status = SmsOrderStatuses.Approved, Parts = order.Parts });
                }

                if (charge.Status == SmsChargeRequestStates.Pending)
                {
                    var claimed = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                        .Where(x => x.Id == cid && x.DeletedAt == null && x.Status == SmsChargeRequestStates.Pending)
                        .ExecuteUpdateAsync(u => u
                            .SetProperty(x => x.Status, SmsChargeRequestStates.Approving)
                            .SetProperty(x => x.ReviewedBy, adminId)
                            .SetProperty(x => x.ReviewedAt, now)
                            .SetProperty(x => x.ReviewNote, Cut(note)), ct);
                    if (claimed == 0)
                        return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                            extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
                }
            }
        }

        Guid ledgerId;
        try
        {
            (_, ledgerId) = await wallet.CreditOrderAsync(orderId, adminId, ct);
        }
        catch (SmsWalletException ex)
        {
            if (chargeId is { } rid)
            {
                await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .Where(x => x.Id == rid && x.Status == SmsChargeRequestStates.Approving && x.LedgerEntryId == null)
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(x => x.Status, SmsChargeRequestStates.Pending)
                        .SetProperty(x => x.ReviewedBy, (Guid?)null)
                        .SetProperty(x => x.ReviewedAt, (DateTimeOffset?)null)
                        .SetProperty(x => x.ReviewNote, (string?)null), ct);
            }
            return Results.Problem(statusCode: 400, title: ex.Message, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }

        if (chargeId is { } finalizeId)
            await SmsChargeRequestReview.FinalizeApprovedAsync(db, finalizeId, ledgerId, ct);
        await FinalizeApprovedOrderAsync(db, orderId, ledgerId, adminId, now, Cut(note), ct);
        if (chargeId is { } syncId)
            await SmsChargeRequestReview.SyncOrderAfterCreditAsync(db, syncId, ledgerId, adminId, now, ct);
        audit.Record("admin.sms_order_approved", order.TenantId, adminId, $"{order.Parts} parts");
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Id = orderId, Status = SmsOrderStatuses.Approved, Parts = order.Parts });
    }

    public static async Task<IResult> RejectOrderAsync(Guid orderId, string? note, Guid adminId, ArteDbContext db,
        IClock clock, Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var order = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null) return Results.NotFound();
        if (order.Status != SmsOrderStatuses.Pending)
        {
            if (order.Status is SmsOrderStatuses.Approved or SmsOrderStatuses.Rejected)
                return Results.Problem(statusCode: 409, title: "این سفارش قبلاً بررسی شده است.",
                    extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
            return Results.NotFound();
        }

        var n = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == orderId && o.Status == SmsOrderStatuses.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, SmsOrderStatuses.Rejected)
                .SetProperty(o => o.ReviewedBy, adminId)
                .SetProperty(o => o.ReviewedAt, now)
                .SetProperty(o => o.ReviewNote, Cut(note)), ct);
        if (n == 0) return Results.NotFound();

        await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(p => p.OrderId == orderId && p.Status == SmsOrderPaymentStatuses.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, SmsOrderPaymentStatuses.Failed), ct);

        if (order.ChargeRequestId is { } cid)
        {
            await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == cid && x.DeletedAt == null && x.Status == SmsChargeRequestStates.Pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsChargeRequestStates.Rejected)
                    .SetProperty(x => x.ReviewedBy, adminId)
                    .SetProperty(x => x.ReviewedAt, now)
                    .SetProperty(x => x.ReviewNote, Cut(note)), ct);
        }

        audit.Record("admin.sms_order_rejected", order.TenantId, adminId, orderId.ToString("N"));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Id = orderId, Status = SmsOrderStatuses.Rejected });
    }

    private static Task<int> FinalizeApprovedOrderAsync(ArteDbContext db, Guid orderId, Guid ledgerId, Guid adminId,
        DateTimeOffset now, string? reviewNote, CancellationToken ct) =>
        db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == orderId && (o.Status == SmsOrderStatuses.Pending || o.Status == SmsOrderStatuses.Approved))
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, SmsOrderStatuses.Approved)
                .SetProperty(o => o.LedgerEntryId, ledgerId)
                .SetProperty(o => o.ReviewedBy, adminId)
                .SetProperty(o => o.ReviewedAt, now)
                .SetProperty(o => o.ReviewNote, reviewNote), ct);

    private static string? Cut(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(300, s.Trim().Length)];
}