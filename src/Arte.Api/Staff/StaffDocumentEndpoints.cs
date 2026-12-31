using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Staff;

/// <summary>
/// Identity papers and promissory notes of staff (doc 66 §6). The owner records them; the apprentice's senior may only look.
/// Anyone else gets 404. Every change and every file view is written to the document's history.
/// </summary>
public static class StaffDocumentEndpoints
{
    public sealed record DocumentPatch(long? AmountRials = null, string? Serial = null, DateOnly? HandedOn = null, string? HandedTo = null,
        DateOnly? ReturnedOn = null, string? ReturnedTo = null, string? Note = null, bool ClearReturn = false);

    public static void MapStaffDocuments(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/staff-documents").RequireTenant();
        g.MapGet("/people", PeopleAsync);
        g.MapGet("/", ListAsync);
        g.MapPost("/", UploadAsync);
        g.MapPatch("/{id:guid}", UpdateAsync);
        g.MapDelete("/{id:guid}", DeleteAsync);
        g.MapPost("/{id:guid}/restore", RestoreAsync);
        g.MapGet("/{id:guid}/file", FileAsync);
        g.MapGet("/{id:guid}/history", HistoryAsync);
    }

    private static bool IsOwner(Membership m) => m.Role == Roles.Owner;

    private static async Task<bool> MaySeeAsync(ArteDbContext db, Membership m, Guid membershipId, CancellationToken ct) =>
        await db.Memberships.AsNoTracking().Where(x => x.Id == membershipId && !x.IsSupport)
            .Select(x => new { x.Role, x.MentorId }).SingleOrDefaultAsync(ct)
        is { } person && (IsOwner(m) || (person.Role == Roles.Apprentice && person.MentorId == m.Id));

    private static IResult Forbidden() => Results.Problem(statusCode: 403, title: "فقط مالک می‌تواند مدارک را ثبت یا تغییر دهد.");

    private static void Log(ArteDbContext db, StaffDocument d, string type, Guid userId, DateTimeOffset at, string? detail = null) =>
        db.StaffDocumentEvents.Add(new StaffDocumentEvent
        {
            TenantId = d.TenantId, DocumentId = d.Id, Type = type, ActorUserId = userId, At = at,
            Detail = detail is { Length: > 500 } ? detail[..500] : detail,
        });

    private static async Task<IResult> PeopleAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var owner = IsOwner(m);
        return Results.Ok(await db.Memberships.AsNoTracking()
            .Where(x => !x.IsSupport && x.Id != m.Id && (owner || (x.Role == Roles.Apprentice && x.MentorId == m.Id)))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new { MembershipId = x.Id, Name = x.DisplayName ?? x.User!.Mobile, x.Role })
            .ToListAsync(ct));
    }

    private static async Task<IResult> ListAsync(Guid membershipId, bool? deleted, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        if (!await MaySeeAsync(db, m, membershipId, ct)) return Results.NotFound();
        var query = deleted == true && IsOwner(m)
            ? db.StaffDocuments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).Where(d => d.DeletedAt != null)
            : db.StaffDocuments.AsQueryable();
        var rows = await query.AsNoTracking().Where(d => d.MembershipId == membershipId)
            .OrderByDescending(d => d.CreatedAt).ToListAsync(ct);
        return Results.Ok(rows.Select(View));
    }

    private static object View(StaffDocument d) => new
    {
        d.Id, d.MembershipId, d.Kind, d.AmountRials, d.Serial, d.HandedOn, d.HandedTo, d.ReturnedOn, d.ReturnedTo, d.Note, d.CreatedAt, d.DeletedAt,
    };

    private static Dictionary<string, string[]> Validate(long? amount, string? serial, string? handedTo, string? returnedTo, string? note)
    {
        var errors = new Dictionary<string, string[]>();
        if (amount is <= 0 or > 1_000_000_000_000) errors["amountRials"] = ["مبلغ نامعتبر است."];
        if (serial is { Length: > 40 }) errors["serial"] = ["سریال حداکثر ۴۰ حرف."];
        if (handedTo is { Length: > 80 }) errors["handedTo"] = ["حداکثر ۸۰ حرف."];
        if (returnedTo is { Length: > 80 }) errors["returnedTo"] = ["حداکثر ۸۰ حرف."];
        if (note is { Length: > 500 }) errors["note"] = ["توضیح حداکثر ۵۰۰ حرف."];
        return errors;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<IResult> UploadAsync(HttpRequest request, RequestUser me, ArteDbContext db, IClock clock,
        IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        if (!IsOwner(m)) return Forbidden();
        var sizeFeature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = AttachmentEndpoints.MaxBytes + 64 * 1024;
        if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "فایلی ارسال نشده است.");
        var form = await request.ReadFormAsync(ct);

        if (!Guid.TryParse(form["membershipId"], out var membershipId) || !await MaySeeAsync(db, m, membershipId, ct)) return Results.NotFound();
        var kind = form["kind"].ToString();
        var serial = Clean(form["serial"]);
        var handedTo = Clean(form["handedTo"]);
        var note = Clean(form["note"]);
        long? amount = long.TryParse(form["amountRials"], System.Globalization.CultureInfo.InvariantCulture, out var a) ? a : null;
        DateOnly? handedOn = DateOnly.TryParseExact(form["handedOn"], "yyyy-MM-dd", out var on) ? on : null;

        var errors = Validate(amount, serial, handedTo, null, note);
        if (!StaffDocumentKinds.All.Contains(kind)) errors["kind"] = ["نوع مدرک نامعتبر است."];
        if (kind == StaffDocumentKinds.Safteh && amount is null) errors["amountRials"] = ["مبلغ سفته را وارد کنید."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "عکس مدرک را اضافه کنید.");
        if (file.Length > AttachmentEndpoints.MaxBytes) return Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است.");
        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (AttachmentEndpoints.Sniff(bytes) is not { } image)
            return Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP قابل بارگذاری است.");

        var id = Guid.CreateVersion7();
        var relative = Path.Combine(m.TenantId.ToString("N"), "staff", membershipId.ToString("N"), $"{id:N}.{image.Ext}");
        var full = Path.Combine(AttachmentEndpoints.Root(config, env), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, bytes, ct);

        var doc = new StaffDocument
        {
            Id = id, TenantId = m.TenantId, MembershipId = membershipId, Kind = kind, AmountRials = amount, Serial = serial,
            HandedOn = handedOn, HandedTo = handedTo, Note = note, StoragePath = relative.Replace('\\', '/'),
            ContentType = image.Type, CreatedBy = me.RequiredUserId, CreatedAt = clock.UtcNow,
        };
        db.StaffDocuments.Add(doc);
        Log(db, doc, "added", me.RequiredUserId, doc.CreatedAt, amount is null ? null : $"amount={amount}");
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/staff-documents/{id}", View(doc));
    }

    private static async Task<IResult> UpdateAsync(Guid id, DocumentPatch req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var d = await db.StaffDocuments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !await MaySeeAsync(db, me.RequiredMembership, d.MembershipId, ct)) return Results.NotFound();
        if (!IsOwner(me.RequiredMembership)) return Forbidden();
        var errors = Validate(req.AmountRials, req.Serial, req.HandedTo, req.ReturnedTo, req.Note);
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var before = $"amount={d.AmountRials} serial={d.Serial} handed={d.HandedOn:yyyy-MM-dd}/{d.HandedTo} returned={d.ReturnedOn:yyyy-MM-dd}/{d.ReturnedTo}";
        var wasReturned = d.ReturnedOn is not null;
        if (req.AmountRials is not null) d.AmountRials = req.AmountRials;
        if (req.Serial is not null) d.Serial = Clean(req.Serial);
        if (req.HandedOn is not null) d.HandedOn = req.HandedOn;
        if (req.HandedTo is not null) d.HandedTo = Clean(req.HandedTo);
        if (req.Note is not null) d.Note = Clean(req.Note);
        if (req.ReturnedOn is not null) d.ReturnedOn = req.ReturnedOn;
        if (req.ReturnedTo is not null) d.ReturnedTo = Clean(req.ReturnedTo);
        if (req.ClearReturn) { d.ReturnedOn = null; d.ReturnedTo = null; }
        var returnedNow = !wasReturned && d.ReturnedOn is not null;
        Log(db, d, returnedNow ? "returned" : "updated", me.RequiredUserId, clock.UtcNow, $"was {before}");
        await db.SaveChangesAsync(ct);
        return Results.Ok(View(d));
    }

    private static async Task<IResult> DeleteAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var d = await db.StaffDocuments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !await MaySeeAsync(db, me.RequiredMembership, d.MembershipId, ct)) return Results.NotFound();
        if (!IsOwner(me.RequiredMembership)) return Forbidden();
        d.DeletedAt = clock.UtcNow;
        d.DeletedBy = me.RequiredUserId;
        Log(db, d, "deleted", me.RequiredUserId, d.DeletedAt.Value);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RestoreAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        if (!IsOwner(me.RequiredMembership)) return Forbidden();
        var d = await db.StaffDocuments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, ct);
        if (d is null) return Results.NotFound();
        d.DeletedAt = null;
        d.DeletedBy = null;
        Log(db, d, "restored", me.RequiredUserId, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Results.Ok(View(d));
    }

    private static async Task<IResult> FileAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, HttpContext http,
        IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var d = await db.StaffDocuments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !await MaySeeAsync(db, me.RequiredMembership, d.MembershipId, ct)) return Results.NotFound();
        var full = Path.Combine(AttachmentEndpoints.Root(config, env), d.StoragePath);
        if (!File.Exists(full)) return Results.NotFound();
        Log(db, d, "viewed", me.RequiredUserId, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(full, d.ContentType);
    }

    private static async Task<IResult> HistoryAsync(Guid id, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var d = await db.StaffDocuments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !await MaySeeAsync(db, me.RequiredMembership, d.MembershipId, ct)) return Results.NotFound();
        var rows = await db.StaffDocumentEvents.AsNoTracking().Where(e => e.DocumentId == id)
            .OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(100).ToListAsync(ct);
        var userIds = rows.Select(r => r.ActorUserId).Distinct().ToList();
        var names = await db.Memberships.AsNoTracking().Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, Name = x.DisplayName ?? x.User!.Mobile }).ToDictionaryAsync(x => x.UserId, x => x.Name, ct);
        return Results.Ok(rows.Select(r => new { r.Type, r.At, r.Detail, By = names.GetValueOrDefault(r.ActorUserId) }));
    }
}
