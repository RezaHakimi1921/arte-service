using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>
/// Legacy charge-request routes kept as a thin alias over <see cref="SmsOrder"/> (package + receipt).
/// Prefer <c>/api/v1/sms/orders</c> for new clients.
/// </summary>
public static class SmsChargeEndpoints
{
    public const int MaxPendingPerTenant = 3;
    public sealed record ReviewInput(string? Note);

    private static SmsChargeRequestReview.ReviewInput ToReview(ReviewInput req) => new(req.Note);

    public static void MapSmsCharges(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/sms/charge-requests", ListMineAsync).RequirePermission(Permissions.SettingsManage);
        app.MapPost("/api/v1/sms/charge-requests", CreateAsync).RequirePermission(Permissions.SettingsManage);
        app.MapGet("/api/v1/sms/charge-requests/{id:guid}/receipt", DownloadMineAsync).RequirePermission(Permissions.SettingsManage);

        var admin = app.MapGroup("/api/v1/admin/sms/charge-requests").RequirePlatformAdmin();
        admin.MapGet("", ListAdminAsync);
        admin.MapGet("{id:guid}/receipt", DownloadAdminAsync);
        admin.MapPost("{id:guid}/approve", (Guid id, ReviewInput req, RequestUser me, ArteDbContext db, SmsWalletService wallet, IClock clock, Audit audit, CancellationToken ct) =>
            SmsChargeRequestReview.ApproveAsync(id, ToReview(req), me, db, wallet, clock, audit, ct));
        admin.MapPost("{id:guid}/reject", (Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock, Audit audit, CancellationToken ct) =>
            SmsChargeRequestReview.RejectAsync(id, ToReview(req), me, db, clock, audit, ct));
    }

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
        var packageCode = form["packageCode"].ToString().Trim();
        if (string.IsNullOrEmpty(packageCode))
            return Results.Problem(statusCode: 400, title: "مبلغ آزاد حذف شده است؛ بستهٔ شارژ را با packageCode بفرستید (یا از /api/v1/sms/orders استفاده کنید).",
                extensions: new Dictionary<string, object?> { ["code"] = "package_required" });

        var (pkgError, created) = await SmsOrderCreate.TryCreatePackageAsync(
            form, tid, me.RequiredUserId, db, wallet, clock, config, env, audit, ct);
        if (pkgError is not null) return pkgError;
        return Results.Created($"/api/v1/sms/charge-requests/{created!.ChargeRequestId}", new
        {
            Id = created.ChargeRequestId,
            AmountRial = created.TotalRial,
            created.Parts,
            created.SalePricePerPartRial,
            Status = SmsChargeRequestStates.Pending,
            created.CreatedAt,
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

    private static IResult FileResult(SmsChargeRequest row, IConfiguration config, IHostEnvironment env)
    {
        var root = SmsOrderCreate.ChargesRoot(config, env);
        var full = Path.GetFullPath(Path.Combine(root, row.StoragePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            return Results.NotFound();
        return Results.File(full, row.ContentType, enableRangeProcessing: false);
    }
}
