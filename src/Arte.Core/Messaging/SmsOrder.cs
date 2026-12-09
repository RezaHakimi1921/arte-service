using Arte.Core.Tenancy;

namespace Arte.Core.Messaging;

public static class SmsOrderStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

public static class SmsOrderPaymentMethods
{
    public const string ManualReceipt = "manual_receipt";
    public const string Gateway = "gateway";
}

public static class SmsOrderPaymentStatuses
{
    public const string Pending = "pending";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
}

public static class SmsLedgerSourceTypes
{
    public const string SmsOrder = "sms_order";
}

/// <summary>SMS credit purchase; never soft-deleted. Payments live in <see cref="SmsOrderPayment"/>.</summary>
public sealed class SmsOrder : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public required string PackageCode { get; set; }
    public int Quantity { get; set; }
    public long BaseAmountRial { get; set; }
    public int TaxRateBp { get; set; }
    public long TaxRial { get; set; }
    public long TotalRial { get; set; }
    public long UnitPriceRial { get; set; }
    public long Parts { get; set; }
    public required string Status { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? LedgerEntryId { get; set; }
    public string? Note { get; set; }
    public string? ReviewNote { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    /// <summary>Dual-write link to legacy <see cref="SmsChargeRequest"/>; unique when set.</summary>
    public Guid? ChargeRequestId { get; set; }
}

/// <summary>One payment attempt for an <see cref="SmsOrder"/> (manual receipt or gateway).</summary>
public sealed class SmsOrderPayment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OrderId { get; set; }
    public Guid TenantId { get; set; }
    public required string Method { get; set; }
    public required string Status { get; set; }
    public long AmountRial { get; set; }
    public string? StoragePath { get; set; }
    public string? ContentType { get; set; }
    public long? SizeBytes { get; set; }
    /// <summary>Lowercase hex SHA-256 of receipt bytes; unique among succeeded payments when set.</summary>
    public string? ReceiptSha256 { get; set; }
    public string? Gateway { get; set; }
    public string? GatewayRef { get; set; }
    public string? GatewayTraceNo { get; set; }
    public Guid? VerifiedBy { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? RawResultHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record SmsPackageDefinition(string Code, string Title, int AmountToman, bool IsActive, int SortOrder);

public static class SmsPackageCatalog
{
    public const int DefaultTaxRateBp = 1000;

    public static readonly SmsPackageDefinition[] DefaultPackages =
    [
        new("pkg_100k", "۱۰۰ هزار تومان", 100_000, true, 1),
        new("pkg_500k", "۵۰۰ هزار تومان", 500_000, true, 2),
        new("pkg_1m", "۱ میلیون تومان", 1_000_000, true, 3),
        new("pkg_5m", "۵ میلیون تومان", 5_000_000, true, 4),
        new("pkg_10m", "۱۰ میلیون تومان", 10_000_000, true, 5),
    ];

    // Must match EF HasData / migrations (default System.Text.Json = PascalCase property names).
    public static string DefaultPackagesJson { get; } = System.Text.Json.JsonSerializer.Serialize(DefaultPackages);
}

public static class SmsOrderAmounts
{
    /// <summary>Tax in rials (floor) from base amount and basis points (1000 = 10%).</summary>
    public static long TaxRialFromBase(long baseAmountRial, int taxRateBp) =>
        taxRateBp <= 0 || baseAmountRial <= 0 ? 0 : baseAmountRial * taxRateBp / 10_000;

    /// <summary>Package order: base = unit price × quantity; tax on base; parts from base only.</summary>
    public static (long BaseAmountRial, long TaxRial, long TotalRial, long Parts) ForPackage(
        long packageAmountRial, int quantity, int taxRateBp, long salePricePerPartRial)
    {
        if (quantity < 1) quantity = 1;
        var baseAmount = packageAmountRial * quantity;
        var tax = TaxRialFromBase(baseAmount, taxRateBp);
        var parts = salePricePerPartRial <= 0 ? 0 : baseAmount / salePricePerPartRial;
        return (baseAmount, tax, baseAmount + tax, parts);
    }

    /// <summary>Maps legacy free-amount charge to order snapshot (tax stored; parts still from base only).</summary>
    public static (long BaseAmountRial, long TaxRial, long TotalRial) ForLegacyFreeAmount(long amountRial, int taxRateBp)
    {
        var tax = TaxRialFromBase(amountRial, taxRateBp);
        return (amountRial, tax, amountRial + tax);
    }

    public static string MapChargeStatusToOrder(string chargeStatus) => chargeStatus switch
    {
        SmsChargeRequestStates.Approved => SmsOrderStatuses.Approved,
        SmsChargeRequestStates.Rejected => SmsOrderStatuses.Rejected,
        _ => SmsOrderStatuses.Pending,
    };

    public static string MapChargeStatusToPayment(string chargeStatus) => chargeStatus switch
    {
        SmsChargeRequestStates.Approved => SmsOrderPaymentStatuses.Succeeded,
        SmsChargeRequestStates.Rejected => SmsOrderPaymentStatuses.Failed,
        _ => SmsOrderPaymentStatuses.Pending,
    };
}