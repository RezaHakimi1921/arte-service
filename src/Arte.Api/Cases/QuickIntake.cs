using System.Text.Json;
using Arte.Api.Push;
using Arte.Api.Security;
using Arte.Api.Surveys;
using Arte.Api.Tracking;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Customers;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Arte.Api.Cases;

/// <summary>Short intake (doc 59): one transaction for customer, vehicle, case, services, parts and optional delivery.</summary>
public static class QuickIntake
{
    private const long MaxRials = 1_000_000_000_000;

    public sealed record QuickItem(Guid? CatalogItemId, decimal? Qty, long? UnitPriceRials, Guid? StandardItemId = null);
    public sealed record QuickServiceAmount(string? Key, long? LaborRials);
    public sealed record QuickPayment(long? AmountRials, string? Method);

    public sealed record QuickCase(
        string? Mobile, string? CustomerName, Guid? AssetId, CaseEndpoints.NewAsset? NewAsset,
        string[]? ServiceKeys, QuickItem[]? Items, QuickServiceAmount[]? ServiceAmounts,
        int? OdometerKm, Guid? AssigneeId, bool Deliver = false, QuickPayment? Payment = null,
        bool? AllowCredit = null, string? IdempotencyKey = null);

    public static async Task<IResult> CreateAsync(QuickCase req, HttpRequest http, RequestUser me, ArteDbContext db, IClock clock,
        CustomerNotifier notifier, SurveyService surveys, PushNotifier push, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (!Mobile.TryNormalize(req.Mobile, out var mobile)) errors["mobile"] = ["شماره موبایل معتبر نیست."];
        if (req.CustomerName is { Length: > 120 }) errors["customerName"] = ["نام حداکثر ۱۲۰ حرف."];
        if (req.OdometerKm is < 0 or > 2_000_000) errors["odometerKm"] = ["کیلومتر نامعتبر است."];
        if (req.AssetId is not null && req.NewAsset is not null)
            errors["assetId"] = ["وسیلهٔ قبلی و وسیلهٔ جدید را با هم نفرستید."];
        if (req.NewAsset is { } na)
        {
            if (string.IsNullOrWhiteSpace(na.Title) || na.Title.Length > 120 || na.Identifier is { Length: > 60 })
                errors["newAsset"] = ["برند و مدل وسیله لازم است (حداکثر ۱۲۰ حرف)."];
            if (na.Kind is not null && !AssetKinds.All.Contains(na.Kind)) errors["newAsset"] = ["نوع وسیله نامعتبر است."];
            if (na.Attributes is { } at && (at.Count > 20 || at.Any(kv => kv.Key.Length is 0 or > 40 || kv.Value is null || kv.Value.Length > 100)))
                errors["newAsset"] = ["اطلاعات تکمیلی وسیله نامعتبر است."];
        }

        var tenantId = me.RequiredMembership.TenantId;
        var profile = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new { t.OfferedServiceKeys, t.RequireTransferReceipt })
            .SingleAsync(ct);
        var offered = profile.OfferedServiceKeys is { } keys ? keys.ToHashSet(StringComparer.Ordinal) : null;

        var serviceKeys = new List<string>();
        if (req.ServiceKeys is not { Length: > 0 })
            errors["serviceKeys"] = ["حداقل یک خدمت سریع انتخاب کنید."];
        else if (req.ServiceKeys.Length > 20)
            errors["serviceKeys"] = ["حداکثر ۲۰ خدمت."];
        else
        {
            foreach (var raw in req.ServiceKeys)
            {
                var key = raw?.Trim() ?? "";
                if (key.Length == 0) { errors["serviceKeys"] = ["حداقل یک خدمت سریع انتخاب کنید."]; break; }
                if (!ServiceCatalog.IsQuickServiceKey(key))
                {
                    errors["serviceKeys"] = ["فقط خدمات روغن، لاستیک یا باتری در ثبت سریع مجاز است."];
                    break;
                }
                if (offered is not null && !offered.Contains(key))
                {
                    errors["serviceKeys"] = ["این خدمت جزو خدمات این مجموعه نیست."];
                    break;
                }
                if (serviceKeys.Contains(key, StringComparer.Ordinal))
                {
                    errors["serviceKeys"] = ["خدمت تکراری مجاز نیست."];
                    break;
                }
                serviceKeys.Add(key);
            }
        }

        var amounts = new Dictionary<string, long>(StringComparer.Ordinal);
        if (req.ServiceAmounts is { Length: > 20 })
            errors["serviceAmounts"] = ["حداکثر ۲۰ مبلغ خدمت."];
        else if (req.ServiceAmounts is not null)
        {
            foreach (var amount in req.ServiceAmounts)
            {
                var key = amount.Key?.Trim() ?? "";
                if (!serviceKeys.Contains(key, StringComparer.Ordinal))
                {
                    errors["serviceAmounts"] = ["مبلغ برای خدمتی است که انتخاب نشده."];
                    break;
                }
                if (amount.LaborRials is null or < 0 or > MaxRials)
                {
                    errors["serviceAmounts"] = ["مبلغ خدمت نامعتبر است."];
                    break;
                }
                if (!amounts.TryAdd(key, amount.LaborRials.Value))
                {
                    errors["serviceAmounts"] = ["مبلغ این خدمت دو بار آمده است."];
                    break;
                }
            }
        }

        if (req.Items is { Length: > 30 }) errors["items"] = ["حداکثر ۳۰ قلم."];
        else if (req.Items is not null)
        {
            foreach (var item in req.Items)
            {
                if (item.CatalogItemId is null && item.StandardItemId is null) { errors["items"] = ["قلم کالا نامعتبر است."]; break; }
                if (item.Qty is null or <= 0 or > 9_999) { errors["items"] = ["تعداد نامعتبر است."]; break; }
                if (item.UnitPriceRials is < 0 or > MaxRials) { errors["items"] = ["مبلغ کالا نامعتبر است."]; break; }
            }
        }

        if (req.Payment is { } pay)
        {
            if (!me.RequiredMembership.Has(Permissions.PaymentsRecord))
                return Results.Problem(statusCode: 403, title: "اجازه ثبت پرداخت را ندارید.");
            if (pay.AmountRials is not > 0 || pay.AmountRials > MaxRials) errors["payment"] = ["مبلغ نامعتبر است."];
            if (pay.Method is null || !PaymentMethods.All.Contains(pay.Method)) errors["payment"] = ["روش پرداخت را انتخاب کنید."];
            if (pay.Method == PaymentMethods.Transfer && profile.RequireTransferReceipt)
                errors["payment"] = ["برای کارت به کارت، عکس رسید را بارگذاری کنید."];
        }

        var idem = NormalizeIdempotencyKey(req.IdempotencyKey, http);
        if (idem is { Length: > 64 }) errors["idempotencyKey"] = ["کلید یکتایی حداکثر ۶۴ حرف است."];

        var assigneeId = req.AssigneeId ?? me.RequiredMembership.Id;
        if (req.AssigneeId is { } chosen && chosen != me.RequiredMembership.Id && !me.RequiredMembership.Has(Permissions.CasesAssign))
            return Results.Problem(statusCode: 403, title: "اجازه تخصیص پرونده را ندارید.");
        if (!await CaseEndpoints.IsAssignable(db, assigneeId, ct))
            errors["assigneeId"] = ["این همکار قابل تخصیص نیست."];

        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var now = clock.UtcNow;
        var userId = me.RequiredUserId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (idem is not null)
            {
                var prior = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.IdempotencyKey == idem, ct);
                if (prior is not null)
                {
                    await tx.CommitAsync(ct);
                    return await CreatedBody(db, prior, sms: null, ct);
                }
            }

            var customer = await db.Customers.SingleOrDefaultAsync(c => c.Mobile == mobile, ct);
            if (customer is null)
            {
                customer = new Customer
                {
                    Mobile = mobile,
                    FullName = string.IsNullOrWhiteSpace(req.CustomerName) ? null : req.CustomerName.Trim(),
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                db.Customers.Add(customer);
            }
            else if (string.IsNullOrEmpty(customer.FullName) && !string.IsNullOrWhiteSpace(req.CustomerName))
                customer.FullName = req.CustomerName.Trim();

            Guid? assetId = null;
            string? kind = null;
            if (req.AssetId is { } aid)
            {
                var asset = await db.Assets.SingleOrDefaultAsync(a => a.Id == aid && a.CustomerId == customer.Id, ct);
                if (asset is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["assetId"] = ["این وسیله متعلق به این مشتری نیست."] });
                assetId = asset.Id;
                kind = asset.Kind;
            }
            else if (req.NewAsset is { } newAsset)
            {
                kind = newAsset.Kind ?? AssetKinds.Vehicle;
                var asset = new Asset
                {
                    CustomerId = customer.Id,
                    Kind = kind,
                    Title = newAsset.Title!.Trim(),
                    Identifier = string.IsNullOrWhiteSpace(newAsset.Identifier) ? null : newAsset.Identifier.Trim(),
                    Attributes = ToJson(newAsset.Attributes),
                    CreatedAt = now,
                };
                db.Assets.Add(asset);
                assetId = asset.Id;
            }

            if (KindMismatch(serviceKeys, kind) is { } kindError)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["serviceKeys"] = [kindError] });

            var wf = await db.Workflows.Include(w => w.Stages)
                .SingleOrDefaultAsync(w => w.SourceTemplateKey == WorkflowTemplates.QuickService, ct);
            if (wf is null)
            {
                var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId, ct);
                wf = WorkflowTemplates.Instantiate(WorkflowTemplates.QuickService, tenantId, tenant, isDefault: false);
                db.Workflows.Add(wf);
            }
            var openStage = wf.Stages.Single(s => s.Key == "in_progress");
            var doneStage = wf.Stages.Single(s => s.Key == "delivered");

            var titles = serviceKeys.Select(k => ServiceCatalog.ByKey[k].TitleFa).ToArray();
            var request = string.Join("، ", titles);
            if (request.Length == 0) request = "ثبت سریع";
            if (request.Length > 2000) request = request[..2000];

            var number = (await db.Database
                .SqlQuery<long>($"UPDATE \"Tenants\" SET \"LastCaseNumber\" = \"LastCaseNumber\" + 1 WHERE \"Id\" = {tenantId} RETURNING \"LastCaseNumber\" AS \"Value\"")
                .ToListAsync(ct)).Single();

            var c = new Case
            {
                TenantId = tenantId,
                Number = number,
                CustomerId = customer.Id,
                AssetId = assetId,
                WorkflowId = wf.Id,
                StageId = openStage.Id,
                Flow = CaseFlows.Quick,
                IdempotencyKey = idem,
                AssigneeId = assigneeId,
                Request = request,
                RequestedServices = titles.Where(t => t.Length <= 60).Take(20).ToArray(),
                ReportedProblems = [],
                RequestTypes = [CaseRequestTypes.Wrenching],
                OdometerKm = req.OdometerKm,
                OpenedAt = now,
                StageEnteredAt = now,
                OpenedBy = userId,
                TrackingCode = TrackingCodes.New(),
            };
            db.Cases.Add(c);
            CaseEndpoints.AddEvent(db, c, CaseEventTypes.Opened, userId, now, new
            {
                c.Number, c.Flow, Stage = openStage.Name, c.Request, c.RequestedServices, c.RequestTypes, c.OdometerKm,
            });
            CaseEndpoints.AddEvent(db, c, CaseEventTypes.Assigned, userId, now, new { To = await MemberName(db, assigneeId, ct) });

            var sort = 0;
            foreach (var key in serviceKeys)
            {
                var catalog = ServiceCatalog.ByKey[key];
                var price = amounts.TryGetValue(key, out var labor) && labor > 0 ? labor : (long?)null;
                var svc = new CaseService
                {
                    TenantId = tenantId,
                    CaseId = c.Id,
                    Title = catalog.TitleFa,
                    CatalogKey = key,
                    WorkflowTemplateKey = ServiceWorkflowTemplates.ResolveForCatalogKey(key),
                    AgreedPriceRials = price,
                    Status = CaseServiceStatuses.Registered,
                    SortOrder = sort++,
                    CreatedAt = now,
                    CreatedBy = userId,
                    UpdatedAt = now,
                };
                db.CaseServices.Add(svc);
                CaseServiceEndpoints.AddServiceEvent(db, c, svc, CaseServiceEventTypes.Created, userId, now,
                    new { svc.Title, svc.CatalogKey, svc.AgreedPriceRials, Source = "quick" });
                CaseServiceLifecycle.AddCaseEvent(db, c, CaseEventTypes.ServiceAdded, userId, now, new { svc.Title, Source = "quick" });
                db.CaseServiceAssignments.Add(new CaseServiceAssignment
                {
                    TenantId = tenantId,
                    CaseServiceId = svc.Id,
                    MembershipId = assigneeId,
                    AssignedAt = now,
                    AssignedBy = userId,
                });
                CaseServiceEndpoints.AddServiceEvent(db, c, svc, CaseServiceEventTypes.Assigned, userId, now, new { MembershipId = assigneeId });
                if (price is > 0)
                    await CaseServiceInvoiceSync.SyncPrimaryLaborAsync(db, c, svc, userId, now, ct);
            }

            if (req.Items is not null)
            {
                foreach (var line in req.Items)
                {
                    var cat = line.CatalogItemId is { } cid
                        ? await db.CatalogItems.SingleOrDefaultAsync(x => x.Id == cid && x.IsActive, ct)
                        : await AdoptStandardAsync(db, line, now, ct);
                    if (cat is null || !cat.IsActive)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["قلم انتخاب‌شده پیدا نشد."] });
                    var sale = line.UnitPriceRials ?? cat.DefaultPriceRials;
                    if (sale < 0 || sale > MaxRials)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["مبلغ کالا نامعتبر است."] });
                    if (cat.DefaultCostRials is { } cost && cost > sale)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["items"] = ["قیمت خرید نمی‌تواند از قیمت فروش بیشتر باشد."] });
                    var item = new CaseItem
                    {
                        TenantId = tenantId,
                        CaseId = c.Id,
                        Kind = cat.Kind,
                        Title = cat.Title,
                        Quantity = line.Qty!.Value,
                        UnitPriceRials = sale,
                        UnitCostRials = cat.DefaultCostRials,
                        Supplier = Suppliers.Shop,
                        Status = ItemStatuses.Used,
                        WarrantyDays = cat.DefaultWarrantyDays,
                        CatalogItemId = cat.Id,
                        PerformedBy = cat.Kind == ItemKinds.Part ? null : assigneeId,
                        AddedBy = userId,
                        AddedAt = now,
                        UpdatedAt = now,
                    };
                    item.StampFirstUsed(now);
                    db.CaseItems.Add(item);
                    CaseEndpoints.AddEvent(db, c, CaseEventTypes.ItemAdded, userId, now,
                        new { item.Kind, item.Title, item.Quantity, item.Supplier, item.Status, Total = item.LineTotalRials, Source = "quick" });
                }
            }

            if (req.Payment is { } payment)
            {
                db.Payments.Add(new Payment
                {
                    TenantId = tenantId,
                    CaseId = c.Id,
                    CustomerId = customer.Id,
                    AmountRials = payment.AmountRials!.Value,
                    Method = payment.Method!,
                    PaidAt = now,
                    RecordedBy = userId,
                });
                CaseEndpoints.AddEvent(db, c, CaseEventTypes.PaymentRecorded, userId, now,
                    new { AmountRials = payment.AmountRials, payment.Method, Source = "quick" });
            }

            var trackedItems = db.ChangeTracker.Entries<CaseItem>().Select(e => e.Entity).Where(i => i.CaseId == c.Id).ToList();
            var trackedPayments = db.ChangeTracker.Entries<Payment>().Select(e => e.Entity).Where(p => p.CaseId == c.Id).ToList();
            var money = CaseMoney.Of(trackedItems, trackedPayments);
            if (req.Payment is not null && req.Payment.AmountRials > money.TotalRials)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["payment"] = ["مبلغ از جمع قابل پرداخت بیشتر است."] });
            // نسیه فقط هنگام تحویل. بدون تحویل، پرداخت کمتر از جمع پرونده را «در حال انجام» نگه می‌دارد.
            if (req.Deliver && money.BalanceRials > 0 && req.AllowCredit != true)
                return Results.Problem(statusCode: 409, title: "این پرونده مانده حساب دارد.",
                    extensions: new Dictionary<string, object?> { ["code"] = "balance_due", ["balanceRials"] = money.BalanceRials });

            await db.SaveChangesAsync(ct);
            if (req.Deliver)
            {
                await ApproveForDeliveryAsync(db, c, userId, now, ct);
                c.StageId = doneStage.Id;
                c.StageEnteredAt = now;
                c.ClosedAt = now;
                c.FirstDeliveredAt ??= now;
                c.CustodyStatus = CustodyStatuses.WithCustomer;
                var warrantyDays = MaxWarrantyDays(trackedItems);
                c.WarrantyUntil = warrantyDays is > 0 ? now.AddDays(warrantyDays.Value) : null;
                c.CreditDueAt = null;
                if (money.BalanceRials > 0)
                    CaseEndpoints.AddEvent(db, c, CaseEventTypes.Credit, userId, now, new { BalanceRials = money.BalanceRials, DueAt = c.CreditDueAt });
                CaseEndpoints.AddEvent(db, c, CaseEventTypes.StageChanged, userId, now, new
                {
                    From = openStage.Name, To = doneStage.Name, FromKey = openStage.Key, ToKey = doneStage.Key,
                    doneStage.Category, Action = "تحویل",
                });
                CaseEndpoints.AddEvent(db, c, CaseEventTypes.Delivered, userId, now, new { c.OdometerKm });
                await CaseServiceWages.GrantAtDeliveryAsync(db, c, userId, now, ct);
                await surveys.ScheduleOnDeliveryAsync(c, ct);
                await db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
            string? sms = null;
            if (req.Deliver)
            {
                sms = await notifier.NotifyAsync(c, MessageKeys.CaseDelivered, ct);
                if (!c.IsSample)
                    await push.CaseEventAsync(c.Id, c.Number, userId, "وسیله تحویل داده شد", Permissions.CasesCreate, ct);
            }
            return await CreatedBody(db, c, sms, ct);
        }
        catch (DbUpdateException ex) when (idem is not null && IsIdempotencyViolation(ex))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var prior = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.IdempotencyKey == idem, ct);
            if (prior is null) throw;
            return await CreatedBody(db, prior, sms: null, ct);
        }
    }

    /// <summary>Moves a not-yet-delivered quick case onto the default workflow at «پذیرش شد».</summary>
    public static async Task<IResult> ConvertToFullAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        if (c.Flow != CaseFlows.Quick)
            return Results.Problem(statusCode: 409, title: "فقط پروندهٔ ثبت سریع را می‌توان به پذیرش کامل تبدیل کرد.");

        var stage = await db.Stages.AsNoTracking().SingleAsync(s => s.Id == c.StageId, ct);
        if (stage.Key == "delivered")
            return Results.Problem(statusCode: 409, title: "بعد از تحویل نمی‌توان به پذیرش کامل تبدیل کرد.");

        var workflow = await db.Workflows.AsNoTracking().Include(w => w.Stages).SingleAsync(w => w.IsDefault, ct);
        var received = workflow.Stages.SingleOrDefault(s => s.Key == "received" && s.IsActive);
        if (received is null)
            return Results.Problem(statusCode: 409, title: "مرحلهٔ پذیرش در گردش‌کار پیش‌فرض پیدا نشد.");

        var now = clock.UtcNow;
        var wasTerminal = stage.IsTerminal;
        c.Flow = CaseFlows.Full;
        c.WorkflowId = workflow.Id;
        c.StageId = received.Id;
        c.StageEnteredAt = now;
        if (wasTerminal)
        {
            c.ClosedAt = null;
            c.CustodyStatus = CustodyStatuses.InShop;
        }
        CaseEndpoints.AddEvent(db, c, CaseEventTypes.ConvertedToFull, me.RequiredUserId, now, new
        {
            FromFlow = CaseFlows.Quick,
            ToFlow = CaseFlows.Full,
            FromStage = stage.Name,
            ToStage = received.Name,
            FromKey = stage.Key,
            ToKey = received.Key,
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { c.Id, c.Number, c.Flow, Stage = received.Key });
    }

    /// <summary>Approves every open service on a quick case so delivery can grant wages once. Does not save.</summary>
    public static async Task ApproveForDeliveryAsync(ArteDbContext db, Case c, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var services = await db.CaseServices
            .Where(s => s.CaseId == c.Id && s.Status != CaseServiceStatuses.Cancelled && s.Status != CaseServiceStatuses.Approved)
            .ToListAsync(ct);
        foreach (var svc in services)
        {
            var from = svc.Status;
            svc.Status = CaseServiceStatuses.Approved;
            svc.ProgressPercent = 100;
            svc.UpdatedAt = now;
            CaseServiceEndpoints.AddServiceEvent(db, c, svc, CaseServiceEventTypes.StatusChanged, actor, now,
                new { From = from, To = CaseServiceStatuses.Approved, Source = "quick_delivery" });
        }
        // Performers and the one-time wage are written by GrantAtDeliveryAsync in the same save.
        // Calling Ensure here as well inserted a second performer before the first row was saved.
    }

    private static string? KindMismatch(IReadOnlyList<string> keys, string? kind)
    {
        if (kind is null or AssetKinds.Vehicle) return null;
        foreach (var key in keys)
        {
            var service = ServiceCatalog.ByKey[key];
            if (service.VehicleKinds.Length > 0 && !service.VehicleKinds.Contains(kind, StringComparer.Ordinal))
                return "این خدمت با نوع وسیله سازگار نیست.";
        }
        return null;
    }

    private static int? MaxWarrantyDays(IEnumerable<CaseItem> items)
    {
        int? days = null;
        foreach (var item in items)
        {
            if (!item.Billable || item.DeletedAt is not null || item.WarrantyDays is not int d) continue;
            if (days is null || d > days) days = d;
        }
        return days;
    }

    private static async Task<IResult> CreatedBody(ArteDbContext db, Case c, string? sms, CancellationToken ct)
    {
        var stage = c.StageId == Guid.Empty
            ? null
            : await db.Stages.AsNoTracking().Where(s => s.Id == c.StageId).Select(s => s.Key).SingleAsync(ct);
        return Results.Created($"/api/v1/cases/{c.Id}", new { c.Id, c.Number, c.Flow, Stage = stage, SmsNotice = sms });
    }

    private static Task<string?> MemberName(ArteDbContext db, Guid membershipId, CancellationToken ct) =>
        db.Memberships.Where(m => m.Id == membershipId).Select(m => m.DisplayName ?? m.User!.Mobile).SingleOrDefaultAsync(ct);

    private static string? NormalizeIdempotencyKey(string? fromBody, HttpRequest http)
    {
        var fromHeader = http.Headers.TryGetValue("Idempotency-Key", out var values) ? values.ToString() : null;
        var raw = !string.IsNullOrWhiteSpace(fromHeader) ? fromHeader : fromBody;
        var key = raw?.Trim();
        return string.IsNullOrEmpty(key) ? null : key;
    }

    private static bool IsIdempotencyViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg
        && pg.SqlState == PostgresErrorCodes.UniqueViolation
        && pg.ConstraintName?.Contains("Idempotency", StringComparison.OrdinalIgnoreCase) == true;

    private static JsonDocument? ToJson(Dictionary<string, string>? d) =>
        d is null or { Count: 0 } ? null : JsonSerializer.SerializeToDocument(d);

    /// <summary>A starter item used for the first time becomes the shop's own row, so its price is remembered.</summary>
    private static async Task<CatalogItem?> AdoptStandardAsync(ArteDbContext db, QuickItem line, DateTimeOffset now, CancellationToken ct)
    {
        var sid = line.StandardItemId!.Value;
        var existing = db.CatalogItems.Local.FirstOrDefault(x => x.StandardItemId == sid)
            ?? await db.CatalogItems.SingleOrDefaultAsync(x => x.StandardItemId == sid, ct);
        if (existing is not null) return existing;
        var std = await db.StandardItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid && x.IsActive, ct);
        if (std is null) return null;
        var created = new CatalogItem
        {
            Kind = std.Kind, Title = std.Title, Brand = std.Brand, StandardItemId = std.Id,
            DefaultPriceRials = line.UnitPriceRials ?? 0, CreatedAt = now,
        };
        db.CatalogItems.Add(created);
        return created;
    }
}
