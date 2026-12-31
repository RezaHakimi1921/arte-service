using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Identity;

/// <summary>A scanned staff paper or promissory note (سفته). The file lives outside the web root (doc 66 §6).</summary>
public sealed class StaffDocument : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid MembershipId { get; set; }
    public required string Kind { get; set; }
    public long? AmountRials { get; set; }
    public string? Serial { get; set; }
    public DateOnly? HandedOn { get; set; }
    public string? HandedTo { get; set; }
    public DateOnly? ReturnedOn { get; set; }
    public string? ReturnedTo { get; set; }
    public string? Note { get; set; }
    public required string StoragePath { get; set; }
    public required string ContentType { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
}

/// <summary>Append-only history of one document, views included.</summary>
public sealed class StaffDocumentEvent : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public required string Type { get; set; }
    public string? Detail { get; set; }
    public Guid ActorUserId { get; set; }
    public DateTimeOffset At { get; set; }
}

public static class StaffDocumentKinds
{
    public const string BirthCertificate = "birth_certificate";
    public const string NationalCard = "national_card";
    public const string OtherId = "other_id";
    public const string Safteh = "safteh";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { BirthCertificate, NationalCard, OtherId, Safteh };
}
