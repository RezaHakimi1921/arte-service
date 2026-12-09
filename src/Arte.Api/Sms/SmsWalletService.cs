using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>A rule of the SMS credit was broken; Code is stable for the API, the message is Persian for the admin.</summary>
public sealed class SmsWalletException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Parts held back for one message; handed back if the message is not accepted.</summary>
public sealed record SmsReservation(Guid? TenantId, long Parts, string MessageKey, Guid? LedgerEntryId = null);

public sealed record SmsWalletStatus(
    long CentralParts, long CommittedParts, long HeadroomParts,
    long PurchasePricePerPartRial, long SalePricePerPartRial, long ProfitPerPartRial, long LowCentralParts,
    IReadOnlyList<string> Warnings);

/// <summary>
/// SMS credit in parts. Two levels: the central balance (what Arte holds at SmartX) and a balance per branch.
/// Rules, all enforced here and in no other place:
///  • a branch can never be given more than the central balance still leaves free (sum of branches ≤ central);
///  • a branch's message lowers its own balance and the central balance by the same parts;
///  • a message Arte pays for (the login code, tenant = null) lowers only the central balance;
///  • a branch that cannot pay is refused; the login code is refused only when the central balance is empty;
///  • a message that is not accepted gives its parts back.
/// Spending is a single conditional UPDATE, so two messages can never spend the same parts.
/// </summary>
public sealed class SmsWalletService(ArteDbContext db, IClock clock, ILogger<SmsWalletService> logger)
{
    public const string InsufficientCredit = "insufficient_credit";
    public const string CentralInsufficient = "central_insufficient";

    public async Task<SmsWalletStatus> StatusAsync(CancellationToken ct)
    {
        var s = await db.SmsSettings.AsNoTracking().SingleAsync(x => x.Id == 1, ct);
        var committed = await db.SmsWallets.AsNoTracking().SumAsync(w => (long?)w.BalanceParts, ct) ?? 0;
        var warnings = new List<string>();
        if (committed > s.CentralBalanceParts) warnings.Add("central_exceeded");
        if (s.CentralBalanceParts <= s.LowCentralParts) warnings.Add("central_low");
        return new SmsWalletStatus(s.CentralBalanceParts, committed, s.CentralBalanceParts - committed,
            s.PurchasePricePerPartRial, s.SalePricePerPartRial, s.SalePricePerPartRial - s.PurchasePricePerPartRial,
            s.LowCentralParts, warnings);
    }

    public async Task<long> BranchBalanceAsync(Guid tenantId, CancellationToken ct) =>
        await db.SmsWallets.AsNoTracking().Where(w => w.TenantId == tenantId).Select(w => (long?)w.BalanceParts).SingleOrDefaultAsync(ct) ?? 0;

    // ───────── spending ─────────

    public async Task<(SmsReservation? Reservation, string? Error)> ReserveAsync(Guid? tenantId, long parts, string messageKey, CancellationToken ct)
    {
        if (parts <= 0) return (new SmsReservation(tenantId, 0, messageKey), null);
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        long? branchAfter = null;
        if (tenantId is { } t)
        {
            var n = await db.SmsWallets.Where(w => w.TenantId == t && w.BalanceParts >= parts)
                .ExecuteUpdateAsync(u => u.SetProperty(w => w.BalanceParts, w => w.BalanceParts - parts).SetProperty(w => w.UpdatedAt, now), ct);
            if (n == 0) return (null, InsufficientCredit);
            branchAfter = await db.SmsWallets.Where(w => w.TenantId == t).Select(w => w.BalanceParts).SingleAsync(ct);
        }

        var c = await db.SmsSettings.Where(x => x.Id == 1 && x.CentralBalanceParts >= parts)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CentralBalanceParts, x => x.CentralBalanceParts - parts).SetProperty(x => x.UpdatedAt, now), ct);
        if (c == 0) return (null, CentralInsufficient);   // the transaction is dropped: the branch parts come back too
        var s = await db.SmsSettings.AsNoTracking().SingleAsync(x => x.Id == 1, ct);

        var spend = new SmsLedgerEntry
        {
            TenantId = tenantId, Kind = tenantId is null ? SmsLedgerKinds.SpendArte : SmsLedgerKinds.Spend,
            Parts = -parts, BalanceAfter = branchAfter, CentralAfter = s.CentralBalanceParts, MessageKey = messageKey, CreatedAt = now,
        };
        db.SmsLedger.Add(spend);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        if (s.CentralBalanceParts <= s.LowCentralParts)
            logger.LogWarning("SMS central balance is low: {Parts} parts left. Charge the SmartX panel and record it in the admin panel.", s.CentralBalanceParts);
        return (new SmsReservation(tenantId, parts, messageKey, spend.Id), null);
    }

    public async Task RefundAsync(SmsReservation r, CancellationToken ct = default)
    {
        if (r.Parts <= 0) return;
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        long? branchAfter = null;
        if (r.TenantId is { } t)
        {
            await db.SmsWallets.Where(w => w.TenantId == t)
                .ExecuteUpdateAsync(u => u.SetProperty(w => w.BalanceParts, w => w.BalanceParts + r.Parts).SetProperty(w => w.UpdatedAt, now), ct);
            branchAfter = await db.SmsWallets.Where(w => w.TenantId == t).Select(w => w.BalanceParts).SingleAsync(ct);
        }
        await db.SmsSettings.Where(x => x.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CentralBalanceParts, x => x.CentralBalanceParts + r.Parts).SetProperty(x => x.UpdatedAt, now), ct);
        var central = await db.SmsSettings.Where(x => x.Id == 1).Select(x => x.CentralBalanceParts).SingleAsync(ct);
        db.SmsLedger.Add(new SmsLedgerEntry
        {
            TenantId = r.TenantId, Kind = SmsLedgerKinds.Refund, Parts = r.Parts, BalanceAfter = branchAfter,
            CentralAfter = central, MessageKey = r.MessageKey, CreatedAt = now,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    // ───────── admin ─────────

    /// <summary>Parts for an amount paid, at the given price per part (whole parts only).</summary>
    public static long PartsFor(long amountRial, long pricePerPartRial) =>
        pricePerPartRial <= 0 ? 0 : amountRial / pricePerPartRial;

    /// <summary>Arte bought credit at SmartX: the central balance grows.</summary>
    public async Task<long> TopUpCentralAsync(long parts, long? amountRial, string? note, Guid? by, CancellationToken ct)
    {
        if (parts <= 0) throw new SmsWalletException("invalid_parts", "تعداد پارت باید بیشتر از صفر باشد.");
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SmsSettings.Where(x => x.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CentralBalanceParts, x => x.CentralBalanceParts + parts).SetProperty(x => x.UpdatedAt, now), ct);
        var central = await db.SmsSettings.Where(x => x.Id == 1).Select(x => x.CentralBalanceParts).SingleAsync(ct);
        db.SmsLedger.Add(new SmsLedgerEntry { Kind = SmsLedgerKinds.CentralTopUp, Parts = parts, CentralAfter = central, AmountRial = amountRial, Note = Cut(note), CreatedBy = by, CreatedAt = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return central;
    }

    /// <summary>The central balance is set to what the SmartX panel shows (until SmartX offers a balance API, by hand).</summary>
    public async Task<long> SyncCentralAsync(long parts, string? note, Guid? by, CancellationToken ct)
    {
        if (parts < 0) throw new SmsWalletException("invalid_parts", "موجودی نمی‌تواند منفی باشد.");
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var before = await db.SmsSettings.Where(x => x.Id == 1).Select(x => x.CentralBalanceParts).SingleAsync(ct);
        await db.SmsSettings.Where(x => x.Id == 1)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CentralBalanceParts, parts).SetProperty(x => x.UpdatedAt, now), ct);
        db.SmsLedger.Add(new SmsLedgerEntry { Kind = SmsLedgerKinds.CentralSync, Parts = parts - before, CentralAfter = parts, Note = Cut(note), CreatedBy = by, CreatedAt = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return parts;
    }

    /// <summary>
    /// Gives a branch credit (negative: takes it back). Refused when the branches together would hold more than the
    /// central balance, so a customer can never be promised credit Arte has not bought.
    /// </summary>
    /// <summary>Stable ledger note for one charge-request credit; used to resume approve without double-crediting.</summary>
    public static string ChargeRequestLedgerNote(Guid chargeRequestId) => $"charge-request:{chargeRequestId:N}";

    public async Task<long> CreditBranchAsync(Guid tenantId, long deltaParts, long? amountRial, string? note, Guid? by, CancellationToken ct)
    {
        var (balance, _) = await CreditBranchWithLedgerAsync(tenantId, deltaParts, amountRial, note, by, ct);
        return balance;
    }

    public async Task<(long Balance, Guid LedgerId)> CreditBranchWithLedgerAsync(
        Guid tenantId, long deltaParts, long? amountRial, string? note, Guid? by, CancellationToken ct,
        string? sourceType = null, Guid? sourceId = null)
    {
        if (deltaParts == 0) throw new SmsWalletException("invalid_parts", "تعداد پارت نباید صفر باشد.");
        if (!await db.Tenants.AnyAsync(t => t.Id == tenantId, ct)) throw new SmsWalletException("not_found", "شعبه پیدا نشد.");
        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Taking the settings row's lock first makes two simultaneous gifts check the headroom one after the other.
        await db.SmsSettings.Where(x => x.Id == 1).ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, now), ct);
        var central = await db.SmsSettings.Where(x => x.Id == 1).Select(x => x.CentralBalanceParts).SingleAsync(ct);
        var committed = await db.SmsWallets.SumAsync(w => (long?)w.BalanceParts, ct) ?? 0;

        var wallet = await db.SmsWallets.SingleOrDefaultAsync(w => w.TenantId == tenantId, ct);
        if (wallet is null)
        {
            wallet = new TenantSmsWallet { TenantId = tenantId, BalanceParts = 0, UpdatedAt = now };
            db.SmsWallets.Add(wallet);
        }
        if (deltaParts > 0 && committed + deltaParts > central)
            throw new SmsWalletException("exceeds_central",
                $"شارژ دفتر مرکزی کافی نیست: آزاد {Math.Max(0, central - committed):N0} پارت است. اول پنل اسمارت را شارژ و موجودی مرکزی را ثبت کنید.");
        if (wallet.BalanceParts + deltaParts < 0)
            throw new SmsWalletException("negative_balance", $"موجودی شعبه {wallet.BalanceParts:N0} پارت است؛ بیشتر از آن برداشت نمی‌شود.");

        wallet.BalanceParts += deltaParts;
        wallet.UpdatedAt = now;
        var entry = new SmsLedgerEntry
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId, Kind = SmsLedgerKinds.Credit, Parts = deltaParts, BalanceAfter = wallet.BalanceParts,
            CentralAfter = central, AmountRial = amountRial, Note = Cut(note), CreatedBy = by, CreatedAt = now,
            SourceType = sourceType, SourceId = sourceId,
        };
        db.SmsLedger.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (sourceType is not null && sourceId is not null)
        {
            await tx.RollbackAsync(ct);
            var existingId = await db.SmsLedger.AsNoTracking()
                .Where(l => l.SourceType == sourceType && l.SourceId == sourceId)
                .Select(l => l.Id)
                .SingleAsync(ct);
            return (await BranchBalanceAsync(tenantId, ct), existingId);
        }
        await tx.CommitAsync(ct);
        if (deltaParts > 0) await PulseTenantAsync(tenantId, now, ct);
        return (wallet.BalanceParts, entry.Id);
    }

    /// <summary>
    /// Credits a branch for one charge request at most once (ledger note is the idempotency key).
    /// Returns the ledger row id to attach on the request.
    /// </summary>
    public async Task<(long Balance, Guid LedgerId)> CreditBranchForChargeRequestAsync(
        Guid tenantId, long deltaParts, long amountRial, Guid chargeRequestId, Guid? by, CancellationToken ct)
    {
        var marker = ChargeRequestLedgerNote(chargeRequestId);
        var existingId = await db.SmsLedger.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.Kind == SmsLedgerKinds.Credit && l.Note == marker)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync(ct);
        if (existingId is { } lid)
            return (await BranchBalanceAsync(tenantId, ct), lid);

        return await CreditBranchWithLedgerAsync(tenantId, deltaParts, amountRial, marker, by, ct);
    }

    /// <summary>Credits a branch for one approved <see cref="SmsOrder"/> at most once.</summary>
    public async Task<(long Balance, Guid LedgerId)> CreditOrderAsync(Guid orderId, Guid? by, CancellationToken ct)
    {
        var order = await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == orderId, ct)
            ?? throw new SmsWalletException("not_found", "سفارش پیامک پیدا نشد.");

        if (order.Status == SmsOrderStatuses.Rejected)
            throw new SmsWalletException("order_rejected", "این سفارش رد شده است.");
        if (order.Status == SmsOrderStatuses.Approved && order.LedgerEntryId is { } done)
            return (await BranchBalanceAsync(order.TenantId, ct), done);

        var existingId = await db.SmsLedger.AsNoTracking()
            .Where(l => l.SourceType == SmsLedgerSourceTypes.SmsOrder && l.SourceId == orderId)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync(ct);
        if (existingId is { } lid)
        {
            await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(o => o.Id == orderId && o.LedgerEntryId == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(o => o.LedgerEntryId, lid)
                    .SetProperty(o => o.Status, SmsOrderStatuses.Approved), ct);
            return (await BranchBalanceAsync(order.TenantId, ct), lid);
        }

        var marker = ChargeRequestLedgerNote(order.ChargeRequestId ?? orderId);
        var markerId = await db.SmsLedger.AsNoTracking()
            .Where(l => l.TenantId == order.TenantId && l.Kind == SmsLedgerKinds.Credit && l.Note == marker)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync(ct);
        if (markerId is { } mid)
        {
            var linkedAt = clock.UtcNow;
            await db.SmsLedger.Where(l => l.Id == mid && l.SourceType == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(l => l.SourceType, SmsLedgerSourceTypes.SmsOrder)
                    .SetProperty(l => l.SourceId, orderId), ct);
            await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(o => o.Id == orderId)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(o => o.Status, SmsOrderStatuses.Approved)
                    .SetProperty(o => o.LedgerEntryId, mid), ct);
            await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(p => p.OrderId == orderId && p.Status == SmsOrderPaymentStatuses.Pending)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(p => p.Status, SmsOrderPaymentStatuses.Succeeded)
                    .SetProperty(p => p.VerifiedBy, by)
                    .SetProperty(p => p.VerifiedAt, linkedAt), ct);
            return (await BranchBalanceAsync(order.TenantId, ct), mid);
        }
        var (balance, ledgerId) = await CreditBranchWithLedgerAsync(
            order.TenantId, order.Parts, order.BaseAmountRial, marker, by, ct,
            SmsLedgerSourceTypes.SmsOrder, orderId);

        var creditedAt = clock.UtcNow;
        await db.SmsOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, SmsOrderStatuses.Approved)
                .SetProperty(o => o.LedgerEntryId, ledgerId), ct);
        await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(p => p.OrderId == orderId && p.Status == SmsOrderPaymentStatuses.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(p => p.Status, SmsOrderPaymentStatuses.Succeeded)
                .SetProperty(p => p.VerifiedBy, by)
                .SetProperty(p => p.VerifiedAt, creditedAt), ct);

        return (balance, ledgerId);
    }

    private async Task PulseTenantAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.TenantId == tenantId && x.DeletedAt == null && x.Status == SmsOutboundStatuses.Queued)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.NextAttemptAt, now), ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not wake SMS outbound queue for tenant {TenantId}", tenantId);
        }
    }

    public async Task SetPricesAsync(long purchaseRial, long saleRial, long? lowCentralParts, CancellationToken ct)
    {
        if (purchaseRial <= 0 || saleRial <= 0) throw new SmsWalletException("invalid_price", "قیمت باید بیشتر از صفر باشد.");
        if (saleRial < purchaseRial) throw new SmsWalletException("loss", "قیمت فروش نمی‌تواند از قیمت خرید کمتر باشد.");
        var row = await db.SmsSettings.SingleAsync(x => x.Id == 1, ct);
        row.PurchasePricePerPartRial = purchaseRial;
        row.SalePricePerPartRial = saleRial;
        if (lowCentralParts is { } low) row.LowCentralParts = Math.Max(0, low);
        row.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private static string? Cut(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(300, s.Trim().Length)];
}
