using System.Text.Json;
using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Billing;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Workflows;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Arte.Api.Billing;

public static class BillingEndpoints
{
    public sealed record ItemInput(
        string? Kind, string? Title, decimal? Quantity, long? UnitPriceRials, long? UnitCostRials, long? DiscountRials,
        string? Supplier, string? Status, Guid? PerformedBy, int? WarrantyDays, Guid? CatalogItemId, Guid? StandardItemId = null,
        Guid? CustomerDamageId = null, string? CompensationExcessMode = null, bool ClearCompensation = false,
        Guid? CaseServiceId = null, bool ClearCaseServiceId = false);

    public sealed record BatchInput(List<ItemInput>? Lines, string? Package);

    public sealed record PaymentInput(long? AmountRials, string? Method, string? Note, DateTimeOffset? PaidAt, Guid? ReceiptId = null, Guid? TerminalId = null, Guid? CardId = null, string? IdempotencyKey = null);

    public sealed record VoidPaymentInput(string? Reason, bool? KeepForShop);

    public sealed record CatalogInput(string? Kind, string? Title, string? Brand, long? DefaultPriceRials, long? DefaultCostRials, int? DefaultWarrantyDays, bool? IsActive);

    private const long MaxRials = 1_000_000_000_000; // 100 billion toman: anything above is a typo
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapBilling(this IEndpointRouteBuilder app)
    {
        var cases = app.MapGroup("/api/v1/cases/{caseId:guid}").RequireTenant();
        cases.MapPost("/items", AddItemAsync);
        cases.MapPost("/items/batch", AddBatchAsync);
        cases.MapPatch("/items/{itemId:guid}", UpdateItemAsync);
        cases.MapDelete("/items/{itemId:guid}", RemoveItemAsync);
        cases.MapPost("/items/{itemId:guid}/restore", RestoreItemAsync);
        cases.MapPost("/payments", AddPaymentAsync).RequirePermission(Permissions.PaymentsRecord);
        cases.MapDelete("/payments/{paymentId:guid}", VoidPaymentAsync).RequirePermission(Permissions.PaymentsRecord);
        cases.MapPost("/payments/{paymentId:guid}/void", VoidPaymentWithReasonAsync).RequirePermission(Permissions.PaymentsRecord);

        var catalog = app.MapGroup("/api/v1/catalog").RequireTenant();
        catalog.MapGet("/", ListCatalogAsync);
        catalog.MapPost("/", CreateCatalogAsync).RequirePermission(Permissions.CasesCreate);
        catalog.MapPatch("/{id:guid}", UpdateCatalogAsync).RequirePermission(Permissions.CasesCreate);
        catalog.MapGet("/{id:guid}/history", CatalogHistoryAsync);

        app.MapGet("/api/v1/receivables", ReceivablesAsync).RequireTenant();
    }

    // ───────── items ─────────

    /// <summary>Anyone who works on the case adds parts and labor; only cost-viewers set or see purchase prices.</summary>
    private static async Task<IResult> AddItemAsync(Guid caseId, ItemInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct) =>
        await AddLinesAsync(caseId, [req], null, me, db, clock, ct);

    /// <summary>Several lines at once (a service package); all are added or none.</summary>
    private static async Task<IResult> AddBatchAsync(Guid caseId, BatchInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        if (req.Lines is not { Count: > 0 and <= 30 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["lines"] = ["دست‌کم یک ردیف (حداکثر ۳۰)."] });
        if (req.Package is { Length: > 80 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["package"] = ["حداکثر ۸۰ حرف."] });
        return await AddLinesAsync(caseId, req.Lines, req.Package?.Trim(), me, db, clock, ct);
    }

    private static async Task<IResult> AddLinesAsync(Guid caseId, IReadOnlyList<ItemInput> lines, string? package, RequestUser me,
        ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CanEditMoney(m, c) || await IsClosed(db, c, ct) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if (lines.Any(l => l.CustomerDamageId is not null) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "جبران خسارت فقط با دسترسی ثبت پرونده است.");

        var now = clock.UtcNow;
        var added = new List<(CaseItem Item, StandardItem? Std, CatalogItem? Cat)>();
        foreach (var req in lines)
        {
            var errors = Validate(req, isNew: true, m);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (req.PerformedBy is { } pb && !await db.Memberships.AnyAsync(x => x.Id == pb && x.IsActive, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["performedBy"] = ["همکار پیدا نشد."] });

            CatalogItem? cat = null;
            if (req.CatalogItemId is { } cid)
            {
                cat = await db.CatalogItems.SingleOrDefaultAsync(x => x.Id == cid && x.IsActive, ct);
                if (cat is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["catalogItemId"] = ["قلم انتخاب‌شده پیدا نشد."] });
            }
            StandardItem? std = null;
            if (req.StandardItemId is { } sid)
            {
                std = await db.StandardItems.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid && x.IsActive, ct);
                if (std is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["standardItemId"] = ["قلم انتخاب‌شده پیدا نشد."] });
                cat ??= await db.CatalogItems.SingleOrDefaultAsync(x => x.StandardItemId == sid, ct);
                if (cat is { IsActive: false })
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["standardItemId"] = ["این قلم برای مجموعه خاموش است."] });
            }

            var kind = req.Kind ?? cat?.Kind ?? std?.Kind ?? ItemKinds.Part;
            if (await ResolveCaseServiceLinkAsync(db, c.Id, req.CaseServiceId, req.ClearCaseServiceId, ct) is { } linkErr)
                return linkErr;
            var item = new CaseItem
            {
                CaseId = c.Id,
                Kind = kind,
                Title = (req.Title ?? cat?.Title ?? std?.Title)!.Trim(),
                Quantity = req.Quantity ?? 1,
                UnitPriceRials = req.UnitPriceRials ?? cat?.DefaultPriceRials ?? 0,
                UnitCostRials = m.Has(Permissions.ReportsView) ? req.UnitCostRials ?? cat?.DefaultCostRials : cat?.DefaultCostRials,
                DiscountRials = req.DiscountRials ?? 0,
                Supplier = kind == ItemKinds.Part ? req.Supplier ?? Suppliers.Shop : Suppliers.Shop,
                Status = req.Status ?? ItemStatuses.Used,
                // Work defaults to the case assignee when set; otherwise whoever records it.
                PerformedBy = req.PerformedBy ?? (kind != ItemKinds.Part ? c.AssigneeId ?? m.Id : null),
                WarrantyDays = req.WarrantyDays ?? cat?.DefaultWarrantyDays,
                CatalogItemId = cat?.Id,
                CaseServiceId = req.ClearCaseServiceId ? null : req.CaseServiceId,
                AddedBy = me.RequiredUserId,
                AddedAt = now,
                UpdatedAt = now,
            };
            if (PriceError(item) is { } priceError) return priceError;
            if (await WageCapAfterItemChangeAsync(db, item, exceptItemId: null, ct) is { } wageProblem) return wageProblem;
            if (req.CustomerDamageId is not null && req.DiscountRials is not null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountRials"] = ["تخفیف جبران خودکار محاسبه می‌شود."] });
            item.StampFirstUsed(now);
            db.CaseItems.Add(item);
            if (req.CustomerDamageId is not null)
            {
                if (await DamageEndpoints.ApplyCompensationAsync(db, c, item, req.CustomerDamageId, req.CompensationExcessMode,
                        m, me.RequiredUserId, now, ct) is { } compProblem) return compProblem;
                if (PriceError(item) is { } compPriceError) return compPriceError;
            }
            added.Add((item, std, cat));
            AddEvent(db, c, CaseEventTypes.ItemAdded, me.RequiredUserId, now,
                new { item.Kind, item.Title, item.Quantity, item.Supplier, item.Status, item.CaseServiceId, Total = item.LineTotalRials, Package = package });
        }

        // Prices are remembered: the next time this item is picked, the last price used comes up.
        foreach (var (item, std, cat) in added)
        {
            if (item.Supplier != Suppliers.Shop || item.UnitPriceRials <= 0) continue;
            var memory = cat;
            if (memory is null && std is not null)
            {
                memory = new CatalogItem { Kind = std.Kind, Title = std.Title, Brand = std.Brand, StandardItemId = std.Id, CreatedAt = now };
                db.CatalogItems.Add(memory);
                item.CatalogItemId = memory.Id;
            }
            if (memory is null) continue;
            memory.DefaultPriceRials = item.UnitPriceRials;
            if (m.Has(Permissions.ReportsView) && item.UnitCostRials is { } cost) memory.DefaultCostRials = cost;
            LogPrice(db, memory.Id, "sale", item, me.RequiredUserId, now);
        }

        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/cases/{c.Id}/items", await MoneyView(db, c.Id, m, ct));
    }

    private static async Task<IResult> UpdateItemAsync(Guid caseId, Guid itemId, ItemInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var item = await db.CaseItems.SingleOrDefaultAsync(x => x.Id == itemId && x.CaseId == caseId, ct);
        if (item is null) return Results.NotFound();
        if (!CanEditMoney(m, c) || await IsClosed(db, c, ct) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        if ((req.ClearCompensation || req.CustomerDamageId is not null || item.CustomerDamageId is not null) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "جبران خسارت فقط با دسترسی ثبت پرونده است.");

        var errors = Validate(req, isNew: false, m);
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        if (await ResolveCaseServiceLinkAsync(db, c.Id, req.CaseServiceId, req.ClearCaseServiceId, ct) is { } linkErr)
            return linkErr;

        var (oldPrice, oldCost) = (item.UnitPriceRials, item.UnitCostRials);
        var oldCaseServiceId = item.CaseServiceId;
        if (req.Title is not null) item.Title = req.Title.Trim();
        if (req.Quantity is not null) item.Quantity = req.Quantity.Value;
        if (req.UnitPriceRials is not null) item.UnitPriceRials = req.UnitPriceRials.Value;
        if (req.UnitCostRials is not null && m.Has(Permissions.ReportsView)) item.UnitCostRials = req.UnitCostRials;
        if (req.Supplier is not null && item.Kind == ItemKinds.Part) item.Supplier = req.Supplier;
        if (req.Status is not null) item.Status = req.Status;
        item.StampFirstUsed(clock.UtcNow);
        if (req.PerformedBy is not null) item.PerformedBy = req.PerformedBy;
        if (req.WarrantyDays is not null) item.WarrantyDays = req.WarrantyDays == 0 ? null : req.WarrantyDays;
        if (req.ClearCaseServiceId) item.CaseServiceId = null;
        else if (req.CaseServiceId is not null) item.CaseServiceId = req.CaseServiceId;

        if (req.ClearCompensation)
        {
            if (await DamageEndpoints.ApplyCompensationAsync(db, c, item, null, null,
                    m, me.RequiredUserId, clock.UtcNow, ct) is { } clearProblem) return clearProblem;
        }
        else if (req.CustomerDamageId is not null || item.CustomerDamageId is not null &&
            (req.Status is not null || req.UnitPriceRials is not null || req.Quantity is not null || req.CompensationExcessMode is not null))
        {
            var damageId = req.CustomerDamageId ?? item.CustomerDamageId;
            var excessMode = req.CompensationExcessMode ?? item.CompensationExcessMode;
            if (await DamageEndpoints.ApplyCompensationAsync(db, c, item, damageId, excessMode,
                    m, me.RequiredUserId, clock.UtcNow, ct) is { } compProblem) return compProblem;
        }
        else if (req.DiscountRials is not null && item.CustomerDamageId is null)
            item.DiscountRials = req.DiscountRials.Value;
        else if (req.DiscountRials is not null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["discountRials"] = ["تخفیف جبران خودکار محاسبه می‌شود."] });

        item.UpdatedAt = clock.UtcNow;
        if (PriceError(item) is { } priceError) return priceError;
        // Leaving a previous service: Cap there must still cover wages without this line.
        if (oldCaseServiceId is { } leftSvc && leftSvc != item.CaseServiceId)
        {
            var leftGhost = new CaseItem
            {
                Id = item.Id, CaseId = item.CaseId, Kind = item.Kind, Title = item.Title,
                Quantity = item.Quantity, UnitPriceRials = item.UnitPriceRials, DiscountRials = item.DiscountRials,
                Supplier = item.Supplier, Status = item.Status, CaseServiceId = leftSvc, DeletedAt = clock.UtcNow,
            };
            if (await WageCapAfterItemChangeAsync(db, leftGhost, exceptItemId: item.Id, ct) is { } leftProblem) return leftProblem;
        }
        if (await WageCapAfterItemChangeAsync(db, item, exceptItemId: null, ct) is { } wageProblem) return wageProblem;
        if (item.CatalogItemId is { } logged && item.Supplier == Suppliers.Shop && (item.UnitPriceRials != oldPrice || item.UnitCostRials != oldCost))
            LogPrice(db, logged, "sale_edit", item, me.RequiredUserId, item.UpdatedAt);

        AddEvent(db, c, CaseEventTypes.ItemUpdated, me.RequiredUserId, item.UpdatedAt,
            new { item.Title, item.Quantity, item.Status, item.Supplier, item.CaseServiceId, Total = item.LineTotalRials });
        await db.SaveChangesAsync(ct);
        return Results.Ok(await MoneyView(db, c.Id, m, ct));
    }

    private static async Task<IResult> RemoveItemAsync(Guid caseId, Guid itemId, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        var item = await db.CaseItems.SingleOrDefaultAsync(x => x.Id == itemId && x.CaseId == caseId, ct);
        if (item is null) return Results.NotFound();
        if (!CanEditMoney(m, c) || await IsClosed(db, c, ct) && !m.Has(Permissions.CasesCreate))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");

        if (item.CaseServiceId is { } linkedSvc)
        {
            // Soft-delete preview: Cap must still cover wages without this line.
            var ghost = new CaseItem
            {
                CaseId = item.CaseId, Kind = item.Kind, Title = item.Title, Quantity = item.Quantity,
                UnitPriceRials = item.UnitPriceRials, DiscountRials = item.DiscountRials,
                Supplier = item.Supplier, Status = item.Status, CaseServiceId = linkedSvc,
                DeletedAt = clock.UtcNow,
            };
            if (await WageCapAfterItemChangeAsync(db, ghost, exceptItemId: item.Id, ct) is { } wageProblem) return wageProblem;
        }

        item.DeletedAt = clock.UtcNow;
        item.DeletedBy = me.RequiredUserId;
        await DamageEndpoints.SoftDeleteCompensationLossAsync(db, item.CompensationShopLossId, me.RequiredUserId, item.DeletedAt.Value, ct);
        AddEvent(db, c, CaseEventTypes.ItemRemoved, me.RequiredUserId, item.DeletedAt.Value, new { item.Title });
        await db.SaveChangesAsync(ct);
        return Results.Ok(await MoneyView(db, c.Id, m, ct));
    }

    private static async Task<IResult> RestoreItemAsync(Guid caseId, Guid itemId, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();
        if (!CanEditMoney(m, c)) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
        var item = await db.CaseItems.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
            .SingleOrDefaultAsync(x => x.Id == itemId && x.CaseId == caseId && x.DeletedAt != null, ct);
        if (item is null) return Results.NotFound();
        if (item.CustomerDamageId is { } damageId && item.Status == ItemStatuses.Used)
        {
            if (await CompensationRestoreBlockedAsync(db, c.Id, item, damageId, ct) is { } blocked) return blocked;
        }
        var restoredAt = clock.UtcNow;
        item.DeletedAt = null;
        item.DeletedBy = null;
        if (item.Status == ItemStatuses.Used)
            await DamageEndpoints.RestoreCompensationLossAsync(db, item.CompensationShopLossId, restoredAt, ct);
        AddEvent(db, c, CaseEventTypes.ItemAdded, me.RequiredUserId, restoredAt, new { item.Title, Restored = true });
        await db.SaveChangesAsync(ct);
        return Results.Ok(await MoneyView(db, c.Id, m, ct));
    }

    /// <summary>
    /// A restored used line spends damage credit again. Reject when that spend no longer fits.
    /// Shop-loss excess already recorded on the line is allowed. A customer-purchase line is allowed
    /// when its stored credit slice still fits; the extra was billed, not taken from the credit.
    /// </summary>
    private static async Task<IResult?> CompensationRestoreBlockedAsync(
        ArteDbContext db, Guid caseId, CaseItem item, Guid damageId, CancellationToken ct)
    {
        var report = await db.CustomerDamageReports.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == damageId && x.CaseId == caseId, ct);
        if (report is null || report.VoidedAt is not null)
            return Results.Problem(statusCode: 409, title: "گزارش خسارت این قطعه دیگر فعال نیست.");

        var linked = await db.CaseItems.AsNoTracking()
            .Where(i => i.CustomerDamageId == damageId && i.Id != item.Id && i.DeletedAt == null)
            .ToListAsync(ct);
        var remaining = DamageEndpoints.RemainingAsync(report.AmountRials, linked);
        var gross = DamageCompensation.LineGrossRials(item);
        if (item.CompensationExcessMode == CompensationExcessModes.ShopLoss || gross <= remaining)
            return null;
        if (item.CompensationExcessMode == CompensationExcessModes.CustomerPurchase && item.CompensationCreditRials <= remaining)
            return null;
        return Results.Problem(statusCode: 409, title: "ماندهٔ بستانکاری خسارت برای بازگرداندن این قطعه کافی نیست.");
    }

    // ───────── payments ─────────

    private static async Task<IResult> AddPaymentAsync(Guid caseId, PaymentInput req, HttpRequest http, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, m, c, ct)) return Results.NotFound();

        var errors = new Dictionary<string, string[]>();
        if (req.ReceiptId is { } rid && !await db.CaseAttachments.AnyAsync(a => a.Id == rid && a.CaseId == c.Id && a.Purpose == AttachmentPurposes.Receipt, ct))
            errors["receiptId"] = ["رسید پیدا نشد؛ دوباره بارگذاری کنید."];
        if (req.ReceiptId is null && req.Method == PaymentMethods.Transfer
            && await db.Tenants.Where(t => t.Id == c.TenantId).Select(t => t.RequireTransferReceipt).SingleAsync(ct))
            errors["receiptId"] = ["برای کارت به کارت، عکس رسید را بارگذاری کنید."];
        if (req.TerminalId is { } tid && (req.Method != PaymentMethods.Card || !await db.PaymentTerminals.AnyAsync(x => x.Id == tid && x.IsActive, ct)))
            errors["terminalId"] = ["کارتخوان نامعتبر است."];
        if (req.CardId is { } cid && (req.Method != PaymentMethods.Transfer || !await db.BankCards.AnyAsync(x => x.Id == cid && x.IsActive, ct)))
            errors["cardId"] = ["کارت نامعتبر است."];
        if (req.AmountRials is not > 0 || req.AmountRials > MaxRials) errors["amountRials"] = ["مبلغ نامعتبر است."];
        if (req.Method is null || !PaymentMethods.All.Contains(req.Method)) errors["method"] = ["روش پرداخت را انتخاب کنید."];
        if (req.Note is { Length: > 300 }) errors["note"] = ["حداکثر ۳۰۰ حرف."];
        var now = clock.UtcNow;
        if (req.PaidAt is { } at && (at > now.AddMinutes(5) || at < now.AddYears(-1))) errors["paidAt"] = ["تاریخ پرداخت نامعتبر است."];

        var idem = NormalizeIdempotencyKey(req.IdempotencyKey, http);
        if (idem is { Length: > 64 }) errors["idempotencyKey"] = ["کلید یکتایی پرداخت حداکثر ۶۴ حرف است."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        // Serialize payment writes on this case: two full-balance POSTs must not both pass the balance check.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Cases" WHERE "Id" = {caseId} FOR UPDATE""", ct);

        if (idem is { Length: > 0 })
        {
            var prior = await db.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.TenantId == c.TenantId && p.IdempotencyKey == idem && p.DeletedAt == null, ct);
            if (prior is not null)
            {
                await tx.CommitAsync(ct);
                return Results.Created($"/api/v1/cases/{c.Id}/payments/{prior.Id}", await MoneyView(db, c.Id, m, ct));
            }
        }

        // Invoice already settled (or overpaid): no new payment. Prepayment before any line (Total==0) stays allowed.
        var money = CaseMoney.Of(
            await db.CaseItems.AsNoTracking().Where(i => i.CaseId == c.Id).ToListAsync(ct),
            await db.Payments.AsNoTracking().Where(p => p.CaseId == c.Id).ToListAsync(ct));
        string? moneyCode = null;
        var moneyErrors = new Dictionary<string, string[]>();
        if (money.TotalRials > 0 && money.BalanceRials <= 0)
        {
            moneyErrors["amountRials"] = ["این صورت‌حساب تسویه شده؛ پرداخت تازه ثبت نمی‌شود."];
            moneyCode = "invoice_settled";
        }
        else if (money.TotalRials > 0 && req.AmountRials is { } amt && amt > money.BalanceRials)
        {
            moneyErrors["amountRials"] = ["مبلغ از مانده قابل پرداخت بیشتر است."];
            moneyCode = "over_balance";
        }
        if (moneyErrors.Count > 0)
        {
            await tx.RollbackAsync(ct);
            return Results.ValidationProblem(moneyErrors, extensions: moneyCode is null ? null : new Dictionary<string, object?> { ["code"] = moneyCode });
        }

        var payment = new Payment
        {
            CaseId = c.Id, CustomerId = c.CustomerId, AmountRials = req.AmountRials!.Value, Method = req.Method!,
            PaidAt = (req.PaidAt ?? now).ToUniversalTime(), RecordedBy = me.RequiredUserId,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
            ReceiptId = req.ReceiptId, TerminalId = req.TerminalId, CardId = req.CardId,
            IdempotencyKey = idem,
        };
        db.Payments.Add(payment);
        AddEvent(db, c, CaseEventTypes.PaymentRecorded, me.RequiredUserId, now, new { payment.AmountRials, payment.Method, payment.Note, Receipt = payment.ReceiptId != null });
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (idem is not null && IsUniqueViolation(ex))
        {
            await tx.RollbackAsync(ct);
            var prior = await db.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.TenantId == c.TenantId && p.IdempotencyKey == idem && p.DeletedAt == null, ct);
            if (prior is not null)
                return Results.Created($"/api/v1/cases/{c.Id}/payments/{prior.Id}", await MoneyView(db, c.Id, m, ct));
            throw;
        }
        return Results.Created($"/api/v1/cases/{c.Id}/payments/{payment.Id}", await MoneyView(db, c.Id, m, ct));
    }

    /// <summary>Header wins over body; empty/whitespace means unused.</summary>
    private static string? NormalizeIdempotencyKey(string? fromBody, HttpRequest http)
    {
        var fromHeader = http.Headers.TryGetValue("Idempotency-Key", out var values) ? values.ToString() : null;
        var raw = !string.IsNullOrWhiteSpace(fromHeader) ? fromHeader : fromBody;
        var key = raw?.Trim();
        return string.IsNullOrEmpty(key) ? null : key;
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>A wrong payment is voided (soft), never erased: the timeline keeps both events.</summary>
    private static Task<IResult> VoidPaymentAsync(Guid caseId, Guid paymentId, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct) =>
        VoidPaymentCoreAsync(caseId, paymentId, reason: null, keepForShop: false, me, db, clock, ct);

    private static Task<IResult> VoidPaymentWithReasonAsync(Guid caseId, Guid paymentId, VoidPaymentInput? req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var reason = req?.Reason?.Trim() ?? "";
        if (reason.Length is < 1 or > 200)
            return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["علت ابطال لازم است (حداکثر ۲۰۰ حرف)."] }));
        return VoidPaymentCoreAsync(caseId, paymentId, reason, req?.KeepForShop == true, me, db, clock, ct);
    }

    private static async Task<IResult> VoidPaymentCoreAsync(Guid caseId, Guid paymentId, string? reason, bool keepForShop, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await CaseServiceAccess.CanSeeCaseAsync(db, me.RequiredMembership, c, ct)) return Results.NotFound();
        var p = await db.Payments.SingleOrDefaultAsync(x => x.Id == paymentId && x.CaseId == caseId, ct);
        if (p is null) return Results.NotFound();
        p.DeletedAt = clock.UtcNow;
        p.DeletedBy = me.RequiredUserId;
        p.VoidReason = reason;
        p.KeepForShop = keepForShop;
        AddEvent(db, c, CaseEventTypes.PaymentVoided, me.RequiredUserId, p.DeletedAt.Value, new { p.AmountRials, p.Method, p.VoidReason, p.KeepForShop });
        await db.SaveChangesAsync(ct);
        return Results.Ok(await MoneyView(db, c.Id, me.RequiredMembership, ct));
    }

    // ───────── catalog ─────────

    private static async Task<IResult> ListCatalogAsync(string? q, string? kind, bool? all, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var items = db.CatalogItems.AsNoTracking();
        if (all != true) items = items.Where(x => x.IsActive);
        if (!string.IsNullOrEmpty(kind)) items = items.Where(x => x.Kind == kind);
        var term = q?.Trim();
        if (!string.IsNullOrEmpty(term) && term.Length <= 60)
        {
            var like = $"%{term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            items = items.Where(x => EF.Functions.ILike(x.Title, like, "\\")
                || (x.Brand != null && EF.Functions.ILike(x.Brand, like, "\\")));
        }
        // Purchase prices and profit are the owner's alone, whatever permissions others were given.
        var showCost = me.RequiredMembership.Role == Roles.Owner;
        return Results.Ok(await items.OrderBy(x => x.Title).Take(50)
            .Select(x => new
            {
                x.Id, x.Kind, x.Title, x.Brand, x.DefaultPriceRials,
                DefaultCostRials = showCost ? x.DefaultCostRials : null,
                x.DefaultWarrantyDays, x.IsActive, x.StandardItemId,
            })
            .ToListAsync(ct));
    }

    private static async Task<IResult> CreateCatalogAsync(CatalogInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var errors = ValidateCatalog(req, isNew: true);
        if (req.DefaultCostRials is { } dc && dc > (req.DefaultPriceRials ?? 0)) errors["defaultCostRials"] = ["قیمت خرید نمی‌تواند از قیمت فروش بیشتر باشد."];
        var brand = StandardCatalogVisibility.NormalizeBrand(req.Brand, out var brandErr);
        if (brandErr is not null) errors["brand"] = [brandErr];
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        var item = new CatalogItem
        {
            Kind = req.Kind!, Title = req.Title!.Trim(), Brand = brand, DefaultPriceRials = req.DefaultPriceRials ?? 0,
            DefaultCostRials = me.RequiredMembership.Has(Permissions.ReportsView) ? req.DefaultCostRials : null,
            DefaultWarrantyDays = req.DefaultWarrantyDays, CreatedAt = clock.UtcNow,
        };
        db.CatalogItems.Add(item);
        db.CatalogPriceLogs.Add(new CatalogPriceLog { CatalogItemId = item.Id, Source = "catalog", PriceRials = item.DefaultPriceRials, CostRials = item.DefaultCostRials, RecordedBy = me.RequiredUserId, RecordedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/catalog/{item.Id}", new { item.Id });
    }

    private static void LogPrice(ArteDbContext db, Guid catalogItemId, string source, CaseItem item, Guid by, DateTimeOffset at) =>
        db.CatalogPriceLogs.Add(new CatalogPriceLog
        {
            CatalogItemId = catalogItemId, Source = source, Quantity = item.Quantity, PriceRials = item.UnitPriceRials, CostRials = item.UnitCostRials,
            CaseId = item.CaseId, RecordedBy = by, RecordedAt = at,
        });

    /// <summary>The full buy and sell record of one catalog item, newest first. Purchase prices (and so profit) are the owner's alone.</summary>
    private static async Task<IResult> CatalogHistoryAsync(Guid id, RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        if (!await db.CatalogItems.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
        var showCost = me.RequiredMembership.Role == Roles.Owner;
        var rows = await db.CatalogPriceLogs.AsNoTracking().Where(x => x.CatalogItemId == id)
            .OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.Id).Take(300).ToListAsync(ct);
        var caseIds = rows.Where(r => r.CaseId != null).Select(r => r.CaseId!.Value).Distinct().ToList();
        var numbers = await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Number, ct);
        return Results.Ok(rows.Select(r => new
        {
            r.Id, r.Source, r.Quantity, r.PriceRials, CostRials = showCost ? r.CostRials : null, r.RecordedAt,
            CaseId = r.CaseId, CaseNumber = r.CaseId is { } cid && numbers.TryGetValue(cid, out var n) ? (long?)n : null,
        }));
    }

    private static async Task<IResult> UpdateCatalogAsync(Guid id, CatalogInput req, RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var errors = ValidateCatalog(req, isNew: false);
        if (req.Brand is not null)
        {
            var brand = StandardCatalogVisibility.NormalizeBrand(req.Brand, out var brandErr);
            if (brandErr is not null) errors["brand"] = [brandErr];
            else if (errors.Count == 0)
            {
                // applied below after load
            }
        }
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        var item = await db.CatalogItems.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (item is null) return Results.NotFound();
        var (oldPrice, oldCost) = (item.DefaultPriceRials, item.DefaultCostRials);
        if (req.Title is not null) item.Title = req.Title.Trim();
        if (req.Kind is not null) item.Kind = req.Kind;
        if (req.Brand is not null) item.Brand = StandardCatalogVisibility.NormalizeBrand(req.Brand, out _);
        if (req.DefaultPriceRials is not null) item.DefaultPriceRials = req.DefaultPriceRials.Value;
        if (req.DefaultCostRials is not null && me.RequiredMembership.Has(Permissions.ReportsView)) item.DefaultCostRials = req.DefaultCostRials;
        if (item.DefaultPriceRials != oldPrice || item.DefaultCostRials != oldCost)
            db.CatalogPriceLogs.Add(new CatalogPriceLog { CatalogItemId = item.Id, Source = "catalog", PriceRials = item.DefaultPriceRials, CostRials = item.DefaultCostRials, RecordedBy = me.RequiredUserId, RecordedAt = clock.UtcNow });
        if (req.DefaultWarrantyDays is not null) item.DefaultWarrantyDays = req.DefaultWarrantyDays == 0 ? null : req.DefaultWarrantyDays;
        if (req.IsActive is not null) item.IsActive = req.IsActive.Value;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // ───────── receivables (نسیه) ─────────

    private static async Task<IResult> ReceivablesAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var m = me.RequiredMembership;
        if (!m.Has(Permissions.PaymentsRecord) && !m.Has(Permissions.ReportsView))
            return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");

        // Deleted cases excluded by hand: the IgnoreQueryFilters on the customer join applies to the whole query.
        var delivered = await (from c in db.Cases.AsNoTracking()
                               where c.DeletedAt == null
                               join s in db.Stages on c.StageId equals s.Id
                               where s.Key == "delivered"
                               join cu in db.Customers.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]) on c.CustomerId equals cu.Id
                               select new { c.Id, c.Number, c.ClosedAt, c.CreditDueAt, cu.FullName, cu.Mobile, CustomerId = cu.Id })
            .ToListAsync(ct);
        var balances = await Balances(db, delivered.Select(d => d.Id).ToList(), ct);
        var rows = delivered
            .Select(d => new { d.Id, d.Number, d.ClosedAt, d.CreditDueAt, d.FullName, d.Mobile, d.CustomerId, BalanceRials = balances.GetValueOrDefault(d.Id) })
            .Where(r => r.BalanceRials > 0)
            .OrderBy(r => r.CreditDueAt ?? r.ClosedAt)
            .ToList();
        return Results.Ok(new { TotalRials = rows.Sum(r => r.BalanceRials), Cases = rows });
    }

    // ───────── shared ─────────

    /// <summary>Items, payments and totals for the case page. Purchase prices and profit only for cost-viewers.</summary>
    public static async Task<object> MoneyView(ArteDbContext db, Guid caseId, Membership m, CancellationToken ct)
    {
        var items = await db.CaseItems.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.AddedAt).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.PaidAt).ToListAsync(ct);
        // Soft-deleted (voided) payments stay visible on the invoice like the Manus layout; totals still use active only.
        var voidedPayments = await db.Payments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(x => x.CaseId == caseId && x.DeletedAt != null)
            .OrderBy(x => x.PaidAt).ToListAsync(ct);
        var performerIds = items.Where(i => i.PerformedBy != null).Select(i => i.PerformedBy!.Value).Distinct().ToList();
        var names = await db.Memberships.IgnoreQueryFilters([ArteDbContext.SupportFilter]).AsNoTracking().Where(x => performerIds.Contains(x.Id))
            .Select(x => new { x.Id, Name = x.DisplayName ?? x.User!.Mobile }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var money = CaseMoney.Of(items, payments);
        var showCost = m.Role == Roles.Owner;

        return new
        {
            Items = items.Select(i => new
            {
                i.Id, i.Kind, i.Title, i.Quantity, i.UnitPriceRials,
                UnitCostRials = showCost ? i.UnitCostRials : null,
                i.DiscountRials, i.Supplier, i.Status, i.PerformedBy,
                PerformedByName = i.PerformedBy is { } pb ? names.GetValueOrDefault(pb) : null,
                i.WarrantyDays, i.LineTotalRials, i.CaseServiceId,
                i.CustomerDamageId, i.CompensationExcessMode, i.CompensationCreditRials,
                // A line that is only waited for is not billed yet, but its profit is known: show it as expected, never as zero.
                ProfitRials = showCost && i.UnitCostRials != null
                    ? (i.IsPendingForProfit ? i.ExpectedProfitRials : i.LineTotalRials - i.LineCostRials)
                    : (long?)null,
                ProfitIsExpected = i.IsPendingForProfit,
                ExpectedTotalRials = i.IsPendingForProfit ? i.ExpectedTotalRials : (long?)null,
            }),
            Payments = payments.Select(p => new { p.Id, p.AmountRials, p.Method, p.PaidAt, p.Note, p.ReceiptId, p.TerminalId, p.CardId, VoidedAt = (DateTimeOffset?)null, VoidReason = (string?)null, KeepForShop = false })
                .Concat(voidedPayments.Select(p => new { p.Id, p.AmountRials, p.Method, p.PaidAt, p.Note, p.ReceiptId, p.TerminalId, p.CardId, VoidedAt = p.DeletedAt, p.VoidReason, p.KeepForShop }))
                .OrderBy(p => p.PaidAt)
                .ToList(),
            Money = new
            {
                money.TotalRials, money.PaidRials, money.BalanceRials, money.PartsRials, money.LaborRials, money.ServicesRials,
                money.DiscountRials, money.SubtotalRials,
                CostRials = showCost ? money.CostRials : (long?)null,
                ProfitRials = showCost ? money.ProfitRials : (long?)null,
                PendingProfitRials = showCost ? money.PendingProfitRials : (long?)null,
            },
            CanEditItems = true,
            CanRecordPayments = m.Has(Permissions.PaymentsRecord),
            CanSeeCost = showCost,
            RequireTransferReceipt = await db.Tenants.Where(t => t.Id == m.TenantId).Select(t => t.RequireTransferReceipt).SingleAsync(ct),
            Terminals = m.Has(Permissions.PaymentsRecord)
                ? await db.PaymentTerminals.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Bank }).ToListAsync(ct) : null,
            Cards = m.Has(Permissions.PaymentsRecord)
                ? await db.BankCards.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.HolderName).Select(x => new { x.Id, x.CardNumber, x.HolderName, x.Bank }).ToListAsync(ct) : null,
        };
    }

    /// <summary>Total, paid and balance of several cases in two queries.</summary>
    public static async Task<Dictionary<Guid, CaseMoney>> Totals(ArteDbContext db, List<Guid> caseIds, CancellationToken ct)
    {
        if (caseIds.Count == 0) return [];
        var items = await db.CaseItems.AsNoTracking().Where(x => caseIds.Contains(x.CaseId)).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().Where(x => caseIds.Contains(x.CaseId)).ToListAsync(ct);
        var itemsBy = items.ToLookup(x => x.CaseId);
        var paysBy = payments.ToLookup(x => x.CaseId);
        return caseIds.ToDictionary(id => id, id => CaseMoney.Of(itemsBy[id], paysBy[id]));
    }

    public static async Task<Dictionary<Guid, long>> Balances(ArteDbContext db, List<Guid> caseIds, CancellationToken ct)
    {
        if (caseIds.Count == 0) return [];
        var items = await db.CaseItems.AsNoTracking().Where(x => caseIds.Contains(x.CaseId)).ToListAsync(ct);
        var payments = await db.Payments.AsNoTracking().Where(x => caseIds.Contains(x.CaseId)).ToListAsync(ct);
        var itemsBy = items.ToLookup(x => x.CaseId);
        var paysBy = payments.ToLookup(x => x.CaseId);
        return caseIds.ToDictionary(id => id, id => CaseMoney.Of(itemsBy[id], paysBy[id]).BalanceRials);
    }

    /// <summary>A shop part bought for more than it is sold is almost always a typo (spec 08 R4).</summary>
    private static IResult? PriceError(CaseItem item) =>
        item.Supplier == Suppliers.Shop && item.UnitCostRials is { } cost && cost > item.UnitPriceRials
            ? Results.ValidationProblem(new Dictionary<string, string[]> { ["unitCostRials"] = ["قیمت خرید نمی‌تواند از قیمت فروش بیشتر باشد."] })
            : null;

    /// <summary>Null when ok; validation problem when the service id is not on this case.</summary>
    private static async Task<IResult?> ResolveCaseServiceLinkAsync(
        ArteDbContext db, Guid caseId, Guid? caseServiceId, bool clear, CancellationToken ct)
    {
        if (clear || caseServiceId is null) return null;
        var ok = await db.CaseServices.AsNoTracking()
            .AnyAsync(s => s.Id == caseServiceId && s.CaseId == caseId, ct);
        return ok ? null : Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["caseServiceId"] = ["خدمت انتخاب‌شده متعلق به این پرونده نیست."],
        });
    }

    /// <summary>
    /// After an item create/update/soft-delete, linked-service sale ceiling must still cover recorded wages.
    /// <paramref name="item"/> is the post-change row (may already be soft-deleted for remove preview);
    /// <paramref name="exceptItemId"/> excludes that id from the sibling set (for remove).
    /// </summary>
    private static async Task<IResult?> WageCapAfterItemChangeAsync(
        ArteDbContext db, CaseItem item, Guid? exceptItemId, CancellationToken ct)
    {
        if (item.CaseServiceId is not { } svcId) return null;
        var svc = await db.CaseServices.AsNoTracking().SingleOrDefaultAsync(s => s.Id == svcId, ct);
        if (svc is null) return null;

        // Always rebuild Cap from siblings + the in-memory post-change row (exclude DB copy of same id).
        var siblings = await db.CaseItems.AsNoTracking()
            .Where(i => i.CaseServiceId == svcId && i.Id != item.Id && i.Id != exceptItemId)
            .ToListAsync(ct);
        if (item.DeletedAt is null) siblings.Add(item);

        var cap = CaseServiceWages.CapRials(svc, siblings);
        var wages = await CaseServiceWages.ActiveWageSumAsync(db, svcId, null, ct);
        if (cap >= wages) return null;
        return Results.Problem(statusCode: 409,
            title: "با این تغییر، فروش خدمت از جمع دستمزد انجام‌دهندگان کمتر می‌شود.",
            extensions: new Dictionary<string, object?> { ["code"] = "wage_cap_exceeded", ["minSaleRials"] = wages });
    }

    private static bool CanEditMoney(Membership m, Case c) => CaseAccess.CanWorkOn(m, c) || m.Has(Permissions.CasesCreate);

    private static Task<bool> IsClosed(ArteDbContext db, Case c, CancellationToken ct) =>
        db.Stages.AnyAsync(s => s.Id == c.StageId && s.IsTerminal, ct);

    private static Dictionary<string, string[]> Validate(ItemInput req, bool isNew, Membership m)
    {
        var e = new Dictionary<string, string[]>();
        if (req.Kind is not null && !ItemKinds.All.Contains(req.Kind)) e["kind"] = ["نوع ردیف نامعتبر است."];
        if (isNew && string.IsNullOrWhiteSpace(req.Title) && req.CatalogItemId is null && req.StandardItemId is null) e["title"] = ["عنوان لازم است."];
        if (req.Title is { Length: > 120 } || req.Title is { } t && string.IsNullOrWhiteSpace(t) && !isNew) e["title"] = ["عنوان ۱ تا ۱۲۰ حرف."];
        if (req.Quantity is { } q && (q <= 0 || q > 10_000)) e["quantity"] = ["تعداد نامعتبر است."];
        if (req.UnitPriceRials is < 0 or > MaxRials) e["unitPriceRials"] = ["قیمت فروش نامعتبر است."];
        if (req.UnitCostRials is < 0 or > MaxRials) e["unitCostRials"] = ["قیمت خرید نامعتبر است."];
        if (req.DiscountRials is < 0 or > MaxRials) e["discountRials"] = ["تخفیف نامعتبر است."];
        if (req.Supplier is not null and not (Suppliers.Shop or Suppliers.Customer)) e["supplier"] = ["تأمین‌کننده نامعتبر است."];
        if (req.Status is not null and not (ItemStatuses.Needed or ItemStatuses.Used)) e["status"] = ["وضعیت نامعتبر است."];
        if (req.WarrantyDays is < 0 or > 3650) e["warrantyDays"] = ["ضمانت نامعتبر است."];
        if (req.UnitCostRials is not null && !m.Has(Permissions.ReportsView)) e["unitCostRials"] = ["ثبت قیمت خرید فقط برای مالک است."];
        return e;
    }

    private static Dictionary<string, string[]> ValidateCatalog(CatalogInput req, bool isNew)
    {
        var e = new Dictionary<string, string[]>();
        if (isNew && (req.Kind is null || !ItemKinds.All.Contains(req.Kind))) e["kind"] = ["نوع لازم است."];
        if (!isNew && req.Kind is not null && !ItemKinds.All.Contains(req.Kind)) e["kind"] = ["نوع نامعتبر است."];
        if (isNew && string.IsNullOrWhiteSpace(req.Title)) e["title"] = ["عنوان لازم است."];
        if (req.Title is { Length: > 120 }) e["title"] = ["حداکثر ۱۲۰ حرف."];
        if (req.DefaultPriceRials is < 0 or > MaxRials) e["defaultPriceRials"] = ["قیمت نامعتبر است."];
        if (req.DefaultCostRials is < 0 or > MaxRials) e["defaultCostRials"] = ["قیمت خرید نامعتبر است."];
        if (req.DefaultWarrantyDays is < 0 or > 3650) e["defaultWarrantyDays"] = ["ضمانت نامعتبر است."];
        if (req.Brand is { Length: > StandardCatalogVisibility.BrandMax })
            e["brand"] = [$"برند حداکثر {StandardCatalogVisibility.BrandMax} حرف."];
        return e;
    }

    private static void AddEvent(ArteDbContext db, Case c, string type, Guid actor, DateTimeOffset at, object data) =>
        db.CaseEvents.Add(new CaseEvent
        {
            TenantId = c.TenantId, CaseId = c.Id, Type = type, ActorUserId = actor, OccurredAt = at,
            Data = JsonSerializer.SerializeToDocument(data, Json),
        });
}
