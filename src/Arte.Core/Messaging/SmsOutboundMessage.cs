using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Messaging;

public static class SmsOutboundStatuses
{
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string Sent = "sent";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// Durable shop SMS waiting for wallet credit or a later send attempt. OTP never uses this table.
/// Provider acceptance is Status=sent; handset delivery is out of scope here.
/// </summary>
public sealed class SmsOutboundMessage : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid? CaseId { get; set; }
    public required string MessageKey { get; set; }
    public required string Mobile { get; set; }
    public required string TokensJson { get; set; }
    public string? ExtraJson { get; set; }
    public required string Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastError { get; set; }
    public string? ProviderMessageId { get; set; }
    public required string IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledBy { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}
