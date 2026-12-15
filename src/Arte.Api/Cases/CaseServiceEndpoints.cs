using System.Text.Json;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Surveys;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

public static class CaseServiceEndpoints
{
    private const long MaxRials = 100_000_000_000;

    public sealed record CreateService(string? Title, string? Description, long? AgreedPriceRials, string? CatalogKey = null, Guid? CatalogItemId = null);
    public sealed record CreateServices(List<CreateService>? Services);
    public sealed record PatchService(string? Title, string? Description, long? AgreedPriceRials, short? ProgressPercent, bool? ChecklistEnabled, JsonElement? Checklist, uint? Version, string? CatalogKey = null, bool ClearCatalogKey = false);
    public sealed record AssignServices(Guid[]? MembershipIds);
    /// <summary>Doc 59 §7: assign every non-cancelled service on the case to one membership.</summary>
    public sealed record AssignAllServices(Guid MembershipId);
    public sealed record UnassignService(Guid MembershipId);
    public sealed record ServiceStatus(string? Status, string? Reason, uint? Version, string? ItemsAction = null);
    public sealed record RestoreService(uint? Version);
    public sealed record RecordPerformer(Guid MembershipId, string? WorkNote);
    public sealed record MyServiceNote(string? WorkNote);
    public sealed record VoidPerformer(string? Reason);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapCaseServices(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/cases/{caseId:guid}/services").RequireTenant();

        g.MapGet("/", ListAsync);
        g.MapPost("/", CreateAsync);
        g.MapPost("/batch", CreateBatchAsync);
        g.MapGet("/assignable", AssignableAsync);
        g.MapPost("/assign-all", AssignAllAsync);
        g.MapGet("/{serviceId:guid}", DetailAsync);
        g.MapPatch("/{serviceId:guid}", PatchAsync);
        g.MapPost("/{serviceId:guid}/assign", AssignAsync);
        g.MapPost("/{serviceId:guid}/unassign", UnassignAsync);
        g.MapPost("/{serviceId:guid}/status", SetStatusAsync);
        g.MapPost("/{serviceId:guid}/restore", RestoreAsync);
        g.MapPost("/{serviceId:guid}/performers", RecordPerformerAsync);
        g.MapPut("/{serviceId:guid}/my-note", SetMyNoteAsync);
        g.MapPost("/{serviceId:guid}/performers/{performerId:guid}/void", VoidPerformerAsync);

        app.MapWarrantyPay();
    }

    private static Task<Case?> FindCaseAsync(ArteDbContext db, Guid caseId, bool track, CancellationToken ct)
    {
        IQueryable<Case> q = track ? db.Cases : db.Cases.AsNoTracking();
        return q.SingleOrDefaultAsync(x => x.Id == caseId, ct);
    }

    private static async Task<IResult> ListAsync(Guid caseId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        return Results.Ok(await BuildServicesForCaseDetail(db, c, me.RequiredMembership, ct));
    }

    /// <summary>Staff who can be assigned to a service or recorded as its performer; for the coordinator who lacks cases.assign.</summary>
    private static async Task<IResult> AssignableAsync(Guid caseId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c)) return Results.Problem(statusCode: 403, title: "اجازه تخصیص خدمت را ندارید.");
        return Results.Ok(await db.Memberships.AsNoTracking()
            .Where(x => x.IsActive && (x.Role == Roles.Owner || x.Permissions.Contains(Permissions.CasesWork)))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new { x.Id, Name = x.DisplayName ?? x.User!.Mobile, x.Role })
            .ToListAsync(ct));
    }

    private static async Task<IResult> CreateAsync(Guid caseId, CreateService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, true, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        // Seeing the case (even by a service assignment) is not enough: only the coordinator or a supervisor adds services.
        if (!CaseServiceAccess.CanAddService(m, c))
            return Results.Problem(statusCode: 403, title: "اجازه ثبت خدمت را ندارید.");

        var (added, errors) = await AddServiceAsync(db, c, req, me.RequiredUserId, clock.UtcNow, ct);
        if (errors is not null || added is null) return Results.ValidationProblem(errors ?? new Dictionary<string, string[]>());
        var svc = added;

        return await SaveServiceOr409(db, ct, async () =>
        {
            var assignees = await ActiveAssigneesByService(db, [svc.Id], ct);
            var performers = await ActivePerformersByService(db, [svc.Id], m, ct);
            return Results.Created($"/api/v1/cases/{caseId}/services/{svc.Id}",
                MapFull(svc, assignees, performers, m, c, hasAssign: false));
        });
    }

    /// <summary>Several services at once, typically picked from the shop's labor list (doc 45 §4). All or nothing.</summary>
    private static async Task<IResult> CreateBatchAsync(Guid caseId, CreateServices req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, true, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanAddService(m, c))
            return Results.Problem(statusCode: 403, title: "اجازه ثبت خدمت را ندارید.");
        if (req.Services is not { Count: > 0 and <= 20 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["services"] = ["دست‌کم یک خدمت (حداکثر ۲۰)."] });

        var now = clock.UtcNow;
        var created = new List<CaseService>();
        for (var i = 0; i < req.Services.Count; i++)
        {
            var (svc, errors) = await AddServiceAsync(db, c, req.Services[i], me.RequiredUserId, now, ct);
            if (errors is not null || svc is null)
                return Results.ValidationProblem((errors ?? new Dictionary<string, string[]>()).ToDictionary(e => $"services[{i}].{e.Key}", e => e.Value));
            created.Add(svc);
        }

        return await SaveServiceOr409(db, ct, async () =>
        {
            var ids = created.Select(s => s.Id).ToList();
            var assignees = await ActiveAssigneesByService(db, ids, ct);
            var performers = await ActivePerformersByService(db, ids, m, ct);
            return Results.Ok(created.Select(s => MapFull(s, assignees, performers, m, c, hasAssign: false)).ToList());
        });
    }

    /// <summary>
    /// Validates and adds one service (not saved). With <see cref="CreateService.CatalogItemId"/> the title and price come
    /// from the shop's labor list and the invoice labor line keeps that catalog link. The title joins the requested list.
    /// </summary>
    private static async Task<(CaseService? Service, Dictionary<string, string[]>? Errors)> AddServiceAsync(
        ArteDbContext db, Case c, CreateService req, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        static Dictionary<string, string[]> Err(string k, string v) => new() { [k] = [v] };

        CatalogItem? catalogItem = null;
        if (req.CatalogItemId is { } cid)
        {
            catalogItem = await db.CatalogItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cid, ct);
            if (catalogItem is null || !catalogItem.IsActive || catalogItem.Kind == ItemKinds.Part)
                return (null, Err("catalogItemId", "اجرت انتخاب‌شده در فهرست قیمت پیدا نشد یا غیرفعال است."));
        }

        var catalogKey = CaseServicePay.NormalizeCatalogKey(req.CatalogKey, out var catalogErr);
        if (catalogErr is not null) return (null, Err("catalogKey", catalogErr));
        var title = req.Title?.Trim() ?? "";
        if (title.Length == 0 && catalogItem is not null) title = catalogItem.Title.Trim();
        if (title.Length == 0 && catalogKey is not null)
            title = Arte.Core.Tenancy.ServiceCatalog.ByKey[catalogKey].TitleFa;
        if (title.Length is 0 or > 120)
            return (null, Err("title", "عنوان خدمت لازم است (حداکثر ۱۲۰ حرف)."));
        if (req.Description is { Length: > 2000 }) return (null, Err("description", "حداکثر ۲۰۰۰ حرف."));
        var price = req.AgreedPriceRials ?? (catalogItem is { DefaultPriceRials: > 0 } ? (long?)catalogItem.DefaultPriceRials : null);
        if (price is < 0 or > MaxRials) return (null, Err("agreedPriceRials", "مبلغ نامعتبر است."));
        catalogKey ??= CaseServicePay.TryResolveCatalogKeyFromTitle(title);

        // A cancelled service with the same title comes back instead of a duplicate row.
        var cancelled = await db.CaseServices
            .Where(s => s.CaseId == c.Id && s.Title == title && s.Status == CaseServiceStatuses.Cancelled)
            .OrderByDescending(s => s.UpdatedAt).FirstOrDefaultAsync(ct);
        if (cancelled is not null)
        {
            if (req.AgreedPriceRials is not null || catalogItem is not null) cancelled.AgreedPriceRials = price;
            await CaseServiceLifecycle.RestoreAsync(db, c, cancelled, "service_add", userId, now, ct);
            return (cancelled, null);
        }
        if (db.CaseServices.Local.Any(s => s.CaseId == c.Id && s.Title == title && s.Status != CaseServiceStatuses.Cancelled)
            || await db.CaseServices.AnyAsync(s => s.CaseId == c.Id && s.Title == title && s.Status != CaseServiceStatuses.Cancelled, ct))
            return (null, Err("title", $"خدمت «{title}» قبلاً روی این پرونده ثبت شده است."));

        var sortDb = await db.CaseServices.Where(s => s.CaseId == c.Id).Select(s => (int?)s.SortOrder).MaxAsync(ct) ?? -1;
        var sortLocal = db.CaseServices.Local.Where(s => s.CaseId == c.Id).Select(s => (int?)s.SortOrder).Max() ?? -1;
        var svc = new CaseService
        {
            TenantId = c.TenantId,
            CaseId = c.Id,
            Title = title,
            CatalogKey = catalogKey,
            WorkflowTemplateKey = ServiceWorkflowTemplates.ResolveForCatalogKey(catalogKey),
            Description = NullIfEmpty(req.Description),
            AgreedPriceRials = price,
            SortOrder = Math.Max(sortDb, sortLocal) + 1,
            CreatedAt = now,
            CreatedBy = userId,
            UpdatedAt = now,
        };
        db.CaseServices.Add(svc);
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Created, userId, now, new { svc.Title, svc.CatalogKey, svc.AgreedPriceRials, CatalogItemId = catalogItem?.Id });
        CaseServiceLifecycle.AddRequestedTitle(c, svc.Title);
        CaseServiceLifecycle.AddCaseEvent(db, c, CaseEventTypes.ServiceAdded, userId, now, new { svc.Title, Source = catalogItem is null ? "manual" : "catalog" });
        if (svc.AgreedPriceRials is > 0)
        {
            var labor = await CaseServiceInvoiceSync.SyncPrimaryLaborAsync(db, c, svc, userId, now, ct);
            if (labor is not null && catalogItem is not null) labor.CatalogItemId = catalogItem.Id;
        }
        return (svc, null);
    }

    private static async Task<IResult> DetailAsync(Guid caseId, Guid serviceId, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();

        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, me.RequiredMembership.Id, serviceId, ct);
        // Another technician's service: not even its existence beyond the case summary.
        if (!CaseServiceAccess.CanSeeService(me.RequiredMembership, c, hasAssign)) return Results.NotFound();

        return Results.Ok(await BuildServiceDetail(db, c, svc, me.RequiredMembership, hasAssign, ct));
    }

    private static async Task<IResult> PatchAsync(Guid caseId, Guid serviceId, PatchService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        var canManage = CaseServiceAccess.CanManageOnCase(m, c);
        var canWork = CaseServiceAccess.CanWorkOnService(m, c, hasAssign);
        if (!canManage && !canWork) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (req.Version is { } ver && ver != svc.Version)
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");

        var errors = new Dictionary<string, string[]>();
        if (req.Title is not null && (req.Title.Trim().Length is 0 or > 120)) errors["title"] = ["عنوان نامعتبر است."];
        if (req.Description is { Length: > 2000 }) errors["description"] = ["حداکثر ۲۰۰۰ حرف."];
        if (req.AgreedPriceRials is < 0 or > MaxRials) errors["agreedPriceRials"] = ["مبلغ نامعتبر است."];
        if (req.ProgressPercent is < 0 or > 100) errors["progressPercent"] = ["پیشرفت باید بین ۰ تا ۱۰۰ باشد."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        // Assigned technician may update progress on their service; title/description/price stay manager-only.
        if (!canManage && (req.Title is not null || req.Description is not null
                           || req.ChecklistEnabled is not null || req.Checklist is not null
                           || req.CatalogKey is not null || req.ClearCatalogKey
                           || req.AgreedPriceRials is not null))
            return Results.Problem(statusCode: 403, title: "فقط مسئول می‌تواند جزئیات و مبلغ خدمت را ویرایش کند.");

        string? catalogKey = svc.CatalogKey;
        if (canManage && req.ClearCatalogKey) catalogKey = null;
        else if (canManage && req.CatalogKey is not null)
        {
            catalogKey = CaseServicePay.NormalizeCatalogKey(req.CatalogKey, out var catalogErr);
            if (catalogErr is not null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["catalogKey"] = [catalogErr] });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (req.AgreedPriceRials is { } newPrice && newPrice != svc.AgreedPriceRials)
        {
            // Cap after labor sync must still cover recorded wages (preview includes the synced labor amount).
            var linked = await db.CaseItems.AsNoTracking().Where(i => i.CaseServiceId == svc.Id).ToListAsync(ct);
            var titleForCap = req.Title?.Trim() is { Length: > 0 } t ? t : svc.Title;
            var cap = CaseServiceInvoiceSync.CapPreviewRials(
                new CaseService { Id = svc.Id, Title = titleForCap }, linked, newPrice);
            var wages = await CaseServiceWages.ActiveWageSumAsync(db, svc.Id, null, ct);
            if (cap < wages)
                return Results.Problem(statusCode: 409,
                    title: "مبلغ فروش خدمت نمی‌تواند از جمع دستمزد انجام‌دهندگان ثبت‌شده کمتر باشد.",
                    extensions: CaseServiceAccess.CanSeeAllWages(m)
                        ? new Dictionary<string, object?> { ["code"] = "wage_cap_exceeded", ["minPriceRials"] = wages }
                        : new Dictionary<string, object?> { ["code"] = "wage_cap_exceeded" });
        }

        var changed = new Dictionary<string, object?>();
        if (canManage)
        {
            if (req.Title is not null) { svc.Title = req.Title.Trim(); changed["title"] = svc.Title; }
            if (req.Description is not null) { svc.Description = NullIfEmpty(req.Description); changed["description"] = svc.Description; }
            if (req.ChecklistEnabled is not null) { svc.ChecklistEnabled = req.ChecklistEnabled.Value; changed["checklistEnabled"] = svc.ChecklistEnabled; }
            if (req.Checklist is not null) { svc.Checklist = JsonSerializer.SerializeToDocument(req.Checklist.Value, JsonOptions); changed["checklist"] = true; }
            if (catalogKey != svc.CatalogKey) { svc.CatalogKey = catalogKey; changed["catalogKey"] = svc.CatalogKey; }
        }
        if (req.AgreedPriceRials is not null) { svc.AgreedPriceRials = req.AgreedPriceRials; changed["agreedPriceRials"] = svc.AgreedPriceRials; }
        if (req.ProgressPercent is not null) { svc.ProgressPercent = req.ProgressPercent.Value; changed["progressPercent"] = svc.ProgressPercent; }

        if (changed.Count == 0)
            return Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct));

        var now = clock.UtcNow;
        svc.UpdatedAt = now;
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Updated, me.RequiredUserId, now, changed);
        if (changed.ContainsKey("agreedPriceRials") || (changed.ContainsKey("title") && svc.AgreedPriceRials is > 0))
            await CaseServiceInvoiceSync.SyncPrimaryLaborAsync(db, c, svc, me.RequiredUserId, now, ct);

        return await SaveServiceOr409(db, ct, async () =>
        {
            await tx.CommitAsync(ct);
            return Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct));
        });
    }

    private static async Task<IResult> AssignAsync(Guid caseId, Guid serviceId, AssignServices req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c)) return Results.Problem(statusCode: 403, title: "اجازه تخصیص خدمت را ندارید.");
        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var ids = (req.MembershipIds ?? []).Distinct().ToArray();
        if (ids.Length > 20) return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipIds"] = ["حداکثر ۲۰ نفر."] });
        foreach (var mid in ids)
            if (!await CaseEndpoints.IsAssignable(db, mid, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipIds"] = ["همکار نامعتبر است."] });

        var now = clock.UtcNow;
        await ApplyAssignmentsAsync(db, c, svc, ids, me.RequiredUserId, now, ct);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Doc 59 §7: one membership for every non-cancelled service. Services with a wage grant stay unchanged.
    /// </summary>
    private static async Task<IResult> AssignAllAsync(Guid caseId, AssignAllServices req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c)) return Results.Problem(statusCode: 403, title: "اجازه تخصیص خدمت را ندارید.");

        if (!await CaseEndpoints.IsAssignable(db, req.MembershipId, ct))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipId"] = ["همکار نامعتبر است."] });

        var services = await db.CaseServices
            .Where(s => s.CaseId == caseId && s.DeletedAt == null && s.Status != CaseServiceStatuses.Cancelled)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt)
            .ToListAsync(ct);
        if (services.Count == 0)
            return Results.Ok(new { assignedCount = 0, skippedWageCount = 0, unchangedCount = 0 });

        var wageLocked = (await db.CaseServiceWageGrants.AsNoTracking()
            .Where(g => g.CaseId == caseId)
            .Select(g => g.CaseServiceId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        var want = new[] { req.MembershipId };
        var assigned = 0;
        var skippedWage = 0;
        var unchanged = 0;

        foreach (var svc in services)
        {
            if (wageLocked.Contains(svc.Id))
            {
                skippedWage++;
                continue;
            }

            var active = await db.CaseServiceAssignments
                .Where(a => a.CaseServiceId == svc.Id && a.UnassignedAt == null)
                .ToListAsync(ct);
            var alreadyOnlyTarget = active.Count == 1 && active[0].MembershipId == req.MembershipId;
            if (alreadyOnlyTarget)
            {
                unchanged++;
                continue;
            }

            await ApplyAssignmentsAsync(db, c, svc, want, userId, now, ct, active);
            assigned++;
        }

        await db.SaveChangesAsync(ct);
        return Results.Ok(new { assignedCount = assigned, skippedWageCount = skippedWage, unchangedCount = unchanged });
    }

    /// <summary>Replace active assignees of <paramref name="svc"/> with <paramref name="membershipIds"/> (may be empty).</summary>
    private static async Task ApplyAssignmentsAsync(
        ArteDbContext db, Case c, CaseService svc, Guid[] membershipIds, Guid userId, DateTimeOffset now, CancellationToken ct,
        List<CaseServiceAssignment>? activeLoaded = null)
    {
        var active = activeLoaded
            ?? await db.CaseServiceAssignments.Where(a => a.CaseServiceId == svc.Id && a.UnassignedAt == null).ToListAsync(ct);
        var want = membershipIds.ToHashSet();
        foreach (var a in active.Where(a => !want.Contains(a.MembershipId)))
        {
            a.UnassignedAt = now;
            a.UnassignedBy = userId;
            AddServiceEvent(db, c, svc, CaseServiceEventTypes.Unassigned, userId, now, new { a.MembershipId });
        }
        var newlyAssigned = new List<Guid>();
        foreach (var mid in membershipIds)
        {
            if (active.Any(a => a.MembershipId == mid && a.UnassignedAt is null)) continue;
            db.CaseServiceAssignments.Add(new CaseServiceAssignment
            {
                TenantId = c.TenantId, CaseServiceId = svc.Id, MembershipId = mid, AssignedAt = now, AssignedBy = userId,
            });
            AddServiceEvent(db, c, svc, CaseServiceEventTypes.Assigned, userId, now, new { MembershipId = mid });
            newlyAssigned.Add(mid);
        }

        foreach (var mid in newlyAssigned)
            NotifyServiceAssigned(db, c, svc, mid, now);
    }

    private static async Task<IResult> UnassignAsync(Guid caseId, Guid serviceId, UnassignService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c)) return Results.Problem(statusCode: 403, title: "اجازه تخصیص خدمت را ندارید.");
        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();
        var a = await db.CaseServiceAssignments.SingleOrDefaultAsync(x =>
            x.CaseServiceId == serviceId && x.MembershipId == req.MembershipId && x.UnassignedAt == null, ct);
        if (a is null) return Results.NotFound();
        var now = clock.UtcNow;
        a.UnassignedAt = now;
        a.UnassignedBy = me.RequiredUserId;
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.Unassigned, me.RequiredUserId, now, new { req.MembershipId });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetStatusAsync(Guid caseId, Guid serviceId, ServiceStatus req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        // Tracked: cancelling also removes the title from the case's requested list (doc 45).
        var c = await FindCaseAsync(db, caseId, true, ct);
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

        if (status == CaseServiceStatuses.Cancelled)
        {
            if (!CaseServiceLifecycle.ItemsActions.IsValid(req.ItemsAction))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsAction"] = ["انتخاب کالاها نامعتبر است."] });
            if (await CaseServiceLifecycle.CannotCancelAsync(db, svc, ct) is { } cannot)
                return Results.Problem(statusCode: 409, title: cannot, extensions: new Dictionary<string, object?> { ["code"] = "service_wage_granted" });
            await CaseServiceLifecycle.CancelAsync(db, c, svc, reason!, req.ItemsAction, "service", me.RequiredUserId, clock.UtcNow, ct);
            return await SaveServiceOr409(db, ct, async () => Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct)));
        }

        var from = svc.Status;
        var now = clock.UtcNow;
        svc.Status = status;
        // Approved work is complete: progress is 100. Other statuses keep the stored percent (manual / prior).
        if (status == CaseServiceStatuses.Approved) svc.ProgressPercent = 100;
        svc.UpdatedAt = now;
        var type = status == CaseServiceStatuses.Cancelled ? CaseServiceEventTypes.Cancelled : CaseServiceEventTypes.StatusChanged;
        AddServiceEvent(db, c, svc, type, me.RequiredUserId, now, new { From = from, To = status, Reason = reason });

        // Assignees become performers when work starts or is approved — even if a supervisor advances the status.
        if (status is CaseServiceStatuses.InProgress or CaseServiceStatuses.Approved)
            await CaseServiceWages.EnsureAssigneesAsPerformersAsync(db, c, svc, me.RequiredUserId, now, ct);

        return await SaveServiceOr409(db, ct, async () => Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct)));
    }

    private static bool CanTransition(Membership m, Case c, CaseService svc, string to, bool hasAssign, out string? deny)
    {
        deny = null;
        var from = svc.Status;
        if (from == to) return true;

        // Coordinator and supervisors review every service; a technician only moves the ones assigned to them.
        var supervisor = CaseServiceAccess.CanManageOnCase(m, c);
        var worker = CaseServiceAccess.CanWorkOnService(m, c, hasAssign);

        if (to == CaseServiceStatuses.Cancelled)
            return supervisor ? true : Deny("فقط مسئول می‌تواند خدمت را لغو کند.", out deny);

        if (to == CaseServiceStatuses.Approved)
        {
            if (!supervisor) return Deny("تأیید خدمت فقط برای مسئول است.", out deny);
            return ServiceWorkflowTemplates.AllowsStatusEdge(svc.WorkflowTemplateKey, from, to)
                ? true : Deny("فقط از «منتظر بررسی» می‌توان تأیید کرد.", out deny);
        }

        if (to == CaseServiceStatuses.ReturnedForFix)
        {
            if (!supervisor) return Deny("برگشت برای اصلاح فقط برای مسئول است.", out deny);
            return ServiceWorkflowTemplates.AllowsStatusEdge(svc.WorkflowTemplateKey, from, to)
                ? true : Deny("فقط خدمت تأییدشده را می‌توان برگرداند.", out deny);
        }

        if (!worker) return Deny("اجازه تغییر وضعیت این خدمت را ندارید.", out deny);

        return ServiceWorkflowTemplates.AllowsStatusEdge(svc.WorkflowTemplateKey, from, to)
            ? true : Deny("این تغییر وضعیت در جریان کار مجاز نیست.", out deny);
    }

    private static bool Deny(string msg, out string? deny) { deny = msg; return false; }

    /// <summary>Brings a cancelled service back (rule 1: soft delete always has a restore). Supervisors only.</summary>
    private static async Task<IResult> RestoreAsync(Guid caseId, Guid serviceId, RestoreService req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, true, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c))
            return Results.Problem(statusCode: 403, title: "فقط مسئول می‌تواند خدمت را بازگرداند.");
        if (req.Version is { } ver && ver != svc.Version)
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");
        if (svc.Status != CaseServiceStatuses.Cancelled)
            return Results.Problem(statusCode: 409, title: "این خدمت لغو نشده است.");
        await CaseServiceLifecycle.RestoreAsync(db, c, svc, "service", me.RequiredUserId, clock.UtcNow, ct);
        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        return await SaveServiceOr409(db, ct, async () => Results.Ok(await BuildServiceDetail(db, c, svc, m, hasAssign, ct)));
    }

    private static async Task<IResult> RecordPerformerAsync(Guid caseId, Guid serviceId, RecordPerformer req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        if (!CaseServiceAccess.CanManageOnCase(m, c))
        {
            var exists = await db.CaseServices.AsNoTracking().AnyAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
            var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
            return exists && CaseServiceAccess.CanSeeService(m, c, hasAssign)
                ? Results.Problem(statusCode: 403, title: "اجازه ثبت انجام‌دهنده را ندارید.")
                : Results.NotFound();
        }
        if (req.WorkNote is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["workNote"] = ["حداکثر ۵۰۰ حرف."] });
        var member = await db.Memberships.AsNoTracking().SingleOrDefaultAsync(x => x.Id == req.MembershipId && x.IsActive, ct);
        if (member is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["membershipId"] = ["همکار نامعتبر است."] });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Tracked + touched below: a concurrent record / price change on the same service fails the row-version check (409).
        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        if (await db.CaseServicePerformers.AnyAsync(p => p.CaseServiceId == serviceId && p.MembershipId == req.MembershipId && p.VoidedAt == null, ct))
            return Results.Problem(statusCode: 409, title: "این همکار قبلاً به‌عنوان انجام‌دهندهٔ این خدمت ثبت شده است.");
        // After a delivery wage grant, ordinary rework must not create another wage line — use warranty pay instead (ARTE-21).
        if (await db.CaseServiceWageGrants.AnyAsync(g => g.CaseServiceId == serviceId, ct))
            return Results.Problem(statusCode: 409,
                title: "دستمزد عادی این خدمت قبلاً در تحویل ثبت شده است. کار ضمانتی را از مسیر پرداخت ضمانتی ثبت کنید.",
                extensions: new Dictionary<string, object?> { ["code"] = "service_wage_already_granted" });

        var items = await db.CaseItems.AsNoTracking().Where(i => i.CaseServiceId == serviceId).ToListAsync(ct);
        var terms = await CaseServicePay.ResolveTermsAsync(db, member, svc.CatalogKey, ct);
        var pay = Commission.ForService(items, svc.AgreedPriceRials, terms);

        var allocated = await CaseServiceWages.ActiveWageSumAsync(db, serviceId, null, ct);
        var cap = CaseServiceWages.CapRials(svc, items);
        if (allocated + pay.CommissionRials > cap)
            return WageCapProblem(m, cap - allocated);

        var now = clock.UtcNow;
        var row = new CaseServicePerformer
        {
            TenantId = c.TenantId, CaseServiceId = serviceId, MembershipId = req.MembershipId,
            WorkNote = NullIfEmpty(req.WorkNote), RecordedAt = now, RecordedBy = me.RequiredUserId,
            WageBaseRials = pay.BaseRials, ExpectedWageRials = pay.CommissionRials,
            CommissionType = terms.Type, CommissionPercent = terms.Percent,
            CommissionFixedRials = terms.FixedRials, CommissionBase = terms.Base,
        };
        db.CaseServicePerformers.Add(row);
        svc.UpdatedAt = now;
        // No wage amount in the event: the history is readable by everyone who sees the service.
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.PerformerRecorded, me.RequiredUserId, now,
            new { req.MembershipId, req.WorkNote });

        return await SaveServiceOr409(db, ct, async () =>
        {
            await tx.CommitAsync(ct);
            return Results.Created($"/api/v1/cases/{caseId}/services/{serviceId}/performers/{row.Id}",
                new { row.Id, row.MembershipId, row.WorkNote, row.RecordedAt, row.ExpectedWageRials });
        });
    }

    private static async Task<IResult> SetMyNoteAsync(Guid caseId, Guid serviceId, MyServiceNote req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, true, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var hasAssign = await CaseServiceAccess.HasActiveAssignmentOnServiceAsync(db, m.Id, serviceId, ct);
        if (!CaseServiceAccess.CanWorkOnService(m, c, hasAssign))
        {
            var exists = await db.CaseServices.AsNoTracking().AnyAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
            return exists && CaseServiceAccess.CanSeeService(m, c, hasAssign)
                ? Results.Problem(statusCode: 403, title: "اجازه ثبت یادداشت این خدمت را ندارید.")
                : Results.NotFound();
        }
        if (req.WorkNote is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["workNote"] = ["حداکثر ۵۰۰ حرف."] });

        var svc = await db.CaseServices.SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();

        var now = clock.UtcNow;
        var performer = await db.CaseServicePerformers
            .SingleOrDefaultAsync(p => p.CaseServiceId == serviceId && p.MembershipId == m.Id && p.VoidedAt == null, ct);
        if (performer is null)
        {
            // Entity is only Added (not saved yet) — use the returned tracked row, never re-query the DB.
            performer = await TryEnsureActivePerformerAsync(db, c, svc, m.Id, me.RequiredUserId, req.WorkNote, now, ct);
            if (performer is null)
                return Results.Problem(statusCode: 409, title: "ثبت یادداشت بدون شروع کار ممکن نیست.");
        }
        performer.WorkNote = NullIfEmpty(req.WorkNote);
        svc.UpdatedAt = now;

        return await SaveServiceOr409(db, ct, () => Task.FromResult<IResult>(Results.Ok(new { performer.WorkNote })));
    }

    private static async Task<IResult> VoidPerformerAsync(Guid caseId, Guid serviceId, Guid performerId, VoidPerformer req,
        RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await FindCaseAsync(db, caseId, false, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseServiceAccess.CanManageOnCase(m, c))
            return Results.Problem(statusCode: 403, title: "اجازه ابطال انجام‌دهنده را ندارید.");
        var p = await db.CaseServicePerformers.SingleOrDefaultAsync(x => x.Id == performerId && x.CaseServiceId == serviceId, ct);
        if (p is null || p.VoidedAt is not null) return Results.NotFound();
        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.CaseId == caseId, ct);
        if (svc is null) return Results.NotFound();
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل ابطال لازم است (حداکثر ۵۰۰ حرف)."] });
        // A wage already granted at delivery is history; voiding it would free budget that was already paid out.
        if (await db.CaseServiceWageGrants.AnyAsync(g => g.CaseServicePerformerId == performerId, ct))
            return Results.Problem(statusCode: 409, title: "دستمزد این انجام‌دهنده هنگام تحویل ثبت شده و قابل ابطال نیست.",
                extensions: new Dictionary<string, object?> { ["code"] = "wage_already_granted" });

        var now = clock.UtcNow;
        p.VoidedAt = now;
        p.VoidedBy = me.RequiredUserId;
        p.VoidReason = reason;
        AddServiceEvent(db, c, svc, CaseServiceEventTypes.PerformerVoided, me.RequiredUserId, now,
            new { p.MembershipId, Reason = reason });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // ───────── views ─────────

    /// <summary>Equal mean of non-cancelled service progress (doc 39 §13); 0 when none.</summary>
    internal static async Task<decimal> CaseServicesProgressPercentAsync(ArteDbContext db, Guid caseId, CancellationToken ct)
    {
        var snap = await CaseServicesAggregateAsync(db, caseId, ct);
        return snap.ProgressPercent;
    }

    /// <summary>
    /// Derived services progress + display summary (ARTE-22). Does not touch <see cref="Case.StageId"/>.
    /// </summary>
    internal static async Task<(decimal ProgressPercent, string SummaryKey, string SummaryLabelFa)> CaseServicesAggregateAsync(
        ArteDbContext db, Guid caseId, CancellationToken ct)
    {
        var rows = await db.CaseServices.AsNoTracking()
            .Where(s => s.CaseId == caseId)
            .Select(s => new { s.Status, s.ProgressPercent })
            .ToListAsync(ct);
        var progress = CaseProgress.AveragePercent(rows.Select(r => (r.Status, r.ProgressPercent)));
        var key = CaseServiceSummary.Aggregate(rows.Select(r => r.Status));
        return (progress, key, CaseServiceSummary.LabelFa(key));
    }

    /// <summary>
    /// Every service of the case, in order. Full detail for supervisors / the coordinator, and for the services a
    /// technician is assigned to; cases.view_all alone and other viewers get a summary row (id, title, status, order).
    /// </summary>
    internal static async Task<List<object>> BuildServicesForCaseDetail(ArteDbContext db, Case c, Membership m, CancellationToken ct)
    {
        var services = await db.CaseServices.AsNoTracking()
            .Where(s => s.CaseId == c.Id)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt)
            .ToListAsync(ct);
        if (services.Count == 0) return [];

        var full = CaseServiceAccess.CanSeeAllServicesInFull(m, c);
        var mine = full ? [] : await CaseServiceAccess.AssignedServiceIdsOnCaseAsync(db, m, c, ct);
        var fullIds = services.Where(s => full || mine.Contains(s.Id)).Select(s => s.Id).ToList();
        // Assignees on summary rows too — technicians still see who owns «کارهای دیگر».
        var assignees = await ActiveAssigneesByService(db, services.Select(s => s.Id).ToList(), ct);
        var performers = await ActivePerformersByService(db, fullIds, m, ct);

        return services.Select(s => full || mine.Contains(s.Id)
            ? MapFull(s, assignees, performers, m, c, mine.Contains(s.Id))
            : MapSummary(s, m, c, assignees.GetValueOrDefault(s.Id) ?? [])).ToList();
    }

    private static object MapSummary(CaseService s, Membership m, Case c, List<object> assignees) => new
    {
        s.Id, s.Title, s.CatalogKey, s.WorkflowTemplateKey, s.Status, s.SortOrder, s.ProgressPercent, SummaryOnly = true,
        ActiveAssignees = assignees,
        Access = ServiceAccessFlags(m, c, s, hasAssign: false, summaryOnly: true),
    };

    private static async Task<object> BuildServiceDetail(ArteDbContext db, Case c, CaseService svc, Membership m, bool hasAssign, CancellationToken ct)
    {
        var assignees = await ActiveAssigneesByService(db, [svc.Id], ct);
        var performers = await ActivePerformersByService(db, [svc.Id], m, ct);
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
        var granted = (await db.CaseServiceWageGrants.AsNoTracking()
            .Where(g => g.CaseServiceId == svc.Id)
            .Select(g => g.CaseServicePerformerId)
            .ToListAsync(ct)).ToHashSet();
        var memIds = assignments.Select(a => a.MembershipId)
            .Concat(allPerformers.Select(p => p.MembershipId)).Distinct().ToList();
        var names = await MemberNames(db, memIds, ct);
        var seeAll = CaseServiceAccess.CanSeeAllWages(m);
        var linkedItems = await db.CaseItems.AsNoTracking().Where(i => i.CaseServiceId == svc.Id).ToListAsync(ct);
        var seePrice = CaseServiceAccess.CanSeeServicePrice(m, c, hasAssign);
        var saleRials = seePrice ? CaseServiceWages.CapRials(svc, linkedItems) : (long?)null;

        return new
        {
            svc.Id, svc.Title, svc.CatalogKey, svc.WorkflowTemplateKey, svc.Description,
            svc.AgreedPriceRials,
            SaleRials = saleRials,
            LinkedItemCount = linkedItems.Count(i => i.DeletedAt == null),
            // Parts and labor used in this service (doc 45 §7); amounts only for viewers who may see the price.
            Items = linkedItems.Where(i => i.DeletedAt == null).OrderBy(i => i.AddedAt).Select(i => new
            {
                i.Id, i.Kind, i.Title, i.Quantity, i.Status, i.Supplier,
                UnitPriceRials = seePrice ? (long?)i.UnitPriceRials : null,
                LineTotalRials = seePrice ? (long?)i.LineTotalRials : null,
            }),
            svc.Status, svc.ProgressPercent, svc.SortOrder, svc.ChecklistEnabled,
            Checklist = svc.Checklist?.RootElement,
            svc.Version, svc.CreatedAt, svc.UpdatedAt,
            ActiveAssignees = assignees.GetValueOrDefault(svc.Id) ?? [],
            ActivePerformers = performers.GetValueOrDefault(svc.Id) ?? [],
            Access = ServiceAccessFlags(m, c, svc, hasAssign),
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
                ExpectedWageRials = seeAll || p.MembershipId == m.Id ? (long?)p.ExpectedWageRials : null,
                WageGranted = granted.Contains(p.Id),
            }),
        };
    }

    private static object ServiceAccessFlags(Membership m, Case c, CaseService s, bool hasAssign, bool summaryOnly = false)
    {
        var manage = CaseServiceAccess.CanManageOnCase(m, c);
        var work = CaseServiceAccess.CanWorkOnService(m, c, hasAssign);
        var open = s.Status is not (CaseServiceStatuses.Approved or CaseServiceStatuses.Cancelled);
        var seeAllWages = CaseServiceAccess.CanSeeAllWages(m);
        return new
        {
            MembershipId = m.Id,
            SummaryOnly = summaryOnly,
            CanManage = manage,
            CanWork = work,
            CanAssign = manage,
            CanSeePrice = summaryOnly ? false : CaseServiceAccess.CanSeeServicePrice(m, c, hasAssign),
            CanEditPrice = !summaryOnly && manage && open,
            CanRecordPerformer = manage,
            CanRecordSelf = false,
            CanSeeAllWages = seeAllWages,
            CanSeeOwnExpectedWage = seeAllWages || (hasAssign && work),
        };
    }

    private static object MapFull(CaseService s, Dictionary<Guid, List<object>> assignees, Dictionary<Guid, List<object>> performers,
        Membership m, Case c, bool hasAssign) => new
    {
        s.Id, s.Title, s.CatalogKey, s.WorkflowTemplateKey, s.Description,
        s.AgreedPriceRials,
        s.Status, s.ProgressPercent, s.SortOrder, s.Version,
        ActiveAssignees = assignees.GetValueOrDefault(s.Id) ?? [],
        ActivePerformers = performers.GetValueOrDefault(s.Id) ?? [],
        Access = ServiceAccessFlags(m, c, s, hasAssign),
    };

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

    /// <summary>Expected wage is shown only to that performer, or to managers; never to another technician.</summary>
    private static async Task<Dictionary<Guid, List<object>>> ActivePerformersByService(ArteDbContext db, List<Guid> serviceIds, Membership viewer, CancellationToken ct)
    {
        if (serviceIds.Count == 0) return [];
        var rows = await db.CaseServicePerformers.AsNoTracking()
            .Where(p => serviceIds.Contains(p.CaseServiceId) && p.VoidedAt == null)
            .ToListAsync(ct);
        var names = await MemberNames(db, rows.Select(r => r.MembershipId).Distinct().ToList(), ct);
        var seeAll = CaseServiceAccess.CanSeeAllWages(viewer);
        return rows.GroupBy(r => r.CaseServiceId).ToDictionary(g => g.Key, g => g.Select(p => (object)new
        {
            p.Id, p.MembershipId, Name = names.GetValueOrDefault(p.MembershipId), p.WorkNote, p.RecordedAt,
            ExpectedWageRials = seeAll || p.MembershipId == viewer.Id ? (long?)p.ExpectedWageRials : null,
        }).ToList());
    }

    private static Task<Dictionary<Guid, string>> MemberNames(ArteDbContext db, List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? Task.FromResult(new Dictionary<Guid, string>())
            : db.Memberships.AsNoTracking().Where(m => ids.Contains(m.Id))
                .Select(m => new { m.Id, Name = m.DisplayName ?? m.User!.Mobile })
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    /// <summary>
    /// Ensures an active performer row exists (Added to the tracker; caller saves).
    /// Returns the tracked row, or null when blocked by delivery grant / inactive member / wage cap.
    /// </summary>
    internal static Task<CaseServicePerformer?> TryEnsureActivePerformerAsync(ArteDbContext db, Case c, CaseService svc, Guid membershipId,
        Guid recordedBy, string? workNote, DateTimeOffset now, CancellationToken ct) =>
        CaseServiceWages.EnsurePerformerAsync(db, c, svc, membershipId, recordedBy, workNote, now, ct);

    internal static void AddServiceEvent(ArteDbContext db, Case c, CaseService svc, string type, Guid actor, DateTimeOffset at, object data) =>
        db.CaseServiceEvents.Add(new CaseServiceEvent
        {
            TenantId = c.TenantId, CaseServiceId = svc.Id, CaseId = c.Id, Type = type, ActorUserId = actor, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, JsonOptions),
        });

    /// <summary>409 for a wage over the service's agreed price. The remaining budget is only revealed to managers.</summary>
    private static IResult WageCapProblem(Membership viewer, long remainingRials) =>
        Results.Problem(statusCode: 409,
            title: "جمع دستمزد انجام‌دهندگان نمی‌تواند از مبلغ توافقی این خدمت بیشتر شود.",
            extensions: CaseServiceAccess.CanSeeAllWages(viewer)
                ? new Dictionary<string, object?> { ["code"] = "wage_cap_exceeded", ["remainingRials"] = remainingRials }
                : new Dictionary<string, object?> { ["code"] = "wage_cap_exceeded" });

    private static async Task<IResult> SaveServiceOr409(ArteDbContext db, CancellationToken ct, Func<Task<IResult>> ok)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: 409, title: "خدمت هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");
        }
        return await ok();
    }

    private static void NotifyServiceAssigned(ArteDbContext db, Case c, CaseService svc, Guid membershipId, DateTimeOffset now)
    {
        var title = "خدمت جدید سپرده شد";
        var body = $"{svc.Title.Trim()} · پرونده CASE-{c.Number}";
        if (body.Length > 300) body = body[..299].TrimEnd() + "…";
        var n = new Notification
        {
            TenantId = c.TenantId, Type = NotificationTypes.ServiceAssigned, CaseId = c.Id, CreatedAt = now, IsAlert = false,
            Title = title, Body = body,
        };
        db.Notifications.Add(n);
        db.NotificationRecipients.Add(new NotificationRecipient { NotificationId = n.Id, TenantId = c.TenantId, MembershipId = membershipId });
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>True when any non-cancelled service on the case still blocks delivery.</summary>
    /// <remarks>
    /// Predicate must stay EF-translatable: do not call <see cref="CaseServiceStatuses.BlocksDelivery"/> inside the expression tree.
    /// </remarks>
    public static Task<bool> AnyServiceBlocksDeliveryAsync(ArteDbContext db, Guid caseId, CancellationToken ct) =>
        db.CaseServices.AsNoTracking()
            .AnyAsync(s => s.CaseId == caseId
                && s.Status != CaseServiceStatuses.Approved
                && s.Status != CaseServiceStatuses.Cancelled, ct);
}
