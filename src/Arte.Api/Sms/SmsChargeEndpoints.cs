using System.Security.Cryptography;
using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>Business SMS top-up requests with a bank receipt; only the platform admin credits the wallet.</summary>
public static class SmsChargeEndpoints
{
    public const int MaxPendingPerTenant = 3;
    public sealed record ReviewInput(string? Note);

    public static void MapSmsCharges(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/sms/charge-requests", ListMineAsync).RequirePermission(Permissions.SettingsManage);
        app.MapPost("/api/v1/sms/charge-requests", CreateAsync).RequirePermission(Permissions.SettingsManage);
        app.MapGet("/api/v1/sms/charge-requests/{id:guid}/receipt", DownloadMineAsync).RequirePermission(Permissions.SettingsManage);

        var admin = app.MapGroup("/api/v1/admin/sms/charge-requests").RequirePlatformAdmin();
        admin.MapGet("", ListAdminAsync);
        admin.MapGet("{id:guid}/receipt", DownloadAdminAsync);
        admin.MapPost("{id:guid}/approve", ApproveAsync);
        admin.MapPost("{id:guid}/reject", RejectAsync);
    }

    private static string ChargesRoot(IConfiguration config, IHostEnvironment env) =>
        Path.GetFullPath(Path.Combine(AttachmentEndpoints.Root(config, env), "sms-charges"));

    private static async Task<IResult> ListMineAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var rows = await db.SmsChargeRequests.AsNoTracking()
            .Where(x => x.TenantId == tid)
            .OrderByDescending(x => x.CreatedAt)
            .Take(50)
            .Select(x => new
            {
                x.Id, x.AmountRial, x.Parts, x.SalePricePerPartRial, x.Status, x.Note, x.CreatedAt,
                x.ReviewedAt, x.ReviewNote,
            }).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.Id, x.AmountRial, x.Parts, x.SalePricePerPartRial,
            Status = x.Status == SmsChargeRequestStates.Approving ? SmsChargeRequestStates.Pending : x.Status,
            x.Note, x.CreatedAt, x.ReviewedAt, x.ReviewNote,
        }));
    }

    private static async Task<IResult> CreateAsync(HttpRequest request, RequestUser me, ArteDbContext db, SmsWalletService wallet,
        IClock clock, IConfiguration config, IHostEnvironment env, Audit audit, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var sizeFeature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = AttachmentEndpoints.MaxBytes + 64 * 1024;
        if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است.");

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است.");
        if (file.Length > AttachmentEndpoints.MaxBytes) return Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است.");

        if (!long.TryParse(OnlyDigits(form["amountRials"].ToString()), out var amountRial) || amountRial <= 0 || amountRial > 100_000_000_000)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["amountRials"] = ["مبلغ نامعتبر است."] });

        var note = form["note"].ToString().Trim();
        if (note.Length > 300) note = note[..300];

        var status = await wallet.StatusAsync(ct);
        var parts = SmsWalletService.PartsFor(amountRial, status.SalePricePerPartRial);
        if (parts < 1)
            return Results.Problem(statusCode: 400, title: $"با این مبلغ حداقل یک پارت (حدود {status.SalePricePerPartRial / 10:N0} تومان) لازم است.");

        var pending = await db.SmsChargeRequests.CountAsync(x =>
            x.TenantId == tid && (x.Status == SmsChargeRequestStates.Pending || x.Status == SmsChargeRequestStates.Approving), ct);
        if (pending >= MaxPendingPerTenant)
            return Results.Problem(statusCode: 429, title: "چند درخواست در انتظار بررسی دارید؛ تا تأیید یا رد آن‌ها صبر کنید.");

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (AttachmentEndpoints.Sniff(bytes) is not { } kind)
            return Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP قابل بارگذاری است.");

        var receiptHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var duplicateReceipt = await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .AnyAsync(p => p.ReceiptSha256 == receiptHash && p.Status == SmsOrderPaymentStatuses.Succeeded, ct);
        if (duplicateReceipt)
            return Results.Problem(statusCode: 409, title: "این رسید قبلاً برای شارژ دیگری تأیید شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "duplicate_receipt" });

        var settings = await db.SmsSettings.AsNoTracking().SingleAsync(x => x.Id == 1, ct);
        // Legacy free amount: tax fields snapshotted for packages/gateway later; wallet parts still from base only.
        var (baseAmountRial, taxRial, totalRial) = SmsOrderAmounts.ForLegacyFreeAmount(amountRial, settings.TaxRateBp);

        var id = Guid.CreateVersion7();
        var relative = Path.Combine(tid.ToString("N"), $"{id:N}.{kind.Ext}");
        var full = Path.Combine(ChargesRoot(config, env), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, bytes, ct);

        var now = clock.UtcNow;
        var row = new SmsChargeRequest
        {
            Id = id,
            TenantId = tid,
            AmountRial = amountRial,
            Parts = parts,
            SalePricePerPartRial = status.SalePricePerPartRial,
            Status = SmsChargeRequestStates.Pending,
            StoragePath = relative.Replace('\\', '/'),
            ContentType = kind.Type,
            SizeBytes = bytes.Length,
            Note = note.Length == 0 ? null : note,
            RequestedBy = me.RequiredUserId,
            CreatedAt = now,
        };
        db.SmsChargeRequests.Add(row);
        var orderId = Guid.CreateVersion7();
        var paymentId = Guid.CreateVersion7();
        db.SmsOrders.Add(new SmsOrder
        {
            Id = orderId,
            TenantId = tid,
            PackageCode = "legacy_amount",
            Quantity = 1,
            BaseAmountRial = baseAmountRial,
            TaxRateBp = settings.TaxRateBp,
            TaxRial = taxRial,
            TotalRial = totalRial,
            UnitPriceRial = status.SalePricePerPartRial,
            Parts = parts,
            Status = SmsOrderStatuses.Pending,
            CreatedBy = me.RequiredUserId,
            CreatedAt = now,
            Note = note.Length == 0 ? null : note,
            ChargeRequestId = id,
        });
        db.SmsOrderPayments.Add(new SmsOrderPayment
        {
            Id = paymentId,
            OrderId = orderId,
            TenantId = tid,
            Method = SmsOrderPaymentMethods.ManualReceipt,
            Status = SmsOrderPaymentStatuses.Pending,
            AmountRial = amountRial,
            StoragePath = row.StoragePath,
            ContentType = kind.Type,
            SizeBytes = bytes.Length,
            ReceiptSha256 = receiptHash,
            CreatedAt = now,
        });
        audit.Record("sms.charge_requested", tid, me.RequiredUserId, $"{parts} parts / {amountRial} rial");
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("ReceiptSha256", StringComparison.OrdinalIgnoreCase) == true
            || ex.InnerException?.Message.Contains("IX_SmsOrderPayments_ReceiptSha256", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Results.Problem(statusCode: 409, title: "این رسید قبلاً برای شارژ دیگری تأیید شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "duplicate_receipt" });
        }
        return Results.Created($"/api/v1/sms/charge-requests/{id}", new
        {
            row.Id, row.AmountRial, row.Parts, row.SalePricePerPartRial, row.Status, row.CreatedAt,
        });
    }

    private static async Task<IResult> DownloadMineAsync(Guid id, RequestUser me, ArteDbContext db, IConfiguration config,
        IHostEnvironment env, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var row = await db.SmsChargeRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.TenantId == tid, ct);
        return row is null ? Results.NotFound() : FileResult(row, config, env);
    }

    private static async Task<IResult> ListAdminAsync(string? status, ArteDbContext db, CancellationToken ct)
    {
        var q = db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status == SmsChargeRequestStates.Pending)
                q = q.Where(x => x.Status == SmsChargeRequestStates.Pending || x.Status == SmsChargeRequestStates.Approving);
            else
                q = q.Where(x => x.Status == status);
        }
        var rows = await q.OrderByDescending(x => x.CreatedAt).Take(100)
            .Join(db.Tenants.AsNoTracking(), r => r.TenantId, t => t.Id, (r, t) => new
            {
                r.Id, r.TenantId, TenantName = t.Name, r.AmountRial, r.Parts, r.SalePricePerPartRial,
                r.Status, r.Note, r.CreatedAt, r.ReviewedAt, r.ReviewNote,
            }).ToListAsync(ct);
        return Results.Ok(rows.Select(x => new
        {
            x.Id, x.TenantId, x.TenantName, x.AmountRial, x.Parts, x.SalePricePerPartRial,
            Status = x.Status == SmsChargeRequestStates.Approving ? SmsChargeRequestStates.Pending : x.Status,
            x.Note, x.CreatedAt, x.ReviewedAt, x.ReviewNote,
        }));
    }

    private static async Task<IResult> DownloadAdminAsync(Guid id, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var row = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
        return row is null ? Results.NotFound() : FileResult(row, config, env);
    }

    private static async Task<IResult> ApproveAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, SmsWalletService wallet,
        IClock clock, Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var row = await db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
        if (row is null) return Results.NotFound();
        if (row.Status is SmsChargeRequestStates.Approved or SmsChargeRequestStates.Rejected)
            return Results.Problem(statusCode: 409, title: "این درخواست قبلاً بررسی شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });

        // Resume after a crash that credited the wallet but did not flip to approved.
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

    private static Task<int> FinalizeApprovedAsync(ArteDbContext db, Guid id, Guid ledgerId, CancellationToken ct) =>
        db.SmsChargeRequests.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.Id == id && x.DeletedAt == null
                        && (x.Status == SmsChargeRequestStates.Approving || x.Status == SmsChargeRequestStates.Approved))
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsChargeRequestStates.Approved)
                .SetProperty(x => x.LedgerEntryId, ledgerId), ct);

    private static async Task SyncOrderAfterCreditAsync(ArteDbContext db, Guid chargeRequestId, Guid ledgerId, Guid? verifiedBy,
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

    private static async Task<IResult> RejectAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock,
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

    private static IResult FileResult(SmsChargeRequest row, IConfiguration config, IHostEnvironment env)
    {
        var root = ChargesRoot(config, env);
        var full = Path.GetFullPath(Path.Combine(root, row.StoragePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return Results.NotFound();
        return Results.File(full, row.ContentType, enableRangeProcessing: false);
    }

    private static string OnlyDigits(string s)
    {
        Span<char> buf = stackalloc char[s.Length];
        var n = 0;
        foreach (var ch in s)
        {
            var c = ch is >= '۰' and <= '۹' ? (char)('0' + (ch - '۰'))
                : ch is >= '٠' and <= '٩' ? (char)('0' + (ch - '٠')) : ch;
            if (c is >= '0' and <= '9') buf[n++] = c;
        }
        return new string(buf[..n]);
    }

    private static string? Cut(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(300, s.Trim().Length)];
}
