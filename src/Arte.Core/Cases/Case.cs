using System.Text.Json;
using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Cases;

public static class CaseRelations
{
    /// <summary>The customer came back with the same problem (warranty / رجوعی).</summary>
    public const string Comeback = "comeback";
    public const string FollowUp = "follow_up";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Comeback, FollowUp };
}

/// <summary>Why work on a case is stopped. Shown to people instead of a bare "waiting".</summary>
public static class WaitReasons
{
    public const string CustomerApproval = "customer_approval";   // منتظر تأیید هزینه توسط مشتری
    public const string CustomerParts = "customer_parts";         // منتظر قطعه‌ای که مشتری می‌آورد
    public const string ShopParts = "shop_parts";                 // منتظر تأمین قطعه توسط تعمیرگاه
    public const string OwnerDecision = "owner_decision";         // منتظر تصمیم استاد
    public const string Payment = "payment";                      // منتظر پرداخت
    public const string Customer = "customer";                    // منتظر مشتری (پاسخ، آوردن وسیله…)

    public static readonly IReadOnlySet<string> All = new HashSet<string>
        { CustomerApproval, CustomerParts, ShopParts, OwnerDecision, Payment, Customer };

    public static readonly IReadOnlySet<string> Parts = new HashSet<string> { CustomerParts, ShopParts };
}

public static class BodyStatuses
{
    public const string Ok = "ok";
    public const string Damaged = "damaged";
}

/// <summary>Stable keys for case request kinds (product doc 25). Persian labels are for display only.</summary>
public static class CaseRequestTypes
{
    public const string Wrenching = "wrenching";
    public const string Diagnosis = "diagnosis";
    public const string Repair = "repair";
    public const string Other = "other";

    public static readonly IReadOnlyList<(string Key, string TitleFa)> Catalog =
    [
        (Wrenching, "سرویس و بازدید"),
        (Diagnosis, "عیب‌یابی"),
        (Repair, "تعمیر"),
        (Other, "سایر درخواست"),
    ];

    public static readonly IReadOnlySet<string> All = new HashSet<string>(Catalog.Select(c => c.Key));

    /// <summary>Types that may be bound to a checklist in settings (not «سایر»).</summary>
    public static readonly IReadOnlyList<string> ChecklistBindable =
        [Wrenching, Diagnosis, Repair];

    /// <summary>Stored empty (legacy) is shown and treated as «سایر».</summary>
    public static string[] Effective(IReadOnlyList<string>? stored)
    {
        if (stored is null || stored.Count == 0) return [Other];
        var types = Catalog.Select(c => c.Key).Where(stored.Contains).ToArray();
        return types.Length > 0 ? types : [Other];
    }

    /// <summary>Validates and de-duplicates. Empty input is invalid for an explicit write.</summary>
    public static bool TryNormalize(string[]? input, out string[] normalized, out string? error)
    {
        normalized = [];
        error = null;
        if (input is null) { error = "نوع درخواست لازم است."; return false; }
        if (input.Length == 0) { error = "حداقل یک نوع درخواست انتخاب کنید."; return false; }
        if (input.Length > All.Count) { error = "انواع درخواست نامعتبر است."; return false; }
        var seen = new HashSet<string>();
        var list = new List<string>();
        foreach (var raw in input)
        {
            var key = raw?.Trim() ?? "";
            if (!All.Contains(key)) { error = "نوع درخواست نامعتبر است."; return false; }
            if (seen.Add(key)) list.Add(key);
        }
        // Stable product order.
        normalized = Catalog.Select(c => c.Key).Where(seen.Contains).ToArray();
        return true;
    }
}

public static class CustodyStatuses
{
    public const string InShop = "in_shop";
    public const string WithCustomer = "with_customer";
}

/// <summary>Which intake flow created the case (doc 59). Existing rows stay <see cref="Full"/>.</summary>
public static class CaseFlows
{
    public const string Full = "full";
    public const string Quick = "quick";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Full, Quick };
}

/// <summary>پرونده: one job for one customer (and usually one motorcycle), moving through the business workflow.</summary>
public sealed class Case : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public long Number { get; set; }

    public Guid CustomerId { get; set; }
    public Guid? AssetId { get; set; }
    public Guid WorkflowId { get; set; }
    public Guid StageId { get; set; }
    /// <summary><see cref="CaseFlows.Full"/> (default, including every case opened before quick intake) or <see cref="CaseFlows.Quick"/>.</summary>
    public string Flow { get; set; } = CaseFlows.Full;
    /// <summary>Client key for <c>POST /cases/quick</c> so a double tap does not open a second case. Null on every other case.</summary>
    public string? IdempotencyKey { get; set; }
    /// <summary>Membership (not user) of the staff member the job is assigned to.</summary>
    public Guid? AssigneeId { get; set; }

    public required string Request { get; set; }
    public string? Diagnosis { get; set; }
    public int? OdometerKm { get; set; }
    public long? EstimatedAmountRials { get; set; }
    public DateTimeOffset? PromisedAt { get; set; }

    /// <summary>Services the customer asked for, picked from the categorised list (no free text).</summary>
    public string[] RequestedServices { get; set; } = [];
    /// <summary>Problems the customer reported («ایراد اعلامی»), picked from a list; details go in Request.</summary>
    public string[] ReportedProblems { get; set; } = [];
    /// <summary>
    /// Top-level request kinds on this case (سرویس و بازدید / عیب‌یابی / تعمیر / سایر). Empty means pre-model data —
    /// treat as <see cref="CaseRequestTypes.Other"/> via <see cref="CaseRequestTypes.Effective"/>.
    /// </summary>
    public string[] RequestTypes { get; set; } = [];
    /// <summary>0 empty … 4 full, null = not checked.</summary>
    public short? FuelLevel { get; set; }
    /// <summary>ok | damaged, null = not checked.</summary>
    public string? BodyStatus { get; set; }
    public string? BodyNotes { get; set; }

    /// <summary>Why the job is stopped (any stage), null when it is moving. See WaitReasons.</summary>
    public string? WaitReason { get; set; }
    /// <summary>Created for the first-run tour (see Customer.IsSample).</summary>
    public bool IsSample { get; set; }
    /// <summary>Random code in the customer's tracking link (/t/{code}); unguessable, can be renewed.</summary>
    public string? TrackingCode { get; set; }

    /// <summary>geared | automatic for motorcycles (which intake checklist was used); null for everything else (see Workshop.MotorTypes).</summary>
    public string? MotorType { get; set; }

    public string CustodyStatus { get; set; } = CustodyStatuses.InShop;
    /// <summary>What came in with the motorcycle: helmet, key, papers, visible damage…</summary>
    public JsonDocument? IntakeChecklist { get; set; }

    public Guid? ParentCaseId { get; set; }
    public string? Relation { get; set; }
    public Guid? MergedIntoCaseId { get; set; }

    /// <summary>Set at delivery from the longest warranty on shop-supplied lines.</summary>
    public DateTimeOffset? WarrantyUntil { get; set; }
    /// <summary>Delivered with a balance (نسیه): when the customer promised to pay.</summary>
    public DateTimeOffset? CreditDueAt { get; set; }

    /// <summary>Returned after delivery; does not change workflow stage.</summary>
    public DateTimeOffset? ReturnMarkedAt { get; set; }
    public string? ReturnReason { get; set; }

    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset StageEnteredAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>
    /// First time the case was delivered. Stays set if the case is reopened or delivered again,
    /// so a closed month's sales do not move.
    /// </summary>
    public DateTimeOffset? FirstDeliveredAt { get; set; }
    public Guid OpenedBy { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    /// <summary>Postgres xmin: two people cannot move the same case at the same moment.</summary>
    public uint Version { get; set; }
}

/// <summary>Timeline entry. Append-only: never updated or deleted.</summary>
public sealed class CaseEvent : ITenantOwned
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public required string Type { get; set; }
    public Guid? ActorUserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public JsonDocument? Data { get; set; }
}

public static class CaseEventTypes
{
    public const string Opened = "case.opened";
    /// <summary>A quick-intake case was moved onto the default workflow at «پذیرش شد» (doc 59 §15.4).</summary>
    public const string ConvertedToFull = "case.converted_to_full";
    public const string StageChanged = "case.stage_changed";
    public const string Assigned = "case.assigned";
    public const string Updated = "case.updated";
    public const string NoteAdded = "case.note_added";
    public const string Reopened = "case.reopened";
    public const string Delivered = "case.delivered";
    public const string Cancelled = "case.cancelled";
    public const string Deleted = "case.deleted";
    public const string Restored = "case.restored";
    public const string CustodyChanged = "case.custody_changed";
    public const string WaitChanged = "case.wait_changed";
    public const string ItemAdded = "case.item_added";
    public const string ItemUpdated = "case.item_updated";
    public const string ItemRemoved = "case.item_removed";
    public const string PaymentRecorded = "payment.recorded";
    public const string PaymentVoided = "payment.voided";
    public const string Credit = "case.credit";
    public const string ChecklistChanged = "case.checklist_changed";
    /// <summary>User pressed «انتخاب همه» on the case visit checklist (one timeline row, not per tick).</summary>
    public const string ChecklistBulkChecked = "case.checklist_bulk_checked";
    public const string FindingAdded = "case.finding_added";
    public const string FindingRemoved = "case.finding_removed";
    public const string FindingRestored = "case.finding_restored";
    public const string ReceiptUploaded = "case.receipt_uploaded";
    public const string VideoPurged = "case.video_purged";
    public const string VideoRestored = "case.video_restored";
    public const string ReceiptReviewed = "case.receipt_reviewed";
    public const string CustomerDamageCreated = "case.customer_damage_created";
    public const string CustomerDamageUpdated = "case.customer_damage_updated";
    public const string CustomerDamageVoided = "case.customer_damage_voided";
    public const string CustomerDamageRestored = "case.customer_damage_restored";
    public const string ShopLossCreated = "case.shop_loss_created";
    public const string ShopLossUpdated = "case.shop_loss_updated";
    public const string ShopLossRemoved = "case.shop_loss_removed";
    public const string ShopLossRestored = "case.shop_loss_restored";
    public const string ReturnMarked = "case.return_marked";
    /// <summary>A service was added on the case (also added to the customer's requested list).</summary>
    public const string ServiceAdded = "case.service_added";
    /// <summary>A service was cancelled / removed from the request (doc 45); data: title, reason, source.</summary>
    public const string ServiceRemoved = "case.service_removed";
    public const string ServiceRestored = "case.service_restored";
}
