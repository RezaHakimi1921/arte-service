using Arte.Api.Billing;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Tracking;

/// <summary>
/// The customer's read-only view of one case, opened from the SMS link (/t/{code}) without signing in.
/// The random code is the only key. What is shown follows the business's settings; the status, the promise
/// and the shop's contact are always shown. No mobile numbers, costs, notes or staff details leave here.
/// </summary>
public static class TrackingEndpoints
{
    /// <summary>The master's final review: an inside step the customer never sees.</summary>
    private const string InternalStageKey = "review";

    /// <summary>Tracking codes are 6–16 lower-case letters and digits; anything else is not looked up.</summary>
    /// <summary>A list (services or reported problems) as written on the case when it was opened; null when the opening event is missing.</summary>
    private static string[]? IntakeList(System.Text.Json.JsonDocument? opened, string property) =>
        opened?.RootElement.TryGetProperty(property, out var list) == true && list.ValueKind == System.Text.Json.JsonValueKind.Array
            ? list.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToArray()
            : null;

    /// <summary>
    /// Items (services or reported problems) in intake order, then the ones added later. State: "kept", "removed" (asked for at intake, no longer on
    /// the case) or "added" (put on the case after intake). Without an intake record every service counts as kept.
    /// </summary>
    internal static List<object> ListChanges(string[]? intake, string[] now)
    {
        var current = new HashSet<string>(now, StringComparer.Ordinal);
        var result = new List<object>();
        if (intake is null) return now.Select(t => (object)new { Title = t, State = "kept" }).ToList();
        var asked = new HashSet<string>(intake, StringComparer.Ordinal);
        foreach (var title in intake.Distinct(StringComparer.Ordinal))
            result.Add(new { Title = title, State = current.Contains(title) ? "kept" : "removed" });
        foreach (var title in now.Distinct(StringComparer.Ordinal).Where(t => !asked.Contains(t)))
            result.Add(new { Title = title, State = "added" });
        return result;
    }

    public static bool ValidCode(string code) =>
        code.Length is >= 6 and <= 16 && code.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch));

    public static void MapTracking(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/track/{code}", async (string code, IServiceScopeFactory scopes, CancellationToken ct) =>
        {
            if (!ValidCode(code)) return Results.NotFound();

            await using var scope = scopes.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ArteDbContext>();
            // Find the business by the code (tenant filter bypassed by name only), then read as that business.
            // Sample onboarding cases are visible on the tracking page so the shop can preview the customer link;
            // SMS to the customer is still refused for those cases.
            var found = await db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(c => c.TrackingCode == code).Select(c => new { c.Id, c.TenantId }).SingleOrDefaultAsync(ct);
            if (found is null) return Results.NotFound();
            sp.GetRequiredService<TenantContext>().Set(found.TenantId);

            var t = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == found.TenantId, ct);
            if (!t.IsActive) return Results.NotFound();
            var c = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == found.Id, ct);
            var customer = await db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking().SingleAsync(x => x.Id == c.CustomerId, ct);
            var asset = c.AssetId is null ? null : await db.Assets.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == c.AssetId, ct);
            var stages = await db.Stages.AsNoTracking().Where(s => s.WorkflowId == c.WorkflowId && s.IsActive)
                .OrderBy(s => s.Order).ToListAsync(ct);
            var current = stages.Single(s => s.Id == c.StageId);
            // The master's final review is an inside step, not the customer's business: while it runs the customer
            // sees the stage before it (the work is still being finished), and the step is never listed.
            var shown = current.Key == InternalStageKey
                ? stages.Where(s => s.Order < current.Order && s.Key != InternalStageKey).OrderByDescending(s => s.Order).FirstOrDefault() ?? current
                : current;

            // What the customer asked for at intake against what is on the case now, like a diff: an item taken off
            // is shown struck through, one added after intake is shown as new (services and reported problems). Read from the opening event, so there is
            // no extra data to keep.
            var openedData = await db.CaseEvents.AsNoTracking().Where(e => e.CaseId == c.Id && e.Type == CaseEventTypes.Opened)
                .OrderBy(e => e.Id).Select(e => e.Data).FirstOrDefaultAsync(ct);
            var serviceChanges = ListChanges(IntakeList(openedData, "requestedServices"), c.RequestedServices);
            var problemChanges = ListChanges(IntakeList(openedData, "reportedProblems"), c.ReportedProblems);

            object? timeline = null;
            if (t.TrackShowStages)
            {
                // When each stage was first reached, from the case timeline.
                var events = await db.CaseEvents.AsNoTracking().Where(e => e.CaseId == c.Id && e.Type == CaseEventTypes.StageChanged)
                    .OrderBy(e => e.Id).Select(e => new { e.OccurredAt, e.Data }).ToListAsync(ct);
                var reached = new Dictionary<string, DateTimeOffset>();
                foreach (var e in events)
                    if (e.Data?.RootElement.TryGetProperty("to", out var to) == true && to.GetString() is { } name)
                        reached.TryAdd(name, e.OccurredAt);
                var path = stages.Where(s => s.Key != InternalStageKey && s.Category != StageCategories.Cancelled
                                             && (s.Category != StageCategories.Waiting || s.Id == shown.Id)).ToList();
                timeline = path.Select(s => new
                {
                    s.Name, s.Key,
                    State = s.Id == shown.Id ? "current" : s.Order < shown.Order ? "done" : "todo",
                    At = s.Order == stages[0].Order ? c.OpenedAt : reached.TryGetValue(s.Name, out var at) ? at : (DateTimeOffset?)null,
                }).ToList();
            }

            object? items = null, money = null;
            if (t.TrackShowItems || t.TrackShowAmounts)
            {
                var all = await db.CaseItems.AsNoTracking().Where(i => i.CaseId == c.Id).OrderBy(i => i.AddedAt).ToListAsync(ct);
                if (t.TrackShowItems)
                    items = all.Select(i => new
                    {
                        i.Kind, i.Title, i.Quantity, i.Status, i.Supplier,
                        LineTotalRials = t.TrackShowAmounts ? i.LineTotalRials : (long?)null,
                        DiscountRials = t.TrackShowAmounts && i.AppliedDiscountRials > 0 ? i.AppliedDiscountRials : (long?)null,
                        // So the customer link can say «جبران خسارت» instead of «تخفیف» when linked.
                        CustomerDamageId = t.TrackShowAmounts ? i.CustomerDamageId : null,
                    }).ToList();
                if (t.TrackShowAmounts)
                {
                    var payments = await db.Payments.AsNoTracking().Where(p => p.CaseId == c.Id).ToListAsync(ct);
                    var m = CaseMoney.Of(all, payments);
                    var damageCompensationRials = all.Where(i => i.CustomerDamageId != null).Sum(i => i.AppliedDiscountRials);
                    var manualDiscountRials = Math.Max(0, m.DiscountRials - damageCompensationRials);
                    // Split so the invoice never calls damage compensation a "discount".
                    money = new
                    {
                        m.TotalRials, m.PaidRials, m.BalanceRials, m.SubtotalRials, m.DiscountRials,
                        DamageCompensationRials = damageCompensationRials,
                        ManualDiscountRials = manualDiscountRials,
                        // Every payment step, oldest first, so a part-paid invoice shows how it was settled.
                        Payments = payments.OrderBy(p => p.PaidAt).Select(p => new { p.AmountRials, p.Method, p.PaidAt }).ToList(),
                    };
                }
            }

            // Any case timeline entry (item, payment, note, photo, stage…) moves "last updated" — not only stage changes.
            var lastEventAt = await db.CaseEvents.AsNoTracking().Where(e => e.CaseId == c.Id)
                .Select(e => (DateTimeOffset?)e.OccurredAt).MaxAsync(ct);
            var updatedAt = lastEventAt ?? c.StageEnteredAt;

            // Only the photos the shop marked for the customer (gallery; not damage-only rows until flags allow).
            var photos = await db.CaseAttachments.AsNoTracking().Where(a => a.CaseId == c.Id && a.VisibleToCustomer && a.Purpose == AttachmentPurposes.Photo
                    && a.DamageReportId == null
                    && (a.ProcessingStatus == null || a.ProcessingStatus == MediaProcessingStatus.Ready))
                .OrderBy(a => a.CreatedAt).Select(a => new { a.Id, a.StageKey, a.Caption, a.CreatedAt, IsVideo = a.ContentType.StartsWith("video/") }).ToListAsync(ct);

            var damageReports = await db.CustomerDamageReports.AsNoTracking()
                .Where(d => d.CaseId == c.Id && d.VoidedAt == null && d.ShowReportToCustomer).OrderBy(d => d.CreatedAt).ToListAsync(ct);
            var customerDamages = new List<object>();
            foreach (var d in damageReports)
            {
                var linked = await db.CaseItems.AsNoTracking().Where(i => i.CustomerDamageId == d.Id).ToListAsync(ct);
                var remaining = DamageCompensation.RemainingCreditRials(d.AmountRials, linked);
                object? media = null;
                if (d.ShowMediaToCustomer)
                {
                    media = await db.CaseAttachments.AsNoTracking()
                        .Where(a => a.DamageReportId == d.Id && a.DeletedAt == null
                            && (a.ProcessingStatus == null || a.ProcessingStatus == MediaProcessingStatus.Ready))
                        .OrderBy(a => a.CreatedAt).Select(a => new { a.Id, IsVideo = a.ContentType.StartsWith("video/") }).ToListAsync(ct);
                }
                customerDamages.Add(new { d.Id, d.AmountRials, RemainingRials = remaining, Media = media });
            }

            // The satisfaction survey, once the vehicle is delivered (the SMS links here too).
            object? survey = null;
            if (await db.SurveyInvites.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == c.Id, ct) is { } invite
                && (t.SurveyEnabled || invite.SentAt != null))
            {
                var state = Arte.Api.Surveys.SurveyService.State(invite, sp.GetRequiredService<Arte.Core.Common.IClock>().UtcNow);
                if (state != "closed")
                    survey = new
                    {
                        State = state,
                        Questions = state == "open"
                            ? (await Arte.Api.Surveys.SurveyService.QuestionsAsync(db, t.Id, ct)).Select(q => new { q.Id, q.Text }).ToList()
                            : null,
                        Score = state == "answered" ? invite.Score : null,
                    };
            }

            return Results.Ok(new
            {
                Shop = new
                {
                    t.Name, Phone = t.TrackShowPhone ? t.Phone : null, t.Address,
                    Instagram = t.InstagramId,
                    HasLogo = t.LogoPath != null,
                    Maps = new[]
                    {
                        new { Key = "neshan", Name = "نشان", Url = t.MapNeshanUrl },
                        new { Key = "google", Name = "گوگل‌مپ", Url = t.MapGoogleUrl },
                        new { Key = "waze", Name = "ویز", Url = t.MapWazeUrl },
                        new { Key = "balad", Name = "بلد", Url = t.MapBaladUrl },
                    }.Where(x => !string.IsNullOrEmpty(x.Url)).ToList(),
                    Website = t.WebsiteUrl,
                },
                Pay = new
                {
                    Card = await db.BankCards.AsNoTracking().Where(x => x.IsActive && x.ShowOnTracking)
                        .Select(x => new
                        {
                            x.CardNumber,
                            x.HolderName,
                            x.Bank,
                            Sheba = x.ShowShebaOnTracking && x.Sheba != null ? x.Sheba : null,
                        }).FirstOrDefaultAsync(ct),
                    Receipts = await db.CustomerReceipts.AsNoTracking().Where(x => x.CaseId == c.Id).OrderBy(x => x.CreatedAt)
                        .Select(x => new { x.Status, x.ClaimedRials, x.CreatedAt, Note = x.Status == ReceiptStatuses.Rejected ? x.ReviewNote : null }).ToListAsync(ct),
                },
                Survey = survey,
                Photos = photos,
                Case = new
                {
                    c.Number, Customer = customer.FullName, c.OpenedAt, UpdatedAt = updatedAt,
                    c.PromisedAt, c.ClosedAt, c.WarrantyUntil,
                    // Doc 59 §9: only when the shop recorded it; omitted when null so the UI shows nothing.
                    c.OdometerKm,
                    Vehicle = asset is null ? null : new { asset.Title, asset.Kind, asset.Identifier },
                    c.ReportedProblems, c.RequestedServices, ServiceChanges = serviceChanges, ProblemChanges = problemChanges,
                },
                Status = new { shown.Name, shown.Key, shown.Category, c.WaitReason, c.StageEnteredAt },
                // Doc 33: return marker vs reopen — never expose internal return reason on the public link.
                CustomerNotice = c.ReturnMarkedAt is null ? null
                    : current.Key == "delivered"
                        ? new { Kind = "return_review", StageName = (string?)null }
                        : new { Kind = "reopened", StageName = (string?)shown.Name },
                ReturnMarked = c.ReturnMarkedAt is not null,
                Stages = timeline,
                Items = items,
                Money = money,
                CustomerDamages = customerDamages,
            });
        }).AllowAnonymous().RequireRateLimiting("session");

        // The shop's logo for the customer page.
        app.MapGet("/api/v1/track/{code}/logo", async (string code, IServiceScopeFactory scopes, IConfiguration config, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!ValidCode(code)) return Results.NotFound();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var tenantId = await db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(c => c.TrackingCode == code && c.DeletedAt == null).Select(c => (Guid?)c.TenantId).SingleOrDefaultAsync(ct);
            if (tenantId is null) return Results.NotFound();
            var path = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId && t.IsActive).Select(t => t.LogoPath).SingleOrDefaultAsync(ct);
            return Arte.Api.Tenants.TenantEndpoints.LogoFile(path, config, env);
        }).AllowAnonymous().RequireRateLimiting("session");

        // A photo the shop shared, served only through its case's tracking code.
        app.MapGet("/api/v1/track/{code}/photos/{photoId:guid}", async (string code, Guid photoId, IServiceScopeFactory scopes,
            IConfiguration config, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!ValidCode(code)) return Results.NotFound();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var photo = await (from a in db.CaseAttachments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                               join c in db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]) on a.CaseId equals c.Id
                               where a.Id == photoId && a.VisibleToCustomer && a.Purpose == AttachmentPurposes.Photo && c.TrackingCode == code
                                     && a.DeletedAt == null && c.DeletedAt == null
                                     && (a.ProcessingStatus == null || a.ProcessingStatus == MediaProcessingStatus.Ready)
                               select new { a.StoragePath, a.ContentType }).SingleOrDefaultAsync(ct);
            if (photo is null) return Results.NotFound();
            var root = Arte.Api.Cases.AttachmentEndpoints.Root(config, env);
            var full = Path.GetFullPath(Path.Combine(root, photo.StoragePath));
            var rootSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootSep, StringComparison.Ordinal) || !File.Exists(full)) return Results.NotFound();
            return Results.File(full, photo.ContentType, enableRangeProcessing: true);
        }).AllowAnonymous().RequireRateLimiting("session");
    }
}
