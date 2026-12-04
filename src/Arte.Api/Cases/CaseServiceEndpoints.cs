using System.Text.Json;
using Arte.Api.Security;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

public static class CaseServiceEndpoints
{
    public sealed record CreateService(string? Title, string? Description, long? AgreedPriceRials);
    public sealed record PatchService(string? Title, string? Description, long? AgreedPriceRials, short? ProgressPercent, bool? ChecklistEnabled, JsonElement? Checklist, uint? Version);
    public sealed record AssignServices(Guid[]? MembershipIds);
    public sealed record UnassignService(Guid MembershipId);
    public sealed record ServiceStatus(string? Status, string? Reason, uint? Version);
    public sealed record RecordPerformer(Guid MembershipId, string? WorkNote);
    public sealed record VoidPerformer(string? Reason);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> WorkerTargets = new(StringComparer.Ordinal)
    {
        CaseServiceStatuses.Ready, CaseServiceStatuses.InProgress, CaseServiceStatuses.AwaitingReview,
        CaseServiceStatuses.WaitingPart, CaseServiceStatuses.WaitingCustomer, CaseServiceStatuses.Paused,
    };

    public static void MapCaseServices(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/cases/{caseId:guid}/services").RequireTenant();

        g.MapGet("/", ListAsync);
        g.MapPost("/", CreateAsync);
        g.MapGet("/{serviceId:guid}", DetailAsync);
        g.MapPatch("/{serviceId:guid}", PatchAsync);
        g.MapPost("/{serviceId:guid}/assign", AssignAsync).RequirePermission(Permissions.CasesAssign);
        g.MapPost("/{serviceId:guid}/unassign", UnassignAsync).RequirePermission(Permissions.CasesAssign);
        g.MapPost("/{serviceId:guid}/status", SetStatusAsync);
        g.MapPost("/{serviceId:guid}/performers", RecordPerformerAsync);
        g.MapPost("/{serviceId:guid}/performers/{performerId:guid}/void", VoidPerformerAsync);
    }

    private static async Task<IResult> ListAsync(Guid caseId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();

        var visible = await CaseServiceAccess.VisibleServiceIdsOnCaseAsync(db, me.RequiredMembership, c, ct);
        if (visible.Count == 0) return Results.Ok(Array.Empty<object>());

        var services = await db.CaseServices.AsNoTracking()
            .Where(s => s.CaseId == caseId && visible.Contains(s.Id))
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt)
            .ToListAsync(ct);

        var ids = services.Select(s => s.Id).ToList();
        var assignees = await ActiveAssigneesByService(db, ids, ct);
        var performers = await ActivePerformersByService(db, ids, ct);
        var m = me.RequiredMembership;
        var showPrice = CaseServiceAccess.CanSeeServicePrice(m);
        var myAssigned = await MyAssignedServiceIds(db, m.Id, ids, ct);

        return Results.Ok(services.Select(s => MapListItem(s, assignees, performers, m, c, showPrice, myAssigned.Contains(s.Id))));
    }

    private static async Task<IResult> CreateAsync(Guid caseId, CreateService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        if (!m.Has(Permissions.CasesCreate) && !m.Has(Permissions.CasesAssign))
            return Results.Problem(statusCode: 403, title: "اجازه ثبت خدمت را ندارید.");

        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var title = req.Title?.Trim() ?? "";
        if (title.Length is 0 or > 120)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["عنوان خدمت لازم است (حداکثر ۱۲۰ حرف)."] });
        if (req.Description is { Length: > 2000 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["description"] = ["حداکثر ۲۰۰۰ حرف."] });
        if (req.AgreedPriceRials is < 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["agreedPriceRials"] = ["مبلغ نامعتبر است."] });

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        var sort = (await db.CaseServices.Where(s => s.CaseId == caseId).Select(s => (int?)s.SortOrder).MaxAsync(ct) ?? -1) + 1;
        var svc = new CaseService
        {
            TenantId = c.TenantId,
            CaseId = caseId,
            Title = title,
            Description = NullIfEmpty(req.Description),
            AgreedPriceRials = req.AgreedPriceRials,
            SortOrder = sort,
            CreatedAt = now,
            CreatedBy = userId,
            UpdatedAt = now,
        };
        db.CaseServices.Add(svc);
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Created, userId, now, new { svc.Title, svc.AgreedPriceRials });
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = CaseEventTypes.Updated, ActorUserId = userId, OccurredAt = now,
            Data = JsonSerializer.SerializeToDocument(new { serviceCreated = svc.Title }, JsonOptions),
        });

        return await SaveServiceOr409(db, ct, async () =>
        {
            var assignees = await ActiveAssigneesByService(db, [svc.Id], ct);
            var performers = await ActivePerformersByService(db, [svc.Id], ct);
            var showPrice = CaseServiceAccess.CanSeeServicePrice(m);
            return Results.Created($"/api/v1/cases/{caseId}/services/{svc.Id}",
                MapListItem(svc, assignees, performers, m, c, showPrice, hasAssign: false));
        });
    }

    private static async Task<IResult> DetailAsync(Guid caseId, Guid serviceId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();

        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, me.RequiredMembership.Id, serviceId, ct);
        if (!CaseServiceAccess.CanSeeService(me.RequiredMembership, c, hasAssign)) return Results.NotFound();

        return Results.Ok(await BuildServiceDetail(db, c, svc, me.RequiredMembership, hasAssign, ct));
    }

    private static async Task<IResult> PatchAsync(Guid caseId, Guid serviceId, PatchService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        var canManage = CaseServiceAccess.CanManageServices(m) || m.Has(Permissions.CasesAssign);
        var canWork = CaseServiceAccess.CanWorkOnService(m, c, hasAssign);
        if (!canManage && !canWork) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (req.Version is { } ver && ver != svc.Version)
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");

        var errors = new Dictionary<string, string[]>();
        if (req.Title is not null && (req.Title.Trim().Length is 0 or > 120)) errors["title"] = ["عنوان نامعتبر است."];
        if (req.Description is { Length: > 2000 }) errors["description"] = ["حداکثر ۲۰۰۰ حرف."];
        if (req.AgreedPriceRials is < 0) errors["agreedPriceRials"] = ["مبلغ نامعتبر است."];
        if (req.ProgressPercent is < 0 or > 100) errors["progressPercent"] = ["پیشرفت باید بین ۰ تا ۱۰۰ باشد."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        if (!canManage && (req.Title is not null || req.Description is not null || req.AgreedPriceRials is not null
                           || req.ChecklistEnabled is not null || req.Checklist is not null))
            return Results.Problem(statusCode: 403, title: "فقط مسئول می‌تواند جزئیات خدمت را ویرایش کند.");

        var changed = new Dictionary<string, object?>();
        if (canManage)
        {
            if (req.Title is not null) { svc.Title = req.Title.Trim(); changed["title"] = svc.Title; }
            if (req.Description is not null) { svc.Description = NullIfEmpty(req.Description); changed["description"] = svc.Description; }
            if (req.AgreedPriceRials is not null) { svc.AgreedPriceRials = req.AgreedPriceRials; changed["agreedPriceRials"] = svc.AgreedPriceRials; }
            if (req.ChecklistEnabled is not null) { svc.ChecklistEnabled = req.ChecklistEnabled.Value; changed["checklistEnabled"] = svc.ChecklistEnabled; }
            if (req.Checklist is not null) { svc.Checklist = JsonSerializer.SerializeToDocument(req.Checklist.Value, JsonOptions); changed["checklist"] = true; }
        }
        if (req.ProgressPercent is not null) { svc.ProgressPercent = req.ProgressPercent.Value; changed["progressPercent"] = svc.ProgressPercent; }

        if (changed.Count == 0)
            return Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct));

        var now = clock.UtcNow;
        svc.UpdatedAt = now;
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Updated, me.RequiredUserId, now, changed);

        return await SaveServiceOr409(db, ct, async () => Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct)));
    }

    private static async Task<IResult> AssignAsync(Guid caseId, Guid serviceId, AssignServices req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var ids = (req.MembershipIds ?? []).Distinct().ToArray();
        if (ids.Length > 20) return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipIds"] = ["حداکثر ۲۰ نفر."] });
        foreach (var mid in ids)
            if (!await db.Memberships.AnyAsync(m => m.Id == mid && m.IsActive, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipIds"] = ["همکار نامعتبر است."] });

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        var active = await db.CaseServiceAssignments.Where(a => a.CaseServiceId == serviceId && a.UnassignedAt == null).ToListAsync(ct);
        var want = ids.ToHashSet();
        foreach (var a in active.Where(a => !want.Contains(a.MembershipId)))
        {
            a.UnassignedAt = now;
            a.UnassignedBy = userId;
            AddServiceEvent(db, c, svc, CaseServiceEventTypes.Unassigned, userId, now, new { a.MembershipId });
        }
        foreach (var mid in ids)
        {
            if (active.Any(a => a.MembershipId == mid && a.UnassignedAt is null)) continue;
            db.CaseServiceAssignments.Add(new CaseServiceAssignment
            {
                TenantId = c.TenantId, CaseServiceId = serviceId, MembershipId = mid, AssignedAt = now, AssignedBy = userId,
            });
            AddServiceEvent(db, c, svc, CaseServiceEventTypes.Assigned, userId, now, new { MembershipId = mid });
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> UnassignAsync(Guid caseId, Guid serviceId, UnassignService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        var a = await db.CaseServiceAssignments.SingleOrDefaultAsync(x =>
            x.CaseServiceId == serviceId && x.MembershipId == req.MembershipId && x.UnassignedAt == null, ct);
        if (a is null) return Results.NotFound();
        var now = clock.UtcNow;
        a.UnassignedAt = now;
        a.UnassignedBy = me.RequiredUserId;
        var svc = await db.CaseServices.AsNoTracking().SingleAsync(s => s.Id == serviceId, ct);
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Unassigned, me.RequiredUserId, now, new { req.MembershipId });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetStatusAsync(Guid caseId, Guid serviceId, ServiceStatus req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        var status = req.Status?.Trim() ?? "";
        if (!CaseServiceStatuses.All.Contains(status))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["وضعیت نامعتبر است."] });
        if (req.Version is { } ver && ver != svc.Version)
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");

        var reason = req.Reason?.Trim();
        if (status == CaseServiceStatuses.Cancelled && string.IsNullOrEmpty(reason))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["برای لغو خدمت دلیل لازم است."] });
        if (reason is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل حداکثر ۵۰۰ حرف."] });

        if (!CanTransition(m, c, svc, status, hasAssign, out var deny))
            return Results.Problem(statusCode: 403, title: deny ?? "این تغییر وضعیت مجاز نیست.");

        if (status == svc.Status) return Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct));

        var from = svc.Status;
        var now = clock.UtcNow;
        svc.Status = status;
        svc.UpdatedAt = now;
        var type = status == CaseServiceStatuses.Cancelled ? CaseServiceEventTypes.Cancelled : CaseServiceEventTypes.StatusChanged;
        AddServiceEvent(db, c, svc, type, me.RequiredUserId, now, new { From = from, To = status, Reason = reason });

        return await SaveServiceOr409(db, ct, async () => Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct)));
    }

    private static bool CanTransition(Membership m, Case c, CaseService svc, string to, bool hasAssign, out string? deny)
    {
        deny = null;
        var from = svc.Status;
        if (from == to) return true;

        var supervisor = m.Has(Permissions.CasesCreate) || m.Has(Permissions.CasesAssign);
        var worker = CaseServiceAccess.CanWorkOnService(m, c, hasAssign);

        if (to == CaseServiceStatuses.Cancelled)
            return supervisor ? true : Deny("فقط مسئول می‌تواند خدمت را لغو کند.", out deny);

        if (to == CaseServiceStatuses.Approved)
        {
            if (!supervisor) return Deny("تأیید خدمت فقط برای مسئول است.", out deny);
            return from == CaseServiceStatuses.AwaitingReview ? true : Deny("فقط از «منتظر بررسی» می‌توان تأیید کرد.", out deny);
        }

        if (to == CaseServiceStatuses.ReturnedForFix)
        {
            if (!supervisor) return Deny("برگشت برای اصلاح فقط برای مسئول است.", out deny);
            return from == CaseServiceStatuses.Approved ? true : Deny("فقط خدمت تأییدشده را می‌توان برگرداند.", out deny);
        }

        if (!worker) return Deny("اجازه تغییر وضعیت این خدمت را ندارید.", out deny);

        if (from == CaseServiceStatuses.ReturnedForFix && to == CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.Registered && to is CaseServiceStatuses.Ready or CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.Ready && to == CaseServiceStatuses.InProgress) return true;
        if (from == CaseServiceStatuses.InProgress && to == CaseServiceStatuses.AwaitingReview) return true;
        if (WorkerTargets.Contains(to) && from is CaseServiceStatuses.InProgress or CaseServiceStatuses.Ready
            or CaseServiceStatuses.Registered or CaseServiceStatuses.WaitingPart or CaseServiceStatuses.WaitingCustomer
            or CaseServiceStatuses.Paused)
            return true;

        return Deny("این تغییر وضعیت در جریان کار مجاز نیست.", out deny);
    }

    private static bool Deny(string msg, out string? deny) { deny = msg; return false; }

    private static async Task<IResult> RecordPerformerAsync(Guid caseId, Guid serviceId, RecordPerformer req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        var self = req.MembershipId == m.Id;
        var allowed = m.Has(Permissions.CasesCreate) || m.Has(Permissions.CasesAssign)
            || (self && CaseServiceAccess.CanWorkOnService(m, c, hasAssign));
        if (!allowed) return Results.Problem(statusCode: 403, title: "اجازه ثبت انجام‌دهنده را ندارید.");
        if (!await db.Memberships.AnyAsync(x => x.Id == req.MembershipId && x.IsActive, ct))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipId"] = ["همکار نامعتبر است."] });
        if (req.WorkNote is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["workNote"] = ["حداکثر ۵۰۰ حرف."] });

        var now = clock.UtcNow;
        var row = new CaseServicePerformer
        {
            TenantId = c.TenantId, CaseServiceId = serviceId, MembershipId = req.MembershipId,
            WorkNote = NullIfEmpty(req.WorkNote), RecordedAt = now, RecordedBy = me.RequiredUserId,
        };
        db.CaseServicePerformers.Add(row);
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.PerformerRecorded, me.RequiredUserId, now,
            new { req.MembershipId, req.WorkNote });
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/cases/{caseId}/services/{serviceId}/performers/{row.Id}",
            new { row.Id, row.MembershipId, row.WorkNote, row.RecordedAt });
    }

    private static async Task<IResult> VoidPerformerAsync(Guid caseId, Guid serviceId, Guid performerId, VoidPerformer req,
        RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        if (!m.Has(Permissions.CasesCreate) && !m.Has(Permissions.CasesAssign))
            return Results.Problem(statusCode: 403, title: "اجازه ابطال انجام‌دهنده را ندارید.");
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var p = await db.CaseServicePerformers.SingleOrDefaultAsync(x => x.Id == performerId && x.CaseServiceId == serviceId, ct);
        if (p is null || p.VoidedAt is not null) return Results.NotFound();
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل ابطال لازم است (حداکثر ۵۰۰ حرف)."] });
        var now = clock.UtcNow;
        p.VoidedAt = now;
        p.VoidedBy = me.RequiredUserId;
        p.VoidReason = reason;
        var svc = await db.CaseServices.AsNoTracking().SingleAsync(s => s.Id == serviceId, ct);
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.PerformerVoided, me.RequiredUserId, now,
            new { p.MembershipId, Reason = reason });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    internal static async Task<object> BuildServicesForCaseDetail(ArteDbContext db, Case c, Membership m, CancellationToken ct)
    {
        var visible = await CaseServiceAccess.VisibleServiceIdsOnCaseAsync(db, m, c, ct);
        if (visible.Count == 0) return Array.Empty<object>();

        var services = await db.CaseServices.AsNoTracking()
            .Where(s => s.CaseId == c.Id && visible.Contains(s.Id))
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt)
            .ToListAsync(ct);
        var ids = services.Select(s => s.Id).ToList();
        var assignees = await ActiveAssigneesByService(db, ids, ct);
        var performers = await ActivePerformersByService(db, ids, ct);
        var showPrice = CaseServiceAccess.CanSeeServicePrice(m);
        var myAssigned = await MyAssignedServiceIds(db, m.Id, ids, ct);
        return services.Select(s => MapListItem(s, assignees, performers, m, c, showPrice, myAssigned.Contains(s.Id))).ToList();
    }

    private static async Task<object> BuildServiceDetail(ArteDbContext db, Case c, CaseService svc, Membership m, bool hasAssign, CancellationToken ct)
    {
        var assignees = await ActiveAssigneesByService(db, [svc.Id], ct);
        var performers = await ActivePerformersByService(db, [svc.Id], ct);
        var showPrice = CaseServiceAccess.CanSeeServicePrice(m);
        var eventsRaw = await db.CaseServiceEvents.AsNoTracking()
            .Where(e => e.CaseServiceId == svc.Id)
            .OrderByDescending(e => e.Id)
            .Take(100)
            .ToListAsync(ct);
        var events = eventsRaw.Select(e => new { e.Id, e.Type, e.OccurredAt, Data = e.Data?.RootElement }).ToList();
        var assignments = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => a.CaseServiceId == svc.Id)
            .OrderByDescending(a => a.AssignedAt)
            .Take(50)
            .ToListAsync(ct);
        var allPerformers = await db.CaseServicePerformers.AsNoTracking()
            .Where(p => p.CaseServiceId == svc.Id)
            .OrderByDescending(p => p.RecordedAt)
            .Take(50)
            .ToListAsync(ct);
        var memIds = assignments.Select(a => a.MembershipId)
            .Concat(allPerformers.Select(p => p.MembershipId)).Distinct().ToList();
        var names = await MemberNames(db, memIds, ct);

        return new
        {
            svc.Id, svc.Title, svc.Description,
            AgreedPriceRials = showPrice ? svc.AgreedPriceRials : null,
            svc.Status, svc.ProgressPercent, svc.SortOrder, svc.ChecklistEnabled,
            Checklist = svc.Checklist?.RootElement,
            svc.Version, svc.CreatedAt, svc.UpdatedAt,
            ActiveAssignees = assignees.GetValueOrDefault(svc.Id) ?? [],
            ActivePerformers = performers.GetValueOrDefault(svc.Id) ?? [],
            Access = ServiceAccessFlags(m, c, hasAssign),
            Events = events,
            Assignments = assignments.Select(a => new
            {
                a.Id, a.MembershipId, Name = names.GetValueOrDefault(a.MembershipId),
                a.AssignedAt, a.UnassignedAt, a.IsActive,
            }),
            Performers = allPerformers.Select(p => new
            {
                p.Id, p.MembershipId, Name = names.GetValueOrDefault(p.MembershipId),
                p.WorkNote, p.RecordedAt, p.VoidedAt, p.VoidReason, p.IsActive,
            }),
        };
    }

    private static object ServiceAccessFlags(Membership m, Case c, bool hasAssign) => new
    {
        CanManage = CaseServiceAccess.CanManageServices(m) || m.Has(Permissions.CasesAssign),
        CanWork = CaseServiceAccess.CanWorkOnService(m, c, hasAssign),
        CanAssign = m.Has(Permissions.CasesAssign),
        CanSeePrice = CaseServiceAccess.CanSeeServicePrice(m),
    };

    private static object MapListItem(CaseService s, Dictionary<Guid, List<object>> assignees, Dictionary<Guid, List<object>> performers,
        Membership m, Case c, bool showPrice, bool hasAssign)
    {
        return new
        {
            s.Id, s.Title, s.Description,
            AgreedPriceRials = showPrice ? s.AgreedPriceRials : null,
            s.Status, s.ProgressPercent, s.SortOrder, s.Version,
            ActiveAssignees = assignees.GetValueOrDefault(s.Id) ?? [],
            ActivePerformers = performers.GetValueOrDefault(s.Id) ?? [],
            Access = ServiceAccessFlags(m, c, hasAssign),
        };
    }

    private static async Task<Dictionary<Guid, List<object>>> ActiveAssigneesByService(ArteDbContext db, List<Guid> serviceIds, CancellationToken ct)
    {
        if (serviceIds.Count == 0) return [];
        var rows = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => serviceIds.Contains(a.CaseServiceId) && a.UnassignedAt == null)
            .ToListAsync(ct);
        var names = await MemberNames(db, rows.Select(r => r.MembershipId).Distinct().ToList(), ct);
        return rows.GroupBy(r => r.CaseServiceId).ToDictionary(g => g.Key, g => g.Select(a => (object)new
        {
            a.MembershipId, Name = names.GetValueOrDefault(a.MembershipId),
        }).ToList());
    }

    private static async Task<Dictionary<Guid, List<object>>> ActivePerformersByService(ArteDbContext db, List<Guid> serviceIds, CancellationToken ct)
    {
        if (serviceIds.Count == 0) return [];
        var rows = await db.CaseServicePerformers.AsNoTracking()
            .Where(p => serviceIds.Contains(p.CaseServiceId) && p.VoidedAt == null)
            .ToListAsync(ct);
        var names = await MemberNames(db, rows.Select(r => r.MembershipId).Distinct().ToList(), ct);
        return rows.GroupBy(r => r.CaseServiceId).ToDictionary(g => g.Key, g => g.Select(p => (object)new
        {
            p.MembershipId, Name = names.GetValueOrDefault(p.MembershipId), p.WorkNote, p.RecordedAt,
        }).ToList());
    }

    private static Task<Dictionary<Guid, string>> MemberNames(ArteDbContext db, List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : db.Memberships.AsNoTracking().Where(m => ids.Contains(m.Id))
                .Select(m => new { m.Id, Name = m.DisplayName ?? m.User!.Mobile })
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    private static void AddServiceEvent(ArteDbContext db, Case c, CaseService svc, string type, Guid actor, DateTimeOffset at, object data) =>
        db.CaseServiceEvents.Add(new CaseServiceEvent
        {
            TenantId = c.TenantId, CaseServiceId = svc.Id, CaseId = c.Id, Type = type, ActorUserId = actor, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, JsonOptions),
        });

    private static async Task<IResult> SaveServiceOr409(ArteDbContext db, CancellationToken ct, Func<Task<IResult>> ok)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");
        }
        return await ok();
    }

    private static async Task<HashSet<Guid>> MyAssignedServiceIds(ArteDbContext db, Guid membershipId, List<Guid> serviceIds, CancellationToken ct)
    {
        if (serviceIds.Count == 0) return [];
        var list = await db.CaseServiceAssignments.AsNoTracking()
            .Where(a => a.MembershipId == membershipId && a.UnassignedAt == null && serviceIds.Contains(a.CaseServiceId))
            .Select(a => a.CaseServiceId)
            .ToListAsync(ct);
        return list.ToHashSet();
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>True when any non-cancelled service on the case still blocks delivery.</summary>
    public static Task<bool> AnyServiceBlocksDeliveryAsync(ArteDbContext db, Guid caseId, CancellationToken ct) =>
        db.CaseServices.AsNoTracking()
            .AnyAsync(s => s.CaseId == caseId && CaseServiceStatuses.BlocksDelivery(s.Status), ct);
}