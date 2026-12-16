using Arte.Api.Onboarding;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Surveys;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Tenants;

/// <summary>Applies a business-type change: trim services, refresh vehicle kinds, sample, audit, in-app notice (doc 62 §4).</summary>
public static class BusinessTypeService
{
    public const int OtherActivityMax = 80;
    public const int RequestNoteMax = 200;

    public static string? ValidateOtherActivity(string businessType, string? text, out string? normalized)
    {
        normalized = null;
        if (businessType != BusinessTypes.Other)
        {
            if (!string.IsNullOrWhiteSpace(text))
                return "توضیح فعالیت فقط برای نوع «سایر» است.";
            return null;
        }
        var t = text?.Trim() ?? "";
        if (t.Length == 0) return "برای نوع «سایر» بنویسید چه کاری انجام می‌دهید.";
        if (t.Length > OtherActivityMax) return $"توضیح حداکثر {OtherActivityMax} حرف.";
        normalized = t;
        return null;
    }

    public static async Task ApplyTypeAsync(ArteDbContext db, Tenant tenant, string toType, string? otherActivity,
        Guid actorUserId, IClock clock, Audit audit, string auditType, string? auditDetail, CancellationToken ct,
        TenantContext? tenantContext = null)
    {
        var from = tenant.BusinessType;
        tenant.BusinessType = toType;
        tenant.OtherActivityText = toType == BusinessTypes.Other ? otherActivity : null;

        if (tenant.OfferedServiceKeys is { Length: > 0 } keys)
        {
            var filtered = ServiceCatalog.FilterKeysForBusinessType(toType, keys);
            tenant.OfferedServiceKeys = filtered.Count == 0 ? null : filtered.ToArray();
            tenant.VehicleKinds = filtered.Count == 0
                ? BusinessTypes.DefaultVehicleKinds(toType)
                : ServiceCatalog.VehicleKindsFor(filtered);
        }
        else
            tenant.VehicleKinds = BusinessTypes.DefaultVehicleKinds(toType);

        tenantContext?.Set(tenant.Id);
        await OnboardingEndpoints.SoftDeleteSamplesAsync(db, actorUserId, clock, ct);
        await NotifyOwnersAsync(db, tenant.Id, from, toType, clock.UtcNow, ct);
        audit.Record(auditType, tenant.Id, actorUserId, auditDetail ?? $"{from}→{toType}");
    }

    private static async Task NotifyOwnersAsync(ArteDbContext db, Guid tenantId, string from, string to,
        DateTimeOffset now, CancellationToken ct)
    {
        var fromTitle = BusinessTypes.TitlesFa.GetValueOrDefault(from, from);
        var toTitle = BusinessTypes.TitlesFa.GetValueOrDefault(to, to);
        var owners = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(m => m.TenantId == tenantId && m.IsActive && !m.IsSupport && m.Role == Roles.Owner)
            .Select(m => m.Id)
            .ToListAsync(ct);
        if (owners.Count == 0) return;

        var n = new Notification
        {
            TenantId = tenantId,
            Type = NotificationTypes.BusinessTypeChanged,
            Title = "نوع کسب‌وکار تغییر کرد",
            Body = $"از «{fromTitle}» به «{toTitle}» تغییر کرد.",
            CreatedAt = now,
        };
        db.Notifications.Add(n);
        foreach (var id in owners)
            db.NotificationRecipients.Add(new NotificationRecipient
            {
                NotificationId = n.Id,
                TenantId = tenantId,
                MembershipId = id,
            });
    }
}
