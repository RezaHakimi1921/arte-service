using Arte.Api.Licensing;
using Arte.Api.Security;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

/// <summary>
/// Photos on a case. Files are stored outside the web root under a server-generated name and only served
/// to members of the same business who can see the case; the type is checked from the file's bytes.
/// </summary>
public static class AttachmentEndpoints
{
    public const long MaxBytes = 6 * 1024 * 1024;
    /// <summary>Phone videos for the shop (not a duration cap — size only, to protect disk). Shown to the customer only when shared on purpose.</summary>
    public const long MaxVideoBytes = 200 * 1024 * 1024;

    private static readonly (string Type, string Ext, byte[] Magic, int Offset)[] Allowed =
    [
        ("image/jpeg", "jpg", [0xFF, 0xD8, 0xFF], 0),
        ("image/png", "png", [0x89, 0x50, 0x4E, 0x47], 0),
        ("image/webp", "webp", "WEBP"u8.ToArray(), 8),
    ];

    /// <summary>The image type of a file, decided from its first bytes (never from the name or the declared type).</summary>
    internal static (string Type, string Ext)? Sniff(byte[] bytes)
    {
        var kind = Allowed.FirstOrDefault(a => bytes.Length >= a.Offset + a.Magic.Length && bytes.AsSpan(a.Offset, a.Magic.Length).SequenceEqual(a.Magic));
        return kind.Type is null ? null : (kind.Type, kind.Ext);
    }

    /// <summary>A video type, decided from its first bytes: MP4 or QuickTime («ftyp» box) and WebM (EBML header).</summary>
    internal static (string Type, string Ext)? SniffVideo(byte[] bytes)
    {
        if (bytes.Length >= 12 && bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            return bytes.AsSpan(8, 2).SequenceEqual("qt"u8) ? ("video/quicktime", "mov") : ("video/mp4", "mp4");
        if (bytes.Length >= 4 && bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3) return ("video/webm", "webm");
        return null;
    }

    public static void MapAttachments(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/cases/{caseId:guid}/attachments", UploadAsync).RequireTenant();
        app.MapGet("/api/v1/attachments/{id:guid}", DownloadAsync).RequireTenant();
        app.MapDelete("/api/v1/attachments/{id:guid}", DeleteAsync).RequireTenant();
        app.MapPatch("/api/v1/attachments/{id:guid}", UpdateAsync).RequireTenant();
    }

    internal static string Root(IConfiguration config, IHostEnvironment env) =>
        Path.GetFullPath(config["Storage:Root"] ?? Path.Combine(env.ContentRootPath, "uploads"));

    private static async Task<bool> MayUploadWorkPhotoAsync(ArteDbContext db, Arte.Core.Identity.Membership m, Case c, CancellationToken ct) =>
        CaseAccess.CanWorkOn(m, c)
        || CaseServiceAccess.CanManageOnCase(m, c)
        || m.Has(Arte.Core.Identity.Permissions.CasesCreate)
        || await CaseServiceAccess.HasAnyActiveAssignmentOnCaseAsync(db, m.Id, c.Id, ct);

    private static async Task<bool> MayMutateAttachmentAsync(ArteDbContext db, Arte.Core.Identity.Membership m, Case c, CaseAttachment a, CancellationToken ct)
    {
        if (CaseServiceAccess.IsSensitiveAttachmentPurpose(a.Purpose))
            return CaseServiceAccess.CanAccessSensitiveAttachment(m, c)
                && (a.CreatedBy == m.UserId || m.Has(Arte.Core.Identity.Permissions.CasesCreate) || CaseServiceAccess.CanManageOnCase(m, c));
        if (a.CreatedBy == m.UserId) return await MayUploadWorkPhotoAsync(db, m, c, ct);
        return m.Has(Arte.Core.Identity.Permissions.CasesCreate) || CaseServiceAccess.CanManageOnCase(m, c);
    }

    private static async Task<IResult> UploadAsync(Guid caseId, HttpRequest request, RequestUser me, ArteDbContext db,
        IClock clock, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        // This endpoint alone accepts bodies larger than the global 1 MB limit.
        var sizeFeature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = MaxVideoBytes + 64 * 1024;
        if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "فایلی ارسال نشده است.");

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "فایلی ارسال نشده است.");
        if (file.Length > MaxVideoBytes) return Results.Problem(statusCode: 400, title: "حجم فیلم حداکثر ۲۰۰ مگابایت است.");
        var caption = form["caption"].ToString().Trim();
        if (caption.Length > 200) caption = caption[..200];
        // A receipt belongs to a payment: never in the gallery, never shown to the customer.
        var receipt = form["purpose"].ToString() == AttachmentPurposes.Receipt;
        if (receipt)
        {
            if (!CaseServiceAccess.CanAccessSensitiveAttachment(m, c) || !m.Has(Arte.Core.Identity.Permissions.PaymentsRecord))
                return Results.Problem(statusCode: 403, title: "ثبت پرداخت و رسید برای شما فعال نیست.");
            // Receipts stay allowed after licence expiry (money on existing cases must not get stuck).
        }
        else
        {
            if (!await MayUploadWorkPhotoAsync(db, m, c, ct))
                return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
            var access = await LicenseService.AccessAsync(db, m.TenantId, clock.UtcNow, ct);
            if (!c.IsSample)
            {
                var blocked = LicenseService.MediaBlocked(access, video: false, caseAlreadyHas: true, photos: 0, videos: 0);
                // Missing feature or an ended licence fails here. A live trial waits for the quota check once the file type is known.
                if (blocked is not null && !access.OnCaseTrial)
                    return blocked;
            }
        }
        // Visible to the customer: as chosen at upload, otherwise the business default.
        var visible = !receipt && (bool.TryParse(form["visibleToCustomer"].ToString(), out var v) ? v
            : await db.Tenants.Where(t => t.Id == c.TenantId).Select(t => t.PhotosVisibleByDefault).SingleAsync(ct));

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        var image = Sniff(bytes);
        var video = image is null && !receipt ? SniffVideo(bytes) : null;
        if (image is null && video is null) return Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP (یا فیلم کوتاه MP4/MOV/WebM) قابل بارگذاری است.");
        if (image is not null && bytes.Length > MaxBytes) return Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است.");
        var kind = image ?? video!.Value;
        // A video reaches the customer only when the shop shares it on purpose, never by the business default.
        if (video is not null && !(bool.TryParse(form["visibleToCustomer"].ToString(), out var shareVideo) && shareVideo)) visible = false;

        var stageKey = await db.Stages.Where(s => s.Id == c.StageId).Select(s => s.Key).SingleAsync(ct);
        var id = Guid.CreateVersion7();
        var queueVideo = video is not null && VideoStorage.TranscodeEnabled(config);
        var relative = queueVideo
            ? VideoStorage.IncomingRelative(c.TenantId, c.Id, id, kind.Ext)
            : Path.Combine(c.TenantId.ToString("N"), c.Id.ToString("N"), $"{id:N}.{kind.Ext}");
        var full = Path.Combine(Root(config, env), relative);

        if (!receipt && !c.IsSample)
        {
            var access = await LicenseService.AccessAsync(db, m.TenantId, clock.UtcNow, ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await LicenseService.LockMediaQuotaAsync(db, m.TenantId, ct);
            var (photos, videos) = await LicenseService.MediaCaseCountsAsync(db, m.TenantId, ct);
            var already = await LicenseService.CaseHasMediaAsync(db, m.TenantId, c.Id, video is not null, ct);
            if (LicenseService.MediaBlocked(access, video is not null, already, photos, videos) is { } blocked)
                return blocked;
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, bytes, ct);
            var saved = RememberUpload(db, c, me, clock, id, stageKey, kind, bytes, relative, caption, visible, receipt: false, video is not null, queueVideo);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/attachments/{id}", new
            {
                saved.Id, saved.StageKey, saved.CreatedAt, saved.Caption, saved.VisibleToCustomer,
                ProcessingStatus = saved.ProcessingStatus,
            });
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, bytes, ct);

        var attachment = RememberUpload(db, c, me, clock, id, stageKey, kind, bytes, relative, caption, visible, receipt, video is not null, queueVideo);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/attachments/{id}", new
        {
            attachment.Id, attachment.StageKey, attachment.CreatedAt, attachment.Caption, attachment.VisibleToCustomer,
            ProcessingStatus = attachment.ProcessingStatus,
        });
    }

    private static CaseAttachment RememberUpload(ArteDbContext db, Case c, RequestUser me, IClock clock, Guid id, string stageKey,
        (string Type, string Ext) kind, byte[] bytes, string relative, string caption, bool visible, bool receipt, bool isVideo, bool queued)
    {
        var attachment = new CaseAttachment
        {
            Id = id, CaseId = c.Id, StageKey = stageKey, ContentType = kind.Type, SizeBytes = bytes.Length,
            StoragePath = relative.Replace('\\', '/'), Caption = caption.Length == 0 ? null : caption, VisibleToCustomer = visible,
            Purpose = receipt ? AttachmentPurposes.Receipt : AttachmentPurposes.Photo,
            ProcessingStatus = isVideo
                ? (queued ? MediaProcessingStatus.Processing : MediaProcessingStatus.Ready)
                : null,
            ProcessingUpdatedAt = isVideo ? clock.UtcNow : null,
            CreatedBy = me.RequiredUserId, CreatedAt = clock.UtcNow,
        };
        db.CaseAttachments.Add(attachment);
        if (!receipt) db.CaseEvents.Add(new CaseEvent
        {
            CaseId = c.Id, Type = "case.photo_added", ActorUserId = me.RequiredUserId, OccurredAt = attachment.CreatedAt,
            Data = System.Text.Json.JsonSerializer.SerializeToDocument(new { stage = stageKey, caption = attachment.Caption, video = isVideo }),
        });
        return attachment;
    }

    private static async Task<IResult> DownloadAsync(Guid id, RequestUser me, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var a = await db.CaseAttachments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Results.NotFound();
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == a.CaseId, ct);
        var m = me.RequiredMembership;
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        // Seeing the case via a service assignment must not open payment receipts by id.
        if (CaseServiceAccess.IsSensitiveAttachmentPurpose(a.Purpose) && !CaseServiceAccess.CanAccessSensitiveAttachment(m, c))
            return Results.NotFound();

        if (a.ProcessingStatus == MediaProcessingStatus.Processing)
            return Results.Problem(statusCode: 409, title: "فیلم در حال آماده‌سازی است.");
        if (a.ProcessingStatus == MediaProcessingStatus.Failed)
            return Results.Problem(statusCode: 409, title: "آماده‌سازی فیلم ناموفق بود؛ دوباره بارگذاری کنید.");

        var root = Root(config, env);
        var full = Path.GetFullPath(Path.Combine(root, a.StoragePath));
        // Containment check with a trailing separator, so a sibling folder such as "uploads-old" never matches "uploads".
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal) || !File.Exists(full)) return Results.NotFound();
        return Results.File(full, a.ContentType, enableRangeProcessing: a.ContentType.StartsWith("video/"));
    }

    public sealed record UpdatePhoto(bool? VisibleToCustomer, string? Caption);

    private static async Task<IResult> UpdateAsync(Guid id, UpdatePhoto req, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var a = await db.CaseAttachments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Results.NotFound();
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == a.CaseId, ct);
        var m = me.RequiredMembership;
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (CaseServiceAccess.IsSensitiveAttachmentPurpose(a.Purpose) && !CaseServiceAccess.CanAccessSensitiveAttachment(m, c))
            return Results.NotFound();
        if (!await MayMutateAttachmentAsync(db, m, c, a, ct))
            return Results.Problem(statusCode: 403, title: "فقط فرستنده عکس یا مدیر می‌تواند آن را تغییر دهد.");
        if (req.Caption is { Length: > 200 }) return Results.ValidationProblem(new Dictionary<string, string[]> { ["caption"] = ["حداکثر ۲۰۰ حرف."] });
        if (req.VisibleToCustomer is { } vis) a.VisibleToCustomer = vis;
        if (req.Caption is not null) a.Caption = string.IsNullOrWhiteSpace(req.Caption) ? null : req.Caption.Trim();
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { a.Id, a.StageKey, a.Caption, a.CreatedAt, a.VisibleToCustomer });
    }

    private static async Task<IResult> DeleteAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var a = await db.CaseAttachments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Results.NotFound();
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == a.CaseId, ct);
        var m = me.RequiredMembership;
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (CaseServiceAccess.IsSensitiveAttachmentPurpose(a.Purpose) && !CaseServiceAccess.CanAccessSensitiveAttachment(m, c))
            return Results.NotFound();
        // A wrongly uploaded video can be deleted by hand (soft delete). Nothing is ever deleted automatically.
        if (!await MayMutateAttachmentAsync(db, m, c, a, ct))
            return Results.Problem(statusCode: 403, title: "فقط فرستنده عکس یا مدیر می‌تواند آن را حذف کند.");
        a.DeletedAt = clock.UtcNow;
        a.DeletedBy = me.RequiredUserId;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
