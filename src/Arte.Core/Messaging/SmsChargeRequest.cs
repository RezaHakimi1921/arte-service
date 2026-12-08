using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Messaging;

public static class SmsChargeRequestStates
{
    public const string Pending = "pending";
    /// <summary>Internal claim while CreditBranch runs; never left durable on success/failure paths.</summary>
    public const string Approving = "approving";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

/// <summary>
/// A shop asks Arte to credit SMS parts after a bank transfer. The wallet is unchanged until a platform admin
/// approves; the receipt file lives under Storage:Root/sms-charges, not CaseAttachment.
/// </summary>
public sealed class SmsChargeRequest : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public long AmountRial { get; set; }
    public long Parts { get; set; }
    public long SalePricePerPartRial { get; set; }
    public required string Status { get; set; }
    public required string StoragePath { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public string? Note { get; set; }
    public Guid RequestedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
    public Guid? LedgerEntryId { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}
