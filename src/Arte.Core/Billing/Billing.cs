using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Billing;

public static class ItemKinds
{
    public const string Part = "part";        // قطعه
    public const string Labor = "labor";      // اجرت
    public const string Service = "service";  // خدمت (بسته یا خدمت ثابت)

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Part, Labor, Service };
}

public static class Suppliers
{
    public const string Shop = "shop";
    /// <summary>The customer brought the part: billed at zero, kept in the vehicle's history, no shop warranty.</summary>
    public const string Customer = "customer";
}

public static class ItemStatuses
{
    /// <summary>Needed but not fitted yet (e.g. waiting for the part); not billed.</summary>
    public const string Needed = "needed";
    public const string Used = "used";
}

public static class PaymentMethods
{
    public const string Cash = "cash";
    public const string Card = "card";          // کارت‌خوان
    public const string Transfer = "transfer";  // کارت به کارت / انتقال
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Cash, Card, Transfer, Other };
}

/// <summary>A part, labor or service on a case. Money is in rials.</summary>
public sealed class CaseItem : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public required string Kind { get; set; }
    public required string Title { get; set; }
    public decimal Quantity { get; set; } = 1;
    /// <summary>Sale price per unit (what the customer pays).</summary>
    public long UnitPriceRials { get; set; }
    /// <summary>Purchase price per unit. Only owners / reports.view ever see it.</summary>
    public long? UnitCostRials { get; set; }
    public long DiscountRials { get; set; }
    public string Supplier { get; set; } = Suppliers.Shop;
    public string Status { get; set; } = ItemStatuses.Used;
    /// <summary>
    /// First time this line became <see cref="ItemStatuses.Used"/>. Kept if the line later waits for a part,
    /// so a part fitted after delivery is attributed to this moment, not to a later edit.
    /// </summary>
    public DateTimeOffset? UsedAt { get; set; }
    /// <summary>Membership of the staff member who did the labor (wage / commission reports).</summary>
    public Guid? PerformedBy { get; set; }
    public int? WarrantyDays { get; set; }
    public Guid? CatalogItemId { get; set; }
    /// <summary>Link to the operational <see cref="Arte.Core.Cases.CaseService"/> (ARTE-22). Invoice totals stay on items only.</summary>
    public Guid? CaseServiceId { get; set; }
    /// <summary>Compensation for customer damage credit; only applied when Status is used.</summary>
    public Guid? CustomerDamageId { get; set; }
    /// <summary>When sale price exceeds remaining credit: customer_purchase or shop_loss.</summary>
    public string? CompensationExcessMode { get; set; }
    /// <summary>How much of this line reduced customer damage credit (rials).</summary>
    public long CompensationCreditRials { get; set; }
    /// <summary>Shop loss row created for excess under shop_loss mode (upsert on edit).</summary>
    public Guid? CompensationShopLossId { get; set; }
    public Guid AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public bool Billable => Status == ItemStatuses.Used && Supplier == Suppliers.Shop;

    /// <summary>Stamps <see cref="UsedAt"/> the first time the line is used. Later transitions do not move it.</summary>
    public void StampFirstUsed(DateTimeOffset now)
    {
        if (Status == ItemStatuses.Used && UsedAt is null)
            UsedAt = now;
    }

    /// <summary>What the customer is charged for this line.</summary>
    public long LineTotalRials => Billable ? Math.Max(0, (long)Math.Round(Quantity * UnitPriceRials) - DiscountRials) : 0;

    public long LineCostRials => Billable && UnitCostRials is { } c ? (long)Math.Round(Quantity * c) : 0;

    /// <summary>The discount that really reduced this line's price (never more than the line's price); zero when the line is not billed.</summary>
    public long AppliedDiscountRials => Billable ? Math.Min(DiscountRials, Math.Max(0, (long)Math.Round(Quantity * UnitPriceRials))) : 0;

    /// <summary>A shop line still waiting for its part: not billed yet, but its profit is already known.</summary>
    public bool IsPendingForProfit => Status == ItemStatuses.Needed && Supplier == Suppliers.Shop;

    /// <summary>What the line will bring in once it is fitted (sale price minus discount), whatever its status. Customer parts are zero.</summary>
    public long ExpectedTotalRials => Supplier == Suppliers.Shop ? Math.Max(0, (long)Math.Round(Quantity * UnitPriceRials) - DiscountRials) : 0;

    public long ExpectedCostRials => Supplier == Suppliers.Shop && UnitCostRials is { } c ? (long)Math.Round(Quantity * c) : 0;

    /// <summary>Profit the line will make when fitted; shown for lines that are only waited for, so «منتظر قطعه» is not read as zero profit.</summary>
    public long ExpectedProfitRials => ExpectedTotalRials - ExpectedCostRials;
}

public sealed class Payment : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public Guid CustomerId { get; set; }
    public long AmountRials { get; set; }
    public required string Method { get; set; }
    public DateTimeOffset PaidAt { get; set; }
    public Guid RecordedBy { get; set; }
    public string? Note { get; set; }
    /// <summary>Photo of the bank receipt (CaseAttachment with purpose receipt), optional unless the business requires it.</summary>
    public Guid? ReceiptId { get; set; }
    /// <summary>Card reader used (method card) or the shop card paid into (method transfer); optional.</summary>
    public Guid? TerminalId { get; set; }
    public Guid? CardId { get; set; }
    /// <summary>
    /// Client-supplied key so a retried POST (weak network / double tap) does not create a second payment.
    /// Unique per tenant while the payment is active (see partial index).
    /// </summary>
    public string? IdempotencyKey { get; set; }
    /// <summary>Set when the payment is voided; shown on the invoice timeline.</summary>
    public string? VoidReason { get; set; }
    /// <summary>When voiding, keep the receipt/note visible for the shop's own records.</summary>
    public bool KeepForShop { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}

/// <summary>Price list the shop reuses; free-text lines are always allowed too.</summary>
public sealed class CatalogItem : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public required string Kind { get; set; }
    public required string Title { get; set; }
    public long DefaultPriceRials { get; set; }
    public long? DefaultCostRials { get; set; }
    public int? DefaultWarrantyDays { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>This business's price for a shared starter item; updated to the last price used.</summary>
    public Guid? StandardItemId { get; set; }
    /// <summary>Optional brand on a shop-owned row (doc 64); for standard-linked rows usually copied from StandardItem.</summary>
    public string? Brand { get; set; }
}

/// <param name="DiscountRials">Discounts actually applied on billed lines.</param>
/// <param name="SubtotalRials">Total before discounts (TotalRials + DiscountRials).</param>
/// <param name="PendingProfitRials">Expected profit of shop lines that are still waiting for the part (not in ProfitRials, which is the billed profit).</param>
public sealed record CaseMoney(long TotalRials, long PaidRials, long BalanceRials, long PartsRials, long LaborRials,
    long ServicesRials, long CostRials, long ProfitRials, long DiscountRials = 0, long SubtotalRials = 0, long PendingProfitRials = 0)
{
    public static CaseMoney Of(IEnumerable<CaseItem> items, IEnumerable<Payment> payments)
    {
        var billable = items.Where(i => i.DeletedAt == null).ToList();
        var total = billable.Sum(i => i.LineTotalRials);
        var paid = payments.Where(p => p.DeletedAt == null).Sum(p => p.AmountRials);
        var cost = billable.Sum(i => i.LineCostRials);
        var discount = billable.Sum(i => i.AppliedDiscountRials);
        return new CaseMoney(
            total, paid, total - paid,
            billable.Where(i => i.Kind == ItemKinds.Part).Sum(i => i.LineTotalRials),
            billable.Where(i => i.Kind == ItemKinds.Labor).Sum(i => i.LineTotalRials),
            billable.Where(i => i.Kind == ItemKinds.Service).Sum(i => i.LineTotalRials),
            cost, total - cost,
            discount, total + discount,
            billable.Where(i => i.IsPendingForProfit && i.UnitCostRials != null).Sum(i => i.ExpectedProfitRials));
    }

    /// <summary>
    /// Profit on billed shop parts. A missing purchase price is zero cost (see <see cref="CaseItem.LineCostRials"/>),
    /// so the whole sale counts as profit — the same rule <see cref="Of"/> uses for the case page.
    /// </summary>
    public static long PartsProfitRials(IEnumerable<CaseItem> items) =>
        items.Where(i => i.Kind == ItemKinds.Part).Sum(i => i.LineTotalRials - i.LineCostRials);

    /// <summary>Billed shop parts with no purchase price. They stay inside <see cref="PartsProfitRials"/>; the owner is warned.</summary>
    public static int MissingPurchasePriceCount(IEnumerable<CaseItem> items) =>
        items.Count(i => i.Kind == ItemKinds.Part && i.UnitCostRials is null);
}

/// <summary>
/// The permanent record of what an item was bought and sold for, one row per event. Append-only: rows are never
/// edited or deleted, so «bought for 200, sold for 300; later bought for 300, sold for 400» is always readable.
/// </summary>
public sealed class CatalogPriceLog : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CatalogItemId { get; set; }
    /// <summary>"sale" (a line on a case), "sale_edit" (that line's price was changed) or "catalog" (the default price was set or edited).</summary>
    public required string Source { get; set; }
    public decimal? Quantity { get; set; }
    public long PriceRials { get; set; }
    /// <summary>Purchase price per unit; shown to the owner only.</summary>
    public long? CostRials { get; set; }
    public Guid? CaseId { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
}
