using Arte.Core.Common;

namespace Arte.Core.Tenancy;

/// <summary>Owner request to change business type; Arte admin approves or rejects (doc 62 §4.4).</summary>
public sealed class BusinessTypeRequest : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public required string FromType { get; set; }
    public required string ToType { get; set; }
    public string? Note { get; set; }
    /// <summary>Intended text when <see cref="ToType"/> is <see cref="BusinessTypes.Other"/>.</summary>
    public string? OtherActivityText { get; set; }
    public string Status { get; set; } = BusinessTypeRequestStatuses.Pending;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }
}

public static class BusinessTypeRequestStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Pending, Approved, Rejected,
    };
}
