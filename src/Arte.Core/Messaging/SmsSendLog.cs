namespace Arte.Core.Messaging;

public static class SmsSendLogStatuses
{
    public const string Sent = "sent";
    public const string Queued = "queued";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

/// <summary>
/// One row per send attempt that went through <c>ISmsProvider</c> (shop messages and the login code), whichever
/// provider carried it. Platform-managed like <see cref="SmsLedgerEntry"/>: not tenant-filtered, every query names its
/// TenantId. Append-only. «Sent» means the provider accepted it, not that a handset received it.
/// </summary>
public sealed class SmsSendLog
{
    public const int MaxBody = 2000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The branch; null for messages Arte pays for itself (the login code).</summary>
    public Guid? TenantId { get; set; }
    public Guid? CaseId { get; set; }
    public required string MessageKey { get; set; }
    /// <summary>Normalised mobile; the login code's mobile is masked (09xx***xxxx).</summary>
    public required string Mobile { get; set; }
    public required string Status { get; set; }
    public string? Error { get; set; }
    /// <summary>Parts spent by this attempt (0 when nothing was sent).</summary>
    public long Parts { get; set; }
    public string? Provider { get; set; }
    public string? ProviderMessageId { get; set; }
    /// <summary>The final text, up to <see cref="MaxBody"/> characters. For the login code the code itself is never stored.</summary>
    public string? BodyText { get; set; }
    public Guid? LedgerEntryId { get; set; }
    /// <summary>Set when this attempt came from the durable queue.</summary>
    public Guid? OutboundMessageId { get; set; }
    public string? IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
