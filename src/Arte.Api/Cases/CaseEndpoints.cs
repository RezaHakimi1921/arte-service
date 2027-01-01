using Arte.Core.Messaging;
using System.Text.Json;
using Arte.Api.Billing;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Customers;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Workflows;
using Arte.Core.Surveys;
using Arte.Core.Workshop;
using Arte.Api.Workshop;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

public static class CaseEndpoints
{
    public sealed record NewAsset(string? Title, string? Identifier, string? Kind, Dictionary<string, string>? Attributes);

    public sealed record CreateCase(
        string? Mobile, string? CustomerName, Guid? AssetId, NewAsset? NewAsset,
        string? Request, int? OdometerKm, Guid? AssigneeId, Guid? ParentCaseId, string? Relation,
        Dictionary<string, string>? Intake, DateTimeOffset? PromisedAt, long? EstimatedAmountRials,
        string[]? RequestedServices, short? FuelLevel, string? BodyStatus, string? BodyNotes, string[]? ReportedProblems,
        string[]? RequestTypes = null, string? MotorType = null, WorkshopEndpoints.ChecklistTick[]? Checklist = null,
        bool? SendCustomerSms = null);

    public sealed record UpdateCase(
        string? Request, string? Diagnosis, int? OdometerKm, long? EstimatedAmountRials,
        DateTimeOffset? PromisedAt, string? CustodyStatus, Dictionary<string, string>? Intake,
        string[]? RequestedServices, short? FuelLevel, string? BodyStatus, string? BodyNotes, string[]? ReportedProblems,
        string[]? RequestTypes = null, string? RemovedServicesItemsAction = null);

    public sealed record RunTransition(string? Reason, string? WaitReason, bool? AllowCredit, DateTimeOffset? CreditDueAt);
    public sealed record SetWait(string? WaitReason);
    public sealed record Assign(Guid? AssigneeId);
    public sealed record Note(string? Text);

    private const int StuckAfterDays = 2;

    public static void MapCases(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/cases").RequireTenant();

        g.MapGet("/", ListAsync);
        g.MapGet("/request-types", () => Results.Ok(CaseRequestTypes.Catalog.Select(c => new { key = c.Key, title = c.TitleFa })));
        g.MapGet("/{id:guid}", DetailAsync);
        g.MapPost("/", CreateAsync).RequirePermission(Permissions.CasesIntake);
        g.MapPost("/quick", QuickIntake.CreateAsync).RequirePermission(Permissions.CasesIntake);
        g.MapPost("/{id:guid}/convert-to-full", QuickIntake.ConvertToFullAsync).RequirePermission(Permissions.CasesCreate);
        g.MapPatch("/{id:guid}", UpdateAsync);
        g.MapPost("/{id:guid}/transitions/{transitionId:guid}", TransitionAsync);
        g.MapPost("/{id:guid}/assign", AssignAsync).RequirePermission(Permissions.CasesAssign);
        g.MapPost("/{id:guid}/wait", SetWaitAsync);
        g.MapPost("/{id:guid}/notes", NoteAsync);
        g.MapDelete("/{id:guid}", DeleteAsync).RequirePermission(Permissions.CasesCreate);
        g.MapPost("/{id:guid}/restore", RestoreAsync).RequirePermission(Permissions.CasesCreate);
        g.MapGet("/trash", TrashAsync).RequirePermission(Permissions.CasesCreate);
        g.MapGet("/suggest-parent", SuggestParentAsync).RequirePermission(Permissions.CasesIntake);

        app.MapGet("/api/v1/dashboard", DashboardAsync).RequireTenant();
        app.MapGet("/api/v1/inbox", InboxAsync).RequireTenant();
        // The customer asked for the tracking link again: send it by SMS (business must have customer SMS on).
        app.MapPost("/api/v1/cases/{id:guid}/send-link", async (Guid id, RequestUser me, ArteDbContext db,
            Arte.Api.Tracking.CustomerNotifier notifier, CancellationToken ct) =>
        {
            var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
            var problem = await notifier.SendLinkAsync(c, ct);
            return problem is null ? Results.NoContent() : Results.Problem(statusCode: 409, title: problem);
        }).RequirePermission(Permissions.CasesCreate);
        app.MapGet("/api/v1/assets/lookup", async (string identifier, ArteDbContext db, CancellationToken ct) =>
        {
            var id = identifier.Trim();
            if (id.Length is 0 or > 60) return Results.NotFound();
            var hit = await (from a in db.Assets.AsNoTracking()
                             where a.Identifier == id
                             join c in db.Customers on a.CustomerId equals c.Id
                             select new { Asset = new { a.Id, a.Title, a.Identifier, a.Kind }, Customer = new { c.Id, c.FullName, c.Mobile } })
                .FirstOrDefaultAsync(ct);
            return hit is null ? Results.NotFound() : Results.Ok(hit);
        }).RequirePermission(Permissions.CasesIntake);
        app.MapGet("/api/v1/staff/assignable", async (ArteDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Memberships.AsNoTracking()
                .Where(m => m.IsActive && (m.Role == Roles.Owner || m.Permissions.Contains(Permissions.CasesWork)))
                .OrderBy(m => m.CreatedAt)
                .Select(m => new { m.Id, Name = m.DisplayName ?? m.User!.Mobile, m.Role })
                .ToListAsync(ct))).RequirePermission(Permissions.CasesAssign);
    }

    // ───────── queries ─────────

    private static async Task<IResult> ListAsync(string? category, bool? all, bool? mine, string? q, int? page,
        Guid? customerId, Guid? assetId, bool? credit,
        RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var cases = CaseServiceAccess.ApplyCaseListVisibility(db.Cases.AsNoTracking(), db, m, mine);

        // IgnoreQueryFilters on a joined set switches the soft-delete filter off for the whole query,
        // so deleted cases are excluded by hand (the customer join must still show deleted customers' names).
        var rows =
            from c in cases
            where c.DeletedAt == null
            join s in db.Stages on c.StageId equals s.Id
            join cu in db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.CustomerId equals cu.Id
            join a in db.Assets.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.AssetId equals a.Id into aj
            from a in aj.DefaultIfEmpty()
            join mem in db.Memberships on c.AssigneeId equals mem.Id into mj
            from mem in mj.DefaultIfEmpty()
            select new { c, s, cu, a, AssigneeName = mem == null ? null : mem.DisplayName ?? mem.User!.Mobile };

        if (customerId is { } cid) rows = rows.Where(r => r.c.CustomerId == cid);
        if (assetId is { } aid) rows = rows.Where(r => r.c.AssetId == aid);

        if (!string.IsNullOrEmpty(category))
        {
            if (!StageCategories.All.Contains(category)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["category"] = ["دسته نامعتبر است."] });
            // Doc 33: «در حال کار» = diagnosing/repairing/review (waitReason ignored).
            // «منتظر» = Stage.Category waiting only — not every case that has WaitReason.
            // Keys/category inlined so EF can translate; CaseQueue helpers used for inbox in-memory.
            rows = category switch
            {
                StageCategories.Done => rows.Where(r => r.s.Category == StageCategories.Done && !r.s.IsTerminal),
                StageCategories.Waiting => rows.Where(r => !r.s.IsTerminal && r.s.Category == StageCategories.Waiting),
                StageCategories.Active => rows.Where(r => !r.s.IsTerminal
                    && (r.s.Key == "diagnosing" || r.s.Key == "repairing" || r.s.Key == "review" || r.s.Key == "in_progress")),
                _ => rows.Where(r => r.s.Category == category),
            };
        }
        if (all != true && string.IsNullOrEmpty(category)) rows = rows.Where(r => !r.s.IsTerminal);

        var term = q?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            if (term.Length > 60) return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["عبارت جستجو طولانی است."] });
            var numberText = System.Text.RegularExpressions.Regex.Replace(term, "^(?i:case)[-\\s]*|^#", "");
            if (long.TryParse(numberText, out var number) && numberText.Length <= 9)
                rows = rows.Where(r => r.c.Number == number);
            else
            {
                var like = $"%{term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
                rows = rows.Where(r => r.cu.Mobile.Contains(term)
                    || (r.cu.FullName != null && EF.Functions.ILike(r.cu.FullName, like, "\\"))
                    || (r.a != null && (EF.Functions.ILike(r.a.Title, like, "\\") || (r.a.Identifier != null && EF.Functions.ILike(r.a.Identifier, like, "\\")))));
            }
        }

        // بدهکار: any non-cancelled case with positive balance (open work + نسیه), before pagination.
        if (credit == true) rows = rows.Where(r => r.s.Category != StageCategories.Cancelled);

        var p = Math.Clamp(page ?? 1, 1, 1000);
        List<Guid>? creditPageIds = null;
        if (credit == true)
        {
            var candidateIds = await rows
                .OrderByDescending(r => r.c.OpenedAt).ThenByDescending(r => r.c.Id)
                .Select(r => r.c.Id)
                .ToListAsync(ct);
            var creditBalances = await BillingEndpoints.Balances(db, candidateIds, ct);
            creditPageIds = candidateIds
                .Where(id => creditBalances.GetValueOrDefault(id) > 0)
                .Skip((p - 1) * 30).Take(30)
                .ToList();
            rows = rows.Where(r => creditPageIds.Contains(r.c.Id));
        }

        var ordered = rows.OrderBy(r => r.s.IsTerminal).ThenByDescending(r => r.c.OpenedAt).ThenByDescending(r => r.c.Id);
        var pageQuery = creditPageIds is null ? ordered.Skip((p - 1) * 30).Take(30) : ordered;
        var items = await pageQuery
            .Select(r => new
            {
                r.c.Id, r.c.Number,
                CustomerName = r.cu.FullName, CustomerMobile = r.cu.Mobile,
                AssetTitle = r.a == null ? null : r.a.Title,
                Stage = new { r.s.Id, r.s.Key, r.s.Name, r.s.Category, r.s.Color, r.s.IsTerminal },
                AssetIdentifier = r.a == null ? null : r.a.Identifier,
                r.AssigneeName, r.c.AssigneeId, r.c.StageEnteredAt, r.c.PromisedAt, r.c.OpenedAt, r.c.Request, r.c.RequestedServices, r.c.ReportedProblems,
                r.c.RequestTypes,
                r.c.WaitReason, r.c.Flow, r.c.OdometerKm, r.c.FuelLevel, r.c.CreditDueAt, AssetKind = r.a == null ? null : r.a.Kind,
                LastEvent = db.CaseEvents.Where(e => e.CaseId == r.c.Id).OrderByDescending(e => e.Id)
                    .Select(e => new { e.Type, e.OccurredAt, e.Data }).FirstOrDefault(),
            })
            .ToListAsync(ct);
        if (creditPageIds is { Count: > 0 })
        {
            var rank = creditPageIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            items = items.OrderBy(i => rank.GetValueOrDefault(i.Id, int.MaxValue)).ToList();
        }
        var now = DateTimeOffset.UtcNow;
        var money = await BillingEndpoints.Totals(db, items.Select(i => i.Id).ToList(), ct);
        var caseIds = items.Select(i => i.Id).ToList();
        var pendingReceipts = await db.CustomerReceipts.AsNoTracking()
            .Where(r => caseIds.Contains(r.CaseId) && r.Status == ReceiptStatuses.Pending)
            .GroupBy(r => r.CaseId)
            .Select(g => new { CaseId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CaseId, x => x.Count, ct);
        var newServiceCounts = caseIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await (
                from r in db.NotificationRecipients.AsNoTracking()
                join n in db.Notifications.AsNoTracking() on r.NotificationId equals n.Id
                where r.MembershipId == m.Id && r.ReadAt == null
                      && n.Type == NotificationTypes.ServiceAssigned
                      && n.CaseId != null && caseIds.Contains(n.CaseId.Value)
                group n by n.CaseId!.Value into g
                select new { CaseId = g.Key, Count = g.Count() }
            ).ToDictionaryAsync(x => x.CaseId, x => x.Count, ct);
        return Results.Ok(items.Select(i =>
        {
            var newCount = newServiceCounts.GetValueOrDefault(i.Id);
            return new
            {
                i.Id, i.Number, i.CustomerName, i.CustomerMobile, i.AssetTitle, i.AssetIdentifier, i.Stage,
                i.AssigneeName, i.StageEnteredAt, i.PromisedAt, i.OpenedAt, i.Request, i.RequestedServices, i.ReportedProblems,
                RequestTypes = CaseRequestTypes.Effective(i.RequestTypes),
                i.WaitReason, i.Flow,
                i.OdometerKm, i.FuelLevel, i.AssetKind,
                TotalRials = money.GetValueOrDefault(i.Id)?.TotalRials ?? 0,
                PaidRials = money.GetValueOrDefault(i.Id)?.PaidRials ?? 0,
                BalanceRials = money.GetValueOrDefault(i.Id)?.BalanceRials ?? 0,
                // Delivered and still owing: نسیه.
                IsCredit = i.Stage.Key == "delivered" && (money.GetValueOrDefault(i.Id)?.BalanceRials ?? 0) > 0,
                i.CreditDueAt,
                PendingReceipts = pendingReceipts.GetValueOrDefault(i.Id),
                LastEvent = i.LastEvent == null ? null : new { i.LastEvent.Type, i.LastEvent.OccurredAt, Data = i.LastEvent.Data?.RootElement },
                Alert = CaseAlerts.Primary(i.Stage.IsTerminal, i.Stage.Category, i.AssigneeId, i.StageEnteredAt, i.PromisedAt, i.WaitReason, now),
                HasNewService = newCount > 0,
                NewServiceCount = newCount,
            };
        }));
    }

    private static async Task<IResult> DetailAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock,
        Arte.Api.Sms.SmsOutboundQueueService smsQueue, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        await MarkServiceAssignedNotificationsReadAsync(db, me.RequiredMembership.Id, id, clock.UtcNow, ct);
        return Results.Ok(await BuildDetail(c, me.RequiredMembership, db, ct, smsQueue: smsQueue));
    }

    private static async Task MarkServiceAssignedNotificationsReadAsync(ArteDbContext db, Guid membershipId, Guid caseId, DateTimeOffset now, CancellationToken ct)
    {
        var notificationIds = await (
            from r in db.NotificationRecipients
            join n in db.Notifications on r.NotificationId equals n.Id
            where r.MembershipId == membershipId && r.ReadAt == null
                  && n.CaseId == caseId && n.Type == NotificationTypes.ServiceAssigned
            select r.NotificationId
        ).ToListAsync(ct);
        if (notificationIds.Count == 0) return;
        await db.NotificationRecipients
            .Where(r => r.MembershipId == membershipId && notificationIds.Contains(r.NotificationId) && r.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.ReadAt, now), ct);
    }

    private static async Task<object> BuildDetail(Case c, Membership me, ArteDbContext db, CancellationToken ct, string? smsNotice = null,
        Arte.Api.Sms.SmsOutboundQueueService? smsQueue = null)
    {
        var fullDetail = CaseServiceAccess.CanSeeFullCaseDetail(me, c);
        var seeMoney = CaseServiceAccess.CanSeeCaseMoney(me, c);

        // Queue cancel can race the timeline write; heal «در صف» → «از صف پاک شد» before painting the card.
        if (fullDetail && smsQueue is not null)
            await smsQueue.RepairCancelledTimelineForCaseAsync(c.TenantId, c.Id, ct);

        var customer = await db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(x => x.Id == c.CustomerId).Select(x => new { x.Id, x.FullName, x.Mobile }).SingleAsync(ct);
        var asset = c.AssetId is null ? null : await db.Assets.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(x => x.Id == c.AssetId).Select(x => new { x.Id, x.Title, x.Identifier, x.Kind, x.Attributes }).SingleOrDefaultAsync(ct);
        var stages = await db.Stages.AsNoTracking().Where(s => s.WorkflowId == c.WorkflowId).ToDictionaryAsync(s => s.Id, ct);
        var stage = stages[c.StageId];
        var transitions = await db.Transitions.AsNoTracking()
            .Where(t => t.WorkflowId == c.WorkflowId && t.FromStageId == c.StageId).ToListAsync(ct);
        var activeKeys = stages.Values.Where(s => s.IsActive).Select(s => s.Key).ToHashSet();
        var offered = transitions
            .Where(t => stages.TryGetValue(t.ToStageId, out var to) && to.IsActive
                        && (t.UnlessStageKey is null || !activeKeys.Contains(t.UnlessStageKey)))
            .ToList();
        // If the template's main step points at a switched-off stage, the next forward step becomes the main button.
        var primaryId = offered.FirstOrDefault(t => t.IsPrimary)?.Id
            ?? offered.Where(t => stages[t.ToStageId].Category is not (StageCategories.Cancelled or StageCategories.Waiting)
                                  && stages[t.ToStageId].Order > stage.Order)
                .OrderBy(t => stages[t.ToStageId].Order).FirstOrDefault()?.Id;
        var allowed = offered
            .Where(t => CaseAccess.CanRun(me, c, t))
            .OrderByDescending(t => t.Id == primaryId)
            .Select(t => new
            {
                t.Id, t.Label, IsPrimary = t.Id == primaryId, t.RequiresReason,
                ToStage = new { stages[t.ToStageId].Name, stages[t.ToStageId].Category, stages[t.ToStageId].Color },
            })
            .ToList();

        var assignee = c.AssigneeId is null ? null : await db.Memberships.AsNoTracking()
            .Where(m => m.Id == c.AssigneeId).Select(m => new { m.Id, Name = m.DisplayName ?? m.User!.Mobile }).SingleOrDefaultAsync(ct);
        var parent = c.ParentCaseId is null ? null : await db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(x => x.Id == c.ParentCaseId).Select(x => new { x.Id, x.Number }).SingleOrDefaultAsync(ct);

        // Limited viewers (service-assigned tech / view-all apprentice) must not receive payment events, notes, or full history.
        var timeline = fullDetail
            ? await (
                from e in db.CaseEvents.AsNoTracking()
                where e.CaseId == c.Id
                join u in db.Users on e.ActorUserId equals u.Id into uj
                from u in uj.DefaultIfEmpty()
                join mm in db.Memberships on e.ActorUserId equals mm.UserId into mmj
                from mm in mmj.DefaultIfEmpty()
                orderby e.Id descending
                select new { e.Id, e.Type, e.OccurredAt, e.Data, Actor = mm != null ? mm.DisplayName ?? u!.Mobile : u == null ? null : u.DisplayName ?? u.Mobile })
                .Take(200).ToListAsync(ct)
            : [];

        // Derived from services only — independent of Stage (ARTE-22).
        var servicesAgg = await CaseServiceEndpoints.CaseServicesAggregateAsync(db, c.Id, ct);

        return new
        {
            c.Id, c.Number, c.Flow, c.TrackingCode, c.IsSample, c.Request, c.RequestedServices, c.ReportedProblems,
            RequestTypes = CaseRequestTypes.Effective(c.RequestTypes),
            c.FuelLevel, c.BodyStatus, c.BodyNotes,
            Diagnosis = c.Diagnosis,
            c.OdometerKm,
            EstimatedAmountRials = seeMoney ? c.EstimatedAmountRials : null,
            c.PromisedAt,
            c.CustodyStatus, Intake = c.IntakeChecklist?.RootElement, c.Relation, c.WaitReason,
            c.MotorType,
            Checklist = await WorkshopEndpoints.ChecklistViewAsync(db, c.Id, ct),
            Findings = await WorkshopEndpoints.FindingsViewAsync(db, c.Id, ct),
            c.OpenedAt, c.StageEnteredAt, c.ClosedAt,
            Stage = new { stage.Id, stage.Key, stage.Name, stage.Category, stage.Color, stage.IsTerminal },
            Customer = customer,
            Asset = asset is null ? null : new { asset.Id, asset.Title, asset.Identifier, asset.Kind, Attributes = asset.Attributes?.RootElement },
            Assignee = assignee, ParentCase = parent,
            c.WarrantyUntil, CreditDueAt = seeMoney ? c.CreditDueAt : null,
            c.ReturnMarkedAt, ReturnReason = c.ReturnReason,
            Billing = seeMoney
                ? await BillingEndpoints.MoneyView(db, c.Id, me, ct)
                : await BuildTechnicianBillingAsync(db, c, me, ct),
            Services = await CaseServiceEndpoints.BuildServicesForCaseDetail(db, c, me, ct),
            ServicesProgressPercent = servicesAgg.ProgressPercent,
            ServicesSummary = new { Key = servicesAgg.SummaryKey, LabelFa = servicesAgg.SummaryLabelFa },
            ServiceAccess = new
            {
                CanManageServices = CaseServiceAccess.CanManageOnCase(me, c),
                CanAddService = CaseServiceAccess.CanAddService(me, c),
                IsCoordinator = CaseServiceAccess.IsCaseCoordinator(me, c),
                LimitedDetail = !fullDetail,
            },
            PendingReceipts = seeMoney
                ? await db.CustomerReceipts.AsNoTracking()
                    .CountAsync(r => r.CaseId == c.Id && r.Status == ReceiptStatuses.Pending, ct)
                : 0,
            PhotosVisibleByDefault = await db.Tenants.Where(t => t.Id == c.TenantId).Select(t => t.PhotosVisibleByDefault).SingleAsync(ct),
            Photos = await db.CaseAttachments.AsNoTracking()
                .Where(a => a.CaseId == c.Id && a.Purpose == AttachmentPurposes.Photo && a.DamageReportId == null)
                .OrderBy(a => a.CreatedAt)
                .Select(a => new
                {
                    a.Id, a.StageKey, a.Caption, a.CreatedAt, a.VisibleToCustomer,
                    IsVideo = a.ContentType.StartsWith("video/"),
                    ProcessingStatus = a.ProcessingStatus,
                }).ToListAsync(ct),
            Survey = fullDetail ? await Arte.Api.Surveys.SurveyEndpoints.CaseViewAsync(db, c, ct) : null,
            CanFollowUp = CaseServiceAccess.CanManageOnCase(me, c),
            Transitions = allowed,
            CanEdit = CaseAccess.CanWorkOn(me, c) || me.Has(Permissions.CasesCreate),
            CanManage = me.Has(Permissions.CasesCreate),
            CanAssign = me.Has(Permissions.CasesAssign),
            CanSeeTimeline = fullDetail,
            // Apprentice: no money anywhere on the case (doc 66 §2).
            MoneyHidden = me.IsApprentice,
            Timeline = timeline.Select(e => new { e.Id, e.Type, e.OccurredAt, Data = e.Data?.RootElement, e.Actor }),
            SmsNotice = smsNotice,
        };
    }

    private static async Task<IResult> DashboardAsync(RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var cases = CaseServiceAccess.ApplyCaseListVisibility(db.Cases.AsNoTracking(), db, m, mine: null);
        var now = clock.UtcNow;
        var stuckBefore = now.AddDays(-StuckAfterDays);
        var tehran = TimeSpan.FromHours(3.5); // Iran has no DST since 2022.
        var startOfDay = new DateTimeOffset(now.ToOffset(tehran).Date, tehran).ToUniversalTime();

        var open = from c in cases join s in db.Stages on c.StageId equals s.Id where !s.IsTerminal select new { c, s };
        var byCategory = await open.GroupBy(x => x.s.Category).Select(g => new { Category = g.Key, Count = g.Count() }).ToListAsync(ct);
        var byStage = await open.GroupBy(x => new { x.s.Id, x.s.Name, x.s.Color, x.s.Order })
            .Select(g => new { g.Key.Id, g.Key.Name, g.Key.Color, g.Key.Order, Count = g.Count() })
            .OrderBy(x => x.Order).ToListAsync(ct);
        var stuck = await open.CountAsync(x => x.c.StageEnteredAt < stuckBefore && x.s.Category != StageCategories.Done, ct);
        var unassigned = await open.CountAsync(x => x.c.AssigneeId == null, ct);
        var myServiceCases = await CaseServiceAccess.ActiveAssignedCaseIdsAsync(db, m.Id, ct);
        var mine = await open.CountAsync(x => x.c.AssigneeId == m.Id || myServiceCases.Contains(x.c.Id), ct);
        var deliveredToday = await (from c in cases join s in db.Stages on c.StageId equals s.Id
                                    where s.Key == "delivered" && c.ClosedAt >= startOfDay select c).CountAsync(ct);
        var openedToday = await cases.CountAsync(c => c.OpenedAt >= startOfDay, ct);

        return Results.Ok(new
        {
            Open = byCategory.Sum(x => x.Count),
            ByCategory = byCategory.ToDictionary(x => x.Category, x => x.Count),
            ByStage = byStage,
            Stuck = stuck, StuckAfterDays,
            Unassigned = unassigned, Mine = mine,
            OpenedToday = openedToday, DeliveredToday = deliveredToday,
        });
    }

    private static async Task<IResult> SuggestParentAsync(Guid assetId, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var since = clock.UtcNow.AddDays(-30);
        var recent = await (from c in db.Cases.AsNoTracking()
                            join s in db.Stages on c.StageId equals s.Id
                            where c.AssetId == assetId && s.Key == "delivered" && c.ClosedAt >= since
                            orderby c.ClosedAt descending
                            select new { c.Id, c.Number, c.ClosedAt, c.Request }).FirstOrDefaultAsync(ct);
        return Results.Ok(recent);
    }

    private static async Task<IResult> TrashAsync(ArteDbContext db, CancellationToken ct) =>
        Results.Ok(await (from c in db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
                          where c.DeletedAt != null
                          join cu in db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.CustomerId equals cu.Id
                          orderby c.DeletedAt descending
                          select new { c.Id, c.Number, CustomerName = cu.FullName, CustomerMobile = cu.Mobile, c.DeletedAt })
            .Take(100).ToListAsync(ct));

    // ───────── commands ─────────

    private static async Task<IResult> CreateAsync(CreateCase req, RequestUser me, ArteDbContext db, IClock clock,
        Arte.Api.Tracking.CustomerNotifier notifier, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Mobile.TryNormalize(req.Mobile, out var mobile)) errors["mobile"] = ["شماره موبایل معتبر نیست."];
        var request = req.Request?.Trim() ?? "";
        var services = CleanServices(req.RequestedServices);
        var problems = CleanServices(req.ReportedProblems);
        if (request.Length > 2000) errors["request"] = ["توضیحات حداکثر ۲۰۰۰ حرف."];
        var explicitRequestTypes = req.RequestTypes is { Length: > 0 };
        if (!explicitRequestTypes && request.Length == 0 && services is not { Length: > 0 } && problems is not { Length: > 0 })
            errors["request"] = ["حداقل یک ایراد یا خدمت انتخاب کنید یا توضیحی بنویسید."];
        if (problems is { Length: > 20 } || problems?.Any(x => x.Length > 60) == true) errors["reportedProblems"] = ["حداکثر ۲۰ ایراد، هر کدام تا ۶۰ حرف."];
        ValidateIntakeFields(errors, req.RequestedServices, req.FuelLevel, req.BodyStatus, req.BodyNotes);
        if (req.CustomerName is { Length: > 120 }) errors["customerName"] = ["نام حداکثر ۱۲۰ حرف."];
        if (req.OdometerKm is < 0 or > 2_000_000) errors["odometerKm"] = ["کیلومتر نامعتبر است."];
        if (req.EstimatedAmountRials is < 0) errors["estimatedAmountRials"] = ["مبلغ نامعتبر است."];
        if (req.NewAsset is { } na)
        {
            if (string.IsNullOrWhiteSpace(na.Title) || na.Title.Length > 120 || na.Identifier is { Length: > 60 })
                errors["newAsset"] = ["برند و مدل وسیله لازم است (حداکثر ۱۲۰ حرف)."];
            if (na.Kind is not null && !AssetKinds.All.Contains(na.Kind)) errors["newAsset"] = ["نوع وسیله نامعتبر است."];
            if (na.Attributes is { } at && (at.Count > 20 || at.Any(kv => kv.Key.Length is 0 or > 40 || kv.Value is null || kv.Value.Length > 100)))
                errors["newAsset"] = ["اطلاعات تکمیلی وسیله نامعتبر است."];
        }
        if (req.Relation is not null && !CaseRelations.All.Contains(req.Relation)) errors["relation"] = ["نوع ارتباط نامعتبر است."];
        if (ValidateIntake(req.Intake) is { } intakeError) errors["intake"] = [intakeError];
        // Omit/empty requestTypes = legacy clients → store «سایر». Explicit values must be valid keys.
        var requestTypesOmitted = req.RequestTypes is null;
        var requestTypes = new[] { CaseRequestTypes.Other };
        if (req.RequestTypes is { Length: > 0 })
        {
            if (!CaseRequestTypes.TryNormalize(req.RequestTypes, out var normalized, out var typeErr))
                errors["requestTypes"] = [typeErr!];
            else
                requestTypes = normalized;
        }
        var motorType = string.IsNullOrWhiteSpace(req.MotorType) ? null : req.MotorType.Trim();
        if (motorType is not null && !MotorTypes.All.Contains(motorType)) errors["motorType"] = ["نوع چک‌لیست نامعتبر است."];
        if (req.Checklist is { } ticks && (ticks.Length > 100 || ticks.Any(t => t.Note is { Length: > 200 })))
            errors["checklist"] = ["چک‌لیست نامعتبر است (حداکثر ۱۰۰ ردیف، توضیح هر ردیف تا ۲۰۰ حرف)."];

        // Resolve vehicle kind early so car checklist (doc 59 §8) can win over motorcycle bindings.
        string? assetKind = req.NewAsset?.Kind;
        if (req.AssetId is { } earlyAid && assetKind is null)
            assetKind = await db.Assets.AsNoTracking().Where(a => a.Id == earlyAid).Select(a => a.Kind).FirstOrDefaultAsync(ct);

        var checklist = await db.Tenants.AsNoTracking().Where(t => t.Id == me.RequiredMembership.TenantId)
            .Select(t => new { t.ChecklistsEnabled, t.CarChecklistEnabled }).SingleAsync(ct);
        var carChecklistOn = checklist.ChecklistsEnabled && checklist.CarChecklistEnabled;
        var useCarChecklist = carChecklistOn && assetKind is not null && assetKind != AssetKinds.Motorcycle;

        var bindings = await WorkshopEndpoints.EnsureRequestTypeBindingsAsync(db, clock, ct);
        // Car/suv/van/pickup never use the motorcycle geared/automatic template (doc 59 §8).
        var isCarFamily = assetKind is AssetKinds.Car or AssetKinds.Suv or AssetKinds.Van or AssetKinds.Pickup;
        // Explicit types → settings bindings. Legacy omit → keep old intake: checklist when motorType is sent.
        var useMotorcycleChecklist = checklist.ChecklistsEnabled && !useCarChecklist && !isCarFamily && (requestTypesOmitted
            ? motorType is not null && MotorTypes.Motorcycle.Contains(motorType)
            : WorkshopEndpoints.NeedsMotorcycleChecklist(requestTypes, requestTypesOmitted: false, bindings));
        if (useCarChecklist)
            motorType = MotorTypes.Car;
        else if (motorType == MotorTypes.Car)
            errors["motorType"] = ["چک‌لیست خودرو در تنظیمات خاموش است یا وسیله موتورسیکلت است."];
        if (useMotorcycleChecklist && motorType is null)
            errors["motorType"] = ["نوع موتور برای چک‌لیست لازم است."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        // Snapshot template rows onto the case. Incomplete required ticks no longer block create
        // (work-start gate is a later slice).
        var template = new List<ChecklistTemplateItem>();
        var tickById = new Dictionary<Guid, WorkshopEndpoints.ChecklistTick>();
        var useChecklist = useCarChecklist || useMotorcycleChecklist;
        if (useChecklist && motorType is not null)
        {
            if (useCarChecklist)
                await WorkshopEndpoints.EnsureTemplateDefaultsAsync(db, MotorTypes.Car, clock.UtcNow, ct);
            template = await db.ChecklistTemplateItems.AsNoTracking().Where(t => t.MotorType == motorType && t.IsActive)
                .OrderBy(t => t.SortOrder).ThenBy(t => t.CreatedAt).ToListAsync(ct);
            foreach (var tick in req.Checklist ?? [])
                if (tick.ItemId is { } tickId) tickById[tickId] = tick;
        }

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Mobile == mobile, ct);
        if (customer is null)
        {
            customer = new Customer
            {
                Mobile = mobile, FullName = string.IsNullOrWhiteSpace(req.CustomerName) ? null : req.CustomerName.Trim(),
                CreatedAt = now, UpdatedAt = now,
            };
            db.Customers.Add(customer);
        }
        else if (string.IsNullOrEmpty(customer.FullName) && !string.IsNullOrWhiteSpace(req.CustomerName))
        {
            customer.FullName = req.CustomerName.Trim();
        }

        Guid? assetId = null;
        if (req.AssetId is { } aid)
        {
            if (!await db.Assets.AnyAsync(a => a.Id == aid && a.CustomerId == customer.Id, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["assetId"] = ["این وسیله متعلق به این مشتری نیست."] });
            assetId = aid;
        }
        else if (req.NewAsset is { } newAsset)
        {
            var asset = new Asset
            {
                CustomerId = customer.Id, Kind = newAsset.Kind ?? AssetKinds.Vehicle, Title = newAsset.Title!.Trim(),
                Identifier = string.IsNullOrWhiteSpace(newAsset.Identifier) ? null : newAsset.Identifier.Trim(),
                Attributes = ToJson(newAsset.Attributes), CreatedAt = now,
            };
            db.Assets.Add(asset);
            assetId = asset.Id;
        }

        var requireAssignee = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == me.RequiredMembership.TenantId).Select(t => t.RequireAssigneeOnIntake).SingleAsync(ct);
        if (requireAssignee && req.AssigneeId is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["assigneeId"] = ["پرونده باید به یک همکار سپرده شود."] });

        if (req.AssigneeId is { } assignee)
        {
            if (!me.RequiredMembership.Has(Permissions.CasesAssign))
                return Results.Problem(statusCode: 403, title: "اجازه تخصیص پرونده را ندارید.");
            if (!await IsAssignable(db, assignee, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["assigneeId"] = ["این همکار قابل تخصیص نیست."] });
        }

        if (req.ParentCaseId is { } parentId && !await db.Cases.AnyAsync(c => c.Id == parentId && c.CustomerId == customer.Id, ct))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["parentCaseId"] = ["پرونده قبلی پیدا نشد."] });

        var workflow = await db.Workflows.AsNoTracking().Include(w => w.Stages).SingleAsync(w => w.IsDefault, ct);
        var firstStage = workflow.Stages.Where(s => s.IsActive && !s.IsTerminal).OrderBy(s => s.Order).First();

        var tenantId = me.RequiredMembership.TenantId;
        var number = (await db.Database
            .SqlQuery<long>($"UPDATE \"Tenants\" SET \"LastCaseNumber\" = \"LastCaseNumber\" + 1 WHERE \"Id\" = {tenantId} RETURNING \"LastCaseNumber\" AS \"Value\"")
            .ToListAsync(ct)).Single();

        var c = new Case
        {
            Number = number, CustomerId = customer.Id, AssetId = assetId, WorkflowId = workflow.Id, StageId = firstStage.Id,
            AssigneeId = req.AssigneeId, Request = request, OdometerKm = req.OdometerKm,
            RequestedServices = services ?? [], ReportedProblems = problems ?? [], RequestTypes = requestTypes,
            FuelLevel = req.FuelLevel,
            BodyStatus = req.BodyStatus, BodyNotes = NullIfEmpty(req.BodyNotes),
            EstimatedAmountRials = req.EstimatedAmountRials, PromisedAt = req.PromisedAt?.ToUniversalTime(),
            IntakeChecklist = ToJson(req.Intake), MotorType = motorType,
            ParentCaseId = req.ParentCaseId, Relation = req.ParentCaseId is null ? null : req.Relation ?? CaseRelations.Comeback,
            OpenedAt = now, StageEnteredAt = now, OpenedBy = userId,
            TrackingCode = Arte.Api.Tracking.TrackingCodes.New(),
        };
        db.Cases.Add(c);
        var order = 0;
        foreach (var t in template)
        {
            tickById.TryGetValue(t.Id, out var tick);
            var done = tick?.IsChecked == true;
            db.CaseChecklistItems.Add(new CaseChecklistItem
            {
                CaseId = c.Id, TemplateItemId = t.Id, Group = t.Group, Title = t.Title, IsRequired = t.IsRequired, IsChecked = done,
                Note = NullIfEmpty(tick?.Note), SortOrder = ++order, CheckedBy = done ? userId : null, CheckedAt = done ? now : null,
            });
        }
        AddEvent(db, c, CaseEventTypes.Opened, userId, now, new
        {
            c.Number, Stage = firstStage.Name, c.Request, c.RequestedServices, c.ReportedProblems, c.RequestTypes,
            c.OdometerKm, c.ParentCaseId,
            ChecklistSource = useCarChecklist ? MotorTypes.Car
                : useMotorcycleChecklist ? ChecklistBindingSources.Motorcycle
                : ChecklistBindingSources.None,
            ChecklistRows = template.Count,
        });
        if (c.AssigneeId is not null) AddEvent(db, c, CaseEventTypes.Assigned, userId, now, new { To = await MemberName(db, c.AssigneeId.Value, ct) });

        await CaseServiceSync.EnsureFromRequestedServicesAsync(db, c, c.RequestedServices, userId, clock, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Intake checkbox: omit or true → keep current behaviour; false skips CaseOpened SMS for this create.
        string? smsNotice = null;
        if (req.SendCustomerSms != false)
            smsNotice = await notifier.NotifyAsync(c, MessageKeys.CaseOpened, ct);
        return Results.Created($"/api/v1/cases/{c.Id}", new { c.Id, c.Number, SmsNotice = smsNotice });
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateCase req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var managerFields = req.EstimatedAmountRials is not null || req.PromisedAt is not null || req.CustodyStatus is not null || req.Intake is not null
                            || req.FuelLevel is not null || req.BodyStatus is not null || req.BodyNotes is not null;
        if (managerFields && !m.Has(Permissions.CasesCreate)) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (!managerFields && !CaseAccess.CanWorkOn(m, c) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");

        var errors = new Dictionary<string, string[]>();
        if (req.Request is { Length: > 2000 }) errors["request"] = ["توضیحات حداکثر ۲۰۰۰ حرف."];
        if (req.ReportedProblems is { Length: > 20 } || req.ReportedProblems?.Any(x => x is null || x.Length > 60) == true)
            errors["reportedProblems"] = ["حداکثر ۲۰ ایراد، هر کدام تا ۶۰ حرف."];
        ValidateIntakeFields(errors, req.RequestedServices, req.FuelLevel, req.BodyStatus, req.BodyNotes);
        if (req.Diagnosis is { Length: > 4000 }) errors["diagnosis"] = ["حداکثر ۴۰۰۰ حرف."];
        if (req.OdometerKm is < 0 or > 2_000_000) errors["odometerKm"] = ["کیلومتر نامعتبر است."];
        if (req.EstimatedAmountRials is < 0) errors["estimatedAmountRials"] = ["مبلغ نامعتبر است."];
        if (req.CustodyStatus is not null and not (CustodyStatuses.InShop or CustodyStatuses.WithCustomer)) errors["custodyStatus"] = ["وضعیت نامعتبر است."];
        if (ValidateIntake(req.Intake) is { } intakeError) errors["intake"] = [intakeError];
        string[]? requestTypes = null;
        if (req.RequestTypes is not null)
        {
            if (!CaseRequestTypes.TryNormalize(req.RequestTypes, out var normalized, out var typeErr))
                errors["requestTypes"] = [typeErr!];
            else
                requestTypes = normalized;
        }
        if (!CaseServiceLifecycle.ItemsActions.IsValid(req.RemovedServicesItemsAction))
            errors["removedServicesItemsAction"] = ["انتخاب کالاها نامعتبر است."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        // Two-way list (doc 45): a title taken off the customer's request cancels its service on the case.
        var removedServices = new List<CaseService>();
        if (req.RequestedServices is not null)
        {
            var keep = new HashSet<string>(CleanServices(req.RequestedServices) ?? [], StringComparer.Ordinal);
            var removedTitles = c.RequestedServices.Where(t => !keep.Contains(t)).Distinct(StringComparer.Ordinal).ToList();
            if (removedTitles.Count > 0)
            {
                removedServices = await db.CaseServices
                    .Where(s => s.CaseId == c.Id && s.Status != CaseServiceStatuses.Cancelled && removedTitles.Contains(s.Title))
                    .ToListAsync(ct);
                if (removedServices.Count > 0 && !CaseServiceAccess.CanManageOnCase(m, c))
                    return Results.Problem(statusCode: 403, title: "حذف خدمت از درخواست فقط برای مسئول پرونده است.");
                foreach (var svc in removedServices)
                    if (await CaseServiceLifecycle.CannotCancelAsync(db, svc, ct) is { } cannot)
                        return Results.Problem(statusCode: 409, title: cannot, extensions: new Dictionary<string, object?> { ["code"] = "service_wage_granted" });
            }
        }

        var changed = new Dictionary<string, object?>();
        if (req.Request is not null && req.Request.Trim() != c.Request) { c.Request = req.Request.Trim(); changed["request"] = c.Request; }
        if (req.RequestedServices is not null)
        {
            var next = CleanServices(req.RequestedServices) ?? [];
            if (!next.SequenceEqual(c.RequestedServices)) { c.RequestedServices = next; changed["requestedServices"] = c.RequestedServices; }
        }
        if (req.ReportedProblems is not null) { c.ReportedProblems = CleanServices(req.ReportedProblems) ?? []; changed["reportedProblems"] = c.ReportedProblems; }
        if (requestTypes is not null && !requestTypes.SequenceEqual(c.RequestTypes)) { c.RequestTypes = requestTypes; changed["requestTypes"] = c.RequestTypes; }
        if (req.FuelLevel is not null && req.FuelLevel != c.FuelLevel) { c.FuelLevel = req.FuelLevel; changed["fuelLevel"] = c.FuelLevel; }
        if (req.BodyStatus is not null && req.BodyStatus != c.BodyStatus) { c.BodyStatus = req.BodyStatus; changed["bodyStatus"] = c.BodyStatus; }
        if (req.BodyNotes is not null && req.BodyNotes.Trim() != (c.BodyNotes ?? "")) { c.BodyNotes = NullIfEmpty(req.BodyNotes); changed["bodyNotes"] = c.BodyNotes; }
        if (req.Diagnosis is not null && req.Diagnosis.Trim() != (c.Diagnosis ?? "")) { c.Diagnosis = NullIfEmpty(req.Diagnosis); changed["diagnosis"] = c.Diagnosis; }
        if (req.OdometerKm is not null && req.OdometerKm != c.OdometerKm) { c.OdometerKm = req.OdometerKm; changed["odometerKm"] = c.OdometerKm; }
        if (req.EstimatedAmountRials is not null && req.EstimatedAmountRials != c.EstimatedAmountRials) { c.EstimatedAmountRials = req.EstimatedAmountRials; changed["estimatedAmountRials"] = c.EstimatedAmountRials; }
        if (req.PromisedAt is not null && req.PromisedAt != c.PromisedAt) { c.PromisedAt = req.PromisedAt.Value.ToUniversalTime(); changed["promisedAt"] = c.PromisedAt; }
        if (req.Intake is not null) { c.IntakeChecklist = ToJson(req.Intake); changed["intake"] = req.Intake; }

        var now = clock.UtcNow;
        if (req.CustodyStatus is not null && req.CustodyStatus != c.CustodyStatus)
        {
            c.CustodyStatus = req.CustodyStatus;
            AddEvent(db, c, CaseEventTypes.CustodyChanged, me.RequiredUserId, now, new { c.CustodyStatus });
        }
        if (changed.Count > 0) AddEvent(db, c, CaseEventTypes.Updated, me.RequiredUserId, now, changed);
        foreach (var svc in removedServices)
            await CaseServiceLifecycle.CancelAsync(db, c, svc, CaseServiceLifecycle.RemovedFromRequestReason,
                req.RemovedServicesItemsAction, "requested_services", me.RequiredUserId, now, ct);
        // New requested-service titles become CaseService rows; existing rows are never rewritten/deleted here.
        if (changed.ContainsKey("requestedServices"))
            await CaseServiceSync.EnsureFromRequestedServicesAsync(db, c, c.RequestedServices, me.RequiredUserId, clock, ct);

        return await SaveOr409(db, ct, async () => Results.Ok(await BuildDetail(c, m, db, ct)));
    }

    private static async Task<IResult> TransitionAsync(Guid id, Guid transitionId, RunTransition req, RequestUser me,
        ArteDbContext db, IClock clock, Arte.Api.Tracking.CustomerNotifier notifier, Arte.Api.Surveys.SurveyService surveys,
        Arte.Api.Push.PushNotifier push, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var t = await db.Transitions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transitionId && x.WorkflowId == c.WorkflowId, ct);
        if (t is null) return Results.NotFound();
        if (t.FromStageId != c.StageId)
            return Results.Problem(statusCode: 409, title: "وضعیت پرونده در این فاصله تغییر کرده است. صفحه را تازه کنید.");
        if (!CaseAccess.CanRun(m, c, t)) return Results.Problem(statusCode: 403, title: "اجازه این اقدام را ندارید.");
        if (t.UnlessStageKey is { } unless && await db.Stages.AnyAsync(s => s.WorkflowId == c.WorkflowId && s.Key == unless && s.IsActive, ct))
            return Results.Problem(statusCode: 409, title: "این اقدام در روند فعلی کسب‌وکار وجود ندارد.");

        var reason = req.Reason?.Trim();
        if (t.RequiresReason && string.IsNullOrEmpty(reason))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["برای این اقدام دلیل لازم است."] });
        if (reason is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل حداکثر ۵۰۰ حرف."] });

        var stages = await db.Stages.AsNoTracking().Where(s => s.Id == t.FromStageId || s.Id == t.ToStageId).ToDictionaryAsync(s => s.Id, ct);
        var from = stages[t.FromStageId];
        var to = stages[t.ToStageId];
        if (!to.IsActive) return Results.Problem(statusCode: 409, title: "این مرحله غیرفعال است.");

        // Waiting stages say why. Approval is implied; for parts, who brings them must be chosen.
        string? waitReason = null;
        if (to.Category == StageCategories.Waiting)
        {
            waitReason = req.WaitReason ?? (to.Key == "awaiting_approval" ? WaitReasons.CustomerApproval : null);
            if (to.Key == "awaiting_parts" && (waitReason is null || !WaitReasons.Parts.Contains(waitReason)))
                return Results.Problem(statusCode: 400, title: "مشخص کنید قطعه را چه کسی تهیه می‌کند.",
                    extensions: new Dictionary<string, object?> { ["code"] = "wait_reason_required", ["options"] = WaitReasons.Parts });
            if (waitReason is not null && !WaitReasons.All.Contains(waitReason))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["waitReason"] = ["علت انتظار نامعتبر است."] });
        }

        // Entering active work requires every required checklist row on the case to be ticked.
        // Cancel / waiting / staying in active are not blocked here (create already allowed incomplete).
        if (to.Category == StageCategories.Active && from.Category != StageCategories.Active)
        {
            var missing = await db.CaseChecklistItems.AsNoTracking()
                .Where(i => i.CaseId == c.Id && i.IsRequired && !i.IsChecked)
                .OrderBy(i => i.SortOrder).Select(i => i.Title).Take(6).ToListAsync(ct);
            if (missing.Count > 0)
            {
                var shown = missing.Take(5).ToList();
                var more = missing.Count > 5 ? $" و {missing.Count - 5} مورد دیگر" : "";
                return Results.Problem(statusCode: 409,
                    title: $"چک‌لیست اجباری ناقص است؛ اول این موارد را تکمیل کنید: {string.Join("، ", shown)}{more}",
                    extensions: new Dictionary<string, object?> { ["code"] = "checklist_incomplete", ["missing"] = shown });
            }
        }

        // When the business asks for payment first, work and buying parts wait until some payment is recorded.
        if (to.Key is "repairing" or "awaiting_parts"
            && await db.Tenants.Where(x => x.Id == c.TenantId).Select(x => x.RequirePaymentBeforeWork).SingleAsync(ct)
            && !await db.Payments.AnyAsync(p => p.CaseId == c.Id, ct))
            return Results.Problem(statusCode: 409, title: "طبق تنظیمات، شروع کار و تهیه قطعه بعد از ثبت پرداخت مشتری است.",
                extensions: new Dictionary<string, object?> { ["code"] = "payment_required" });

        if (to.Category == StageCategories.Cancelled && from.Key == "delivered")
            return Results.Problem(statusCode: 409, title: "لغو پرونده بعد از تحویل ممکن نیست.");

        // Reopen label is «در ضمانت»: when WarrantyUntil is set and already past, block. Null = allow (no warranty recorded).
        if (from.Key == "delivered" && !to.IsTerminal)
        {
            if (c.WarrantyUntil is { } until && clock.UtcNow > until)
                return Results.Problem(statusCode: 409, title: "مدت ضمانت این پرونده تمام شده است؛ بازگشایی در ضمانت ممکن نیست.",
                    extensions: new Dictionary<string, object?> { ["code"] = "warranty_expired", ["warrantyUntil"] = until });
        }

        // Delivery with money still owed must be an explicit decision (نسیه), and starts the warranty.
        long creditRials = 0;
        DateTimeOffset? warrantyUntil = null;
        List<CaseItem> deliveryItems = [];
        if (to.Key == "delivered" && c.Flow == CaseFlows.Quick)
            await QuickIntake.ApproveForDeliveryAsync(db, c, me.RequiredUserId, clock.UtcNow, ct);

        if (to.Key == "delivered")
        {
            // Quick intake has no separate approval step: services were just auto-approved.
            if (c.Flow != CaseFlows.Quick
                && await db.CaseServices.AnyAsync(s => s.CaseId == c.Id, ct)
                && await CaseServiceEndpoints.AnyServiceBlocksDeliveryAsync(db, c.Id, ct))
                return Results.Problem(statusCode: 409, title: "همهٔ خدمات لازم هنوز تأیید نشده‌اند.",
                    extensions: new Dictionary<string, object?> { ["code"] = "services_incomplete" });

            deliveryItems = await db.CaseItems.AsNoTracking().Where(i => i.CaseId == c.Id).ToListAsync(ct);
            var payments = await db.Payments.AsNoTracking().Where(p => p.CaseId == c.Id).ToListAsync(ct);
            creditRials = CaseMoney.Of(deliveryItems, payments).BalanceRials;
            if (creditRials > 0 && req.AllowCredit != true)
                return Results.Problem(statusCode: 409, title: "این پرونده مانده حساب دارد.",
                    extensions: new Dictionary<string, object?> { ["code"] = "balance_due", ["balanceRials"] = creditRials });
            var warrantyDays = deliveryItems.Where(i => i.Billable && i.DeletedAt == null).Max(i => i.WarrantyDays);
            if (warrantyDays is > 0) warrantyUntil = clock.UtcNow.AddDays(warrantyDays.Value);
        }

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        c.StageId = to.Id;
        c.StageEnteredAt = now;
        c.WaitReason = waitReason;
        if (to.Key == "delivered")
        {
            c.WarrantyUntil = warrantyUntil;
            c.CreditDueAt = creditRials > 0 ? req.CreditDueAt?.ToUniversalTime() : null;
            if (creditRials > 0) AddEvent(db, c, CaseEventTypes.Credit, userId, now, new { BalanceRials = creditRials, DueAt = c.CreditDueAt });
        }
        AddEvent(db, c, CaseEventTypes.StageChanged, userId, now,
            new { From = from.Name, To = to.Name, FromKey = from.Key, ToKey = to.Key, to.Category, Action = t.Label, Reason = reason, WaitReason = waitReason });

        if (from.IsTerminal && !to.IsTerminal)
        {
            c.ClosedAt = null;
            c.CustodyStatus = CustodyStatuses.InShop;
            AddEvent(db, c, CaseEventTypes.Reopened, userId, now, new { Reason = reason });
            await surveys.CancelUnsentAsync(c.Id, ct);
        }
        if (to.IsTerminal) c.ClosedAt = now;
        if (to.Key == "delivered")
        {
            // Reopen and a later delivery must not move the first delivery (report months stay put).
            if (c.FirstDeliveredAt is null) c.FirstDeliveredAt = now;
            c.CustodyStatus = CustodyStatuses.WithCustomer;
            AddEvent(db, c, CaseEventTypes.Delivered, userId, now, new { c.OdometerKm });
            await surveys.ScheduleOnDeliveryAsync(c, ct);
        }
        if (to.Category == StageCategories.Cancelled) AddEvent(db, c, CaseEventTypes.Cancelled, userId, now, new { Reason = reason });
        if (to.Key == "delivered")
        {
            // Cases with services pay each recorded performer from THEIR service (idempotent per performer);
            // cases without any service keep the legacy case-level grant on the assignee.
            if (await CaseServiceWages.CaseHasServicesAsync(db, c.Id, ct))
                await CaseServiceWages.GrantAtDeliveryAsync(db, c, userId, now, ct);
            else
                await GrantCommissionOnce(db, c, deliveryItems, now, ct);
        }

        return await SaveOr409(db, ct, async () =>
        {
            string? smsNotice = null;
            if (to.Key == "ready") smsNotice = await notifier.NotifyAsync(c, MessageKeys.CaseReady, ct);
            else if (to.Key == "delivered") smsNotice = await notifier.NotifyAsync(c, MessageKeys.CaseDelivered, ct);
            else if (to.Key == "awaiting_parts" && waitReason == WaitReasons.CustomerParts)
                smsNotice = await notifier.NotifyAsync(c, MessageKeys.CaseWaitingPart, ct);
            else if (to.Key == "review") await notifier.NotifyMastersAsync(c, userId, ct);

            // Push to the people who run the business: work started, finished, delivered.
            var pushTitle = to.Key switch
            {
                "repairing" when from.Key != "review" => "کار شروع شد",
                "review" => "کار تمام شد؛ منتظر بررسی استاد",
                "ready" => "کار تمام شد؛ آماده تحویل",
                "delivered" => "وسیله تحویل داده شد",
                _ => null,
            };
            if (pushTitle is not null && !c.IsSample) await push.CaseEventAsync(c.Id, c.Number, userId, pushTitle, Permissions.CasesCreate, ct);
            return Results.Ok(await BuildDetail(c, m, db, ct, smsNotice));
        });
    }

    private static async Task<IResult> AssignAsync(Guid id, Assign req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return Results.NotFound();
        if (req.AssigneeId is { } a && !await IsAssignable(db, a, ct))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["assigneeId"] = ["این همکار قابل تخصیص نیست."] });
        if (c.AssigneeId == req.AssigneeId) return Results.Ok(await BuildDetail(c, me.RequiredMembership, db, ct));

        c.AssigneeId = req.AssigneeId;
        AddEvent(db, c, CaseEventTypes.Assigned, me.RequiredUserId, clock.UtcNow,
            new { To = req.AssigneeId is null ? null : await MemberName(db, req.AssigneeId.Value, ct) });
        return await SaveOr409(db, ct, async () => Results.Ok(await BuildDetail(c, me.RequiredMembership, db, ct)));
    }

    private static async Task<IResult> NoteAsync(Guid id, Note req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        if (!CaseAccess.CanWorkOn(me.RequiredMembership, c) && !me.RequiredMembership.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        var text = req.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2000)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["متن یادداشت لازم است (حداکثر ۲۰۰۰ حرف)."] });

        AddEvent(db, c, CaseEventTypes.NoteAdded, me.RequiredUserId, clock.UtcNow, new { Text = text });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock,
        Arte.Api.Surveys.SurveyService surveys, CancellationToken ct)
    {
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return Results.NotFound();
        if (await db.CaseCommissionGrants.AnyAsync(g => g.CaseId == c.Id, ct)
            || await db.CaseServiceWageGrants.AnyAsync(g => g.CaseId == c.Id, ct))
            return Results.Problem(statusCode: 409, title: "این پرونده دستمزد دارد و حذف نمی‌شود.");
        await surveys.CancelUnsentAsync(c.Id, ct);
        var now = clock.UtcNow;
        c.DeletedAt = now;
        c.DeletedBy = me.RequiredUserId;
        AddEvent(db, c, CaseEventTypes.Deleted, me.RequiredUserId, now, new { });
        return await SaveOr409(db, ct, () => Task.FromResult(Results.NoContent()));
    }

    private static async Task<IResult> RestoreAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, ct);
        if (c is null) return Results.NotFound();
        if (!await db.Customers.AnyAsync(x => x.Id == c.CustomerId, ct))
            return Results.Problem(statusCode: 409, title: "ابتدا مشتری این پرونده را بازگردانید.");
        c.DeletedAt = null;
        c.DeletedBy = null;
        AddEvent(db, c, CaseEventTypes.Restored, me.RequiredUserId, clock.UtcNow, new { });
        return await SaveOr409(db, ct, async () => Results.Ok(await BuildDetail(c, me.RequiredMembership, db, ct)));
    }

    /// <summary>Mark a job as stopped (or moving again) without changing its stage, e.g. "منتظر تصمیم استاد".</summary>
    private static async Task<IResult> SetWaitAsync(Guid id, SetWait req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CaseAccess.CanWorkOn(m, c) && !m.Has(Permissions.CasesCreate)) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (req.WaitReason is not null && !WaitReasons.All.Contains(req.WaitReason))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["waitReason"] = ["علت انتظار نامعتبر است."] });
        if (c.WaitReason == req.WaitReason) return Results.Ok(await BuildDetail(c, m, db, ct));

        c.WaitReason = req.WaitReason;
        AddEvent(db, c, CaseEventTypes.WaitChanged, me.RequiredUserId, clock.UtcNow, new { c.WaitReason });
        return await SaveOr409(db, ct, async () => Results.Ok(await BuildDetail(c, m, db, ct)));
    }

    /// <summary>
    /// Operational inbox for the home screen: what needs attention now and why, instead of bare counts.
    /// Technicians get their own jobs; managers get the whole shop.
    /// </summary>
    private static async Task<IResult> InboxAsync(RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var now = clock.UtcNow;
        var cases = db.Cases.AsNoTracking();
        var seeAll = CaseAccess.CanSeeAll(m);
        cases = CaseServiceAccess.ApplyCaseListVisibility(cases, db, m, mine: seeAll ? null : false);

        // Deleted cases excluded by hand: the IgnoreQueryFilters on the joins applies to the whole query.
        var open = await (
            from c in cases
            where c.DeletedAt == null
            join s in db.Stages on c.StageId equals s.Id
            where !s.IsTerminal
            join cu in db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.CustomerId equals cu.Id
            join a in db.Assets.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.AssetId equals a.Id into aj
            from a in aj.DefaultIfEmpty()
            join mem in db.Memberships on c.AssigneeId equals mem.Id into mj
            from mem in mj.DefaultIfEmpty()
            orderby c.StageEnteredAt
            select new
            {
                c.Id, c.Number, CustomerName = cu.FullName, CustomerMobile = cu.Mobile,
                AssetTitle = a == null ? null : a.Title, AssetIdentifier = a == null ? null : a.Identifier,
                Stage = new { s.Id, s.Key, s.Name, s.Category, s.Color, s.IsTerminal },
                AssigneeName = mem == null ? null : mem.DisplayName ?? mem.User!.Mobile,
                c.AssigneeId, c.StageEnteredAt, c.PromisedAt, c.Request, c.RequestedServices, c.ReportedProblems, c.RequestTypes, c.WaitReason, c.OpenedAt,
                c.OdometerKm, c.FuelLevel, c.Flow, AssetKind = a == null ? null : a.Kind,
                LastEvent = db.CaseEvents.Where(e => e.CaseId == c.Id).OrderByDescending(e => e.Id)
                    .Select(e => new { e.Type, e.OccurredAt, e.Data }).FirstOrDefault(),
            })
            .Take(500).ToListAsync(ct);

        var myServiceCases = await CaseServiceAccess.ActiveAssignedCaseIdsAsync(db, m.Id, ct);
        var totals = await BillingEndpoints.Totals(db, open.Select(o => o.Id).ToList(), ct);
        var openIds = open.Select(o => o.Id).ToList();
        var pendingReceipts = await db.CustomerReceipts.AsNoTracking()
            .Where(r => openIds.Contains(r.CaseId) && r.Status == ReceiptStatuses.Pending)
            .GroupBy(r => r.CaseId)
            .Select(g => new { CaseId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CaseId, x => x.Count, ct);
        var newServiceCounts = openIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await (
                from r in db.NotificationRecipients.AsNoTracking()
                join n in db.Notifications.AsNoTracking() on r.NotificationId equals n.Id
                where r.MembershipId == m.Id && r.ReadAt == null
                      && n.Type == NotificationTypes.ServiceAssigned
                      && n.CaseId != null && openIds.Contains(n.CaseId.Value)
                group n by n.CaseId!.Value into g
                select new { CaseId = g.Key, Count = g.Count() }
            ).ToDictionaryAsync(x => x.CaseId, x => x.Count, ct);
        var cards = open.Select(i =>
        {
            var newCount = newServiceCounts.GetValueOrDefault(i.Id);
            return new
            {
                BalanceRials = totals.GetValueOrDefault(i.Id)?.BalanceRials ?? 0,
                TotalRials = totals.GetValueOrDefault(i.Id)?.TotalRials ?? 0,
                PaidRials = totals.GetValueOrDefault(i.Id)?.PaidRials ?? 0,
                PendingReceipts = pendingReceipts.GetValueOrDefault(i.Id),
                i.OdometerKm, i.FuelLevel, i.Flow, i.AssetKind,
                i.Id, i.Number, i.CustomerName, i.CustomerMobile, i.AssetTitle, i.AssetIdentifier, i.Stage,
                i.AssigneeName, i.StageEnteredAt, i.PromisedAt, i.Request, i.RequestedServices, i.ReportedProblems,
                RequestTypes = CaseRequestTypes.Effective(i.RequestTypes),
                i.WaitReason, i.OpenedAt,
                Mine = i.AssigneeId == m.Id || myServiceCases.Contains(i.Id),
                HasNewService = newCount > 0,
                NewServiceCount = newCount,
                LastEvent = i.LastEvent == null ? null : new { i.LastEvent.Type, i.LastEvent.OccurredAt, Data = i.LastEvent.Data?.RootElement },
                Reasons = CaseAlerts.All(i.Stage.Category, i.AssigneeId, i.StageEnteredAt, i.PromisedAt, i.WaitReason, now, seeAll, i.Stage.Key),
                Alert = CaseAlerts.Primary(false, i.Stage.Category, i.AssigneeId, i.StageEnteredAt, i.PromisedAt, i.WaitReason, now),
            };
        }).ToList();

        var today = CaseAlerts.TehranDay(now);
        return Results.Ok(new
        {
            Role = m.Role,
            NeedsAction = seeAll ? cards.Where(c => c.Reasons.Count > 0 && c.Stage.Category != StageCategories.Done).ToList() : [],
            // Delivered cases whose customer was unhappy, until someone marks the follow-up.
            LowSatisfaction = seeAll ? await Arte.Api.Surveys.SurveyEndpoints.NeedsFollowUpAsync(db, ct) : [],
            Mine = cards.Where(c => c.Mine).ToList(),
            Ready = cards.Where(c => CaseQueue.IsReady(c.Stage.Category, c.Stage.IsTerminal)).ToList(),
            Blocked = cards.Where(c => c.WaitReason is not null)
                .GroupBy(c => c.WaitReason!).Select(g => new { Reason = g.Key, Cases = g.ToList() }).ToList(),
            DueToday = cards.Where(c => c.PromisedAt is { } p && CaseAlerts.TehranDay(p) <= today).ToList(),
            Stats = new
            {
                Open = cards.Count,
                Active = cards.Count(c => CaseQueue.IsInProgress(c.Stage.Key)),
                Waiting = cards.Count(c => CaseQueue.IsWaiting(c.Stage.Category)),
                Ready = cards.Count(c => CaseQueue.IsReady(c.Stage.Category, c.Stage.IsTerminal)),
                OpenedToday = await cases.CountAsync(c => c.OpenedAt >= CaseAlerts.TehranMidnightUtc(now), ct),
                DeliveredToday = await (from c in cases join s in db.Stages on c.StageId equals s.Id
                                        where s.Key == "delivered" && c.ClosedAt >= CaseAlerts.TehranMidnightUtc(now) select c).CountAsync(ct),
                Unassigned = open.Count(o => o.AssigneeId == null && !CaseQueue.IsReady(o.Stage.Category, o.Stage.IsTerminal)),
                Blocked = cards.Count(c => c.WaitReason is not null),
                ReadyBalanceRials = cards.Where(c => CaseQueue.IsReady(c.Stage.Category, c.Stage.IsTerminal)).Sum(c => Math.Max(0, c.BalanceRials)),
            },
        });
    }

    // ───────── helpers ─────────

    /// <summary>
    /// First delivery only. A later reopen and redelivery must not add a second grant or delete the first.
    /// ARTE-21: legacy path for cases WITHOUT any <see cref="CaseService"/> row. Cases with services are paid per
    /// performer by <see cref="CaseServiceWages.GrantAtDeliveryAsync"/> instead (doc 39 §7 / §10.1-9).
    /// </summary>
    private static async Task GrantCommissionOnce(ArteDbContext db, Case c, IReadOnlyList<CaseItem> items, DateTimeOffset now, CancellationToken ct)
    {
        if (c.AssigneeId is not { } assigneeId) return;
        if (await db.CaseCommissionGrants.AnyAsync(g => g.CaseId == c.Id, ct)) return;
        var assignee = await db.Memberships.AsNoTracking().SingleOrDefaultAsync(m => m.Id == assigneeId, ct);
        if (assignee is null) return;
        var pay = Commission.For(items, assignee);
        db.CaseCommissionGrants.Add(new CaseCommissionGrant
        {
            CaseId = c.Id,
            MembershipId = assignee.Id,
            BaseRials = pay.BaseRials,
            CommissionRials = pay.CommissionRials,
            CommissionType = assignee.CommissionType,
            CommissionPercent = assignee.CommissionPercent,
            CommissionFixedRials = assignee.CommissionFixedRials,
            CommissionBase = assignee.CommissionBase,
            GrantedAt = now,
        });
    }

    private static async Task<object> BuildTechnicianBillingAsync(ArteDbContext db, Case c, Membership m, CancellationToken ct)
    {
        var assignedIds = await CaseServiceAccess.AssignedServiceIdsOnCaseAsync(db, m, c, ct);
        if (assignedIds.Count == 0 || m.IsApprentice) return MinimalBillingView();

        var services = await db.CaseServices.AsNoTracking()
            .Where(s => s.CaseId == c.Id && assignedIds.Contains(s.Id) && s.Status != CaseServiceStatuses.Cancelled)
            .OrderBy(s => s.SortOrder).ThenBy(s => s.CreatedAt)
            .Select(s => new { s.Id, s.Title, s.AgreedPriceRials, s.Status })
            .ToListAsync(ct);

        var performers = await db.CaseServicePerformers.AsNoTracking()
            .Where(p => assignedIds.Contains(p.CaseServiceId) && p.MembershipId == m.Id && p.VoidedAt == null)
            .Select(p => new { p.CaseServiceId, p.ExpectedWageRials })
            .ToListAsync(ct);
        var wageByService = performers.ToDictionary(p => p.CaseServiceId, p => p.ExpectedWageRials);

        var myServices = services.Select(s => new
        {
            s.Id,
            s.Title,
            s.AgreedPriceRials,
            ExpectedWageRials = wageByService.TryGetValue(s.Id, out var w) ? (long?)w : null,
            s.Status,
        }).ToList();

        // Agreed customer price of assigned services (not wage + price — wage is a share of that price).
        var servicesRials = services.Sum(s => s.AgreedPriceRials);
        var wageRials = performers.Sum(p => p.ExpectedWageRials);

        return new
        {
            Items = Array.Empty<object>(),
            Payments = Array.Empty<object>(),
            Money = new
            {
                TotalRials = servicesRials,
                PaidRials = 0L,
                BalanceRials = 0L,
                PartsRials = 0L,
                LaborRials = wageRials,
                ServicesRials = servicesRials,
                DiscountRials = 0L,
                SubtotalRials = servicesRials,
                CostRials = (long?)null,
                ProfitRials = (long?)null,
                PendingProfitRials = (long?)null,
            },
            CanEditItems = false,
            CanRecordPayments = false,
            CanSeeCost = false,
            MyServices = myServices,
            RequireTransferReceipt = false,
            Terminals = (object?)null,
            Cards = (object?)null,
        };
    }

    private static object MinimalBillingView() => new
    {
        Items = Array.Empty<object>(),
        Payments = Array.Empty<object>(),
        Money = new
        {
            TotalRials = 0L, PaidRials = 0L, BalanceRials = 0L, PartsRials = 0L, LaborRials = 0L, ServicesRials = 0L,
            DiscountRials = 0L, SubtotalRials = 0L, CostRials = (long?)null, ProfitRials = (long?)null, PendingProfitRials = (long?)null,
        },
        CanEditItems = false,
        CanRecordPayments = false,
        CanSeeCost = false,
        RequireTransferReceipt = false,
        Terminals = (object?)null,
        Cards = (object?)null,
    };

    internal static void AddEvent(ArteDbContext db, Case c, string type, Guid actor, DateTimeOffset at, object data) =>
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = type, ActorUserId = actor, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, JsonOptions),
        });

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static async Task<IResult> SaveOr409(ArteDbContext db, CancellationToken ct, Func<Task<IResult>> ok)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: 409, title: "پرونده هم‌زمان توسط شخص دیگری تغییر کرد. صفحه را تازه کنید.");
        }
        return await ok();
    }

    internal static Task<bool> IsAssignable(ArteDbContext db, Guid membershipId, CancellationToken ct) =>
        db.Memberships.AnyAsync(m => m.Id == membershipId && m.IsActive
                                     && (m.Role == Roles.Owner || m.Permissions.Contains(Permissions.CasesWork)), ct);

    private static Task<string?> MemberName(ArteDbContext db, Guid membershipId, CancellationToken ct) =>
        db.Memberships.Where(m => m.Id == membershipId).Select(m => m.DisplayName ?? m.User!.Mobile).SingleOrDefaultAsync(ct);

    private static string[]? CleanServices(string[]? services) =>
        services?.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToArray();

    private static void ValidateIntakeFields(Dictionary<string, string[]> errors, string[]? services, short? fuel, string? body, string? bodyNotes)
    {
        if (services is { } sv && (sv.Length > 20 || sv.Any(s => s is null || s.Length > 60)))
            errors["requestedServices"] = ["حداکثر ۲۰ سرویس، هر کدام تا ۶۰ حرف."];
        if (fuel is < 0 or > 4) errors["fuelLevel"] = ["میزان سوخت نامعتبر است."];
        if (body is not null and not (BodyStatuses.Ok or BodyStatuses.Damaged)) errors["bodyStatus"] = ["وضعیت بدنه نامعتبر است."];
        if (bodyNotes is { Length: > 500 }) errors["bodyNotes"] = ["حداکثر ۵۰۰ حرف."];
    }

    private static string? ValidateIntake(Dictionary<string, string>? intake) =>
        intake is { } d && (d.Count > 30 || d.Any(kv => kv.Key.Length is 0 or > 40 || kv.Value is null || kv.Value.Length > 200))
            ? "حداکثر ۳۰ مورد؛ عنوان تا ۴۰ و مقدار تا ۲۰۰ حرف."
            : null;

    private static JsonDocument? ToJson(Dictionary<string, string>? d) =>
        d is null or { Count: 0 } ? null : JsonSerializer.SerializeToDocument(d);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
