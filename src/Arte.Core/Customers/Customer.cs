using System.Text.Json;
using Arte.Core.Common;
using Arte.Core.Tenancy;

namespace Arte.Core.Customers;

public sealed class Customer : ITenantOwned, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public required string Mobile { get; set; }
    public string? FullName { get; set; }
    public string? Notes { get; set; }
    /// <summary>How the customer found this shop; one of the branch's own list (doc 66 §4).</summary>
    public string? AcquisitionSource { get; set; }
    /// <summary>Created for the first-run tour; removable in one go, never counted for licences or reports.</summary>
    public bool IsSample { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }
    public List<Asset> Assets { get; set; } = [];
}

/// <summary>Append-only: who changed a customer's acquisition source, from what to what.</summary>
public sealed class CustomerSourceChange : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CustomerId { get; set; }
    public string? From { get; set; }
    public required string To { get; set; }
    public Guid ChangedBy { get; set; }
    public DateTimeOffset At { get; set; }
}

public static class CustomerSourceOptions
{
    public const int MaxLength = 60;
    /// <summary>Used until the shop saves its own list.</summary>
    public static readonly string[] Defaults = ["اینستاگرام", "دوست یا آشنا", "گوگل و نقشه", "عبور از جلوی مغازه", "پیامک", "سایر"];
}

public static class AssetKinds
{
    public const string Car = "car";            // سواری
    public const string Suv = "suv";            // شاسی‌بلند
    public const string Van = "van";            // ون
    public const string Pickup = "pickup";      // وانت
    public const string Motorcycle = "motorcycle";
    /// <summary>Legacy / unspecified.</summary>
    public const string Vehicle = "vehicle";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Car, Suv, Van, Pickup, Motorcycle, Vehicle };
}

/// <summary>What the customer brings in: a vehicle today, any device later.</summary>
public sealed class Asset : ITenantOwned, ISoftDeletable, IDisposable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid CustomerId { get; set; }
    public required string Kind { get; set; }
    public required string Title { get; set; }
    public string? Identifier { get; set; }
    /// <summary>Vertical-specific fields (brand, model, year, color, engine number…).</summary>
    public JsonDocument? Attributes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public void Dispose() => Attributes?.Dispose();
}
