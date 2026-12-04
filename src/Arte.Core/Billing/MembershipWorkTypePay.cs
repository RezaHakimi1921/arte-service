using Arte.Core.Tenancy;

namespace Arte.Core.Billing;

/// <summary>
/// Per-performer × catalog work-type pay agreement (ARTE-21). Keys are <see cref="ServiceCatalog"/> keys, never free-text titles.
/// When missing for a (membership, catalogKey), the membership's default commission settings apply.
/// Changing a row never rewrites historical <see cref="CaseServicePerformer"/> snapshots or wage grants.
/// </summary>
public sealed class MembershipWorkTypePay : ITenantOwned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid MembershipId { get; set; }
    /// <summary>Stable <see cref="ServiceCatalog"/> service key (e.g. oil.engine).</summary>
    public required string CatalogKey { get; set; }
    public string CommissionType { get; set; } = CommissionTypes.None;
    public decimal? CommissionPercent { get; set; }
    public long? CommissionFixedRials { get; set; }
    public string CommissionBase { get; set; } = CommissionBases.CaseTotal;
    public DateTimeOffset UpdatedAt { get; set; }
}
