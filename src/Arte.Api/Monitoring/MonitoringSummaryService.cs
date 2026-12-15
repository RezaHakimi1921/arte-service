using Arte.Api.Onboarding;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Monitoring;

public sealed class MonitoringSummaryService(ArteDbContext db, IClock clock, IConfiguration config, IHostEnvironment env)
{
    public const int ContractVersion = 1;
    public const string ProductId = "arte-service";
    public const string ProductName = "Arte Service";
    public const string Calendar = "jalali";
    public const string Timezone = "Asia/Tehran";
    public const string JalaliMtdDefinition = "jalali_month_to_date_tehran";

    public async Task<MonitoringSummaryResponse> BuildAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var monthStart = Jalali.CurrentMonthStartUtc(now);
        var generatedAt = now.ToOffset(Jalali.TehranOffset);

        var usersTotal = await db.Users.AsNoTracking()
            .CountAsync(u => u.Mobile != OnboardingEndpoints.SampleMobile, ct);

        var newUsersMtd = await db.Users.AsNoTracking()
            .CountAsync(u => u.Mobile != OnboardingEndpoints.SampleMobile
                             && u.CreatedAt >= monthStart && u.CreatedAt < now, ct);

        // Doc 58 §8.1: shops marked ExcludeFromStats (legacy + admin-made) stay out of platform counts.
        var branchesTotal = await db.Tenants.AsNoTracking()
            .CountAsync(t => t.IsActive && !t.ExcludeFromStats, ct);

        var smsChargeToman = await SumSmsChargeTomanAsync(monthStart, now, ct);
        var (packageCount, packageAmountToman) = await SumPaidLicensesAsync(monthStart, now, ct);

        var metrics = new List<MonitoringMetric>
        {
            Metric("users_total", "تعداد کاربران", usersTotal, "count", "point_in_time",
                "users_excluding_open_mode_mobile", generatedAt),
            Metric("new_users_mtd", "کاربر جدید ماه جاری", newUsersMtd, "count", "month_to_date",
                JalaliMtdDefinition, generatedAt),
            Metric("branches_total", "تعداد شعبه", branchesTotal, "count", "point_in_time",
                "active_tenants_in_stats", generatedAt),
            Metric("sms_charge_toman", "شارژ تومانی پیامک", smsChargeToman, "money", "month_to_date",
                "sms_wallet_topup_base_toman_from_approved_orders", generatedAt, currency: "IRT"),
            Metric("package_purchases_count", "تعداد خرید بسته", packageCount, "count", "month_to_date",
                "paid_license_grants_mtd", generatedAt),
            Metric("package_purchases_amount_toman", "مبلغ خرید بسته", packageAmountToman, "money", "month_to_date",
                "paid_license_grants_amount_toman_mtd", generatedAt, currency: "IRT"),
        };

        var degraded = metrics.Any(m => m.Value is null);
        var health = degraded
            ? new MonitoringHealth("degraded", "یک یا چند متریک در دسترس نیست")
            : new MonitoringHealth("ok", null);

        return new MonitoringSummaryResponse(
            ContractVersion,
            ProductId,
            ProductName,
            ResolveEnvironment(),
            Calendar,
            generatedAt,
            Timezone,
            health,
            metrics);
    }

    private string ResolveEnvironment()
    {
        var configured = config["Monitoring:Environment"]?.Trim();
        if (!string.IsNullOrEmpty(configured))
            return configured;
        return env.EnvironmentName.ToLowerInvariant() switch
        {
            "production" => "production",
            "staging" => "staging",
            _ => env.EnvironmentName.ToLowerInvariant(),
        };
    }

    private async Task<long> SumSmsChargeTomanAsync(DateTimeOffset monthStart, DateTimeOffset now, CancellationToken ct)
    {
        var inStats = db.Tenants.AsNoTracking().Where(t => !t.ExcludeFromStats).Select(t => t.Id);

        var orderRials = await db.SmsOrders
            .IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(o => o.Status == SmsOrderStatuses.Approved)
            .Where(o => inStats.Contains(o.TenantId))
            .Where(o => (o.ReviewedAt ?? o.CreatedAt) >= monthStart && (o.ReviewedAt ?? o.CreatedAt) < now)
            .SumAsync(o => (long?)o.BaseAmountRial, ct) ?? 0;

        var linkedChargeIds = db.SmsOrders
            .IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(o => o.ChargeRequestId != null)
            .Select(o => o.ChargeRequestId!.Value);

        var legacyRials = await db.SmsChargeRequests
            .IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .AsNoTracking()
            .Where(c => c.Status == SmsChargeRequestStates.Approved)
            .Where(c => inStats.Contains(c.TenantId))
            .Where(c => !linkedChargeIds.Contains(c.Id))
            .Where(c => (c.ReviewedAt ?? c.CreatedAt) >= monthStart && (c.ReviewedAt ?? c.CreatedAt) < now)
            .SumAsync(c => (long?)c.AmountRial, ct) ?? 0;

        return RialsToToman(orderRials + legacyRials);
    }

    private async Task<(long Count, long AmountToman)> SumPaidLicensesAsync(
        DateTimeOffset monthStart, DateTimeOffset now, CancellationToken ct)
    {
        // License is not ITenantOwned; soft-delete filter still applies.
        var inStats = db.Tenants.AsNoTracking().Where(t => !t.ExcludeFromStats).Select(t => t.Id);
        var rows = await db.Licenses.AsNoTracking()
            .Where(l => l.Kind == LicenseKinds.Paid)
            .Where(l => inStats.Contains(l.TenantId))
            .Where(l => l.CreatedAt >= monthStart && l.CreatedAt < now)
            .Select(l => l.PriceRials)
            .ToListAsync(ct);

        return (rows.Count, RialsToToman(rows.Sum()));
    }

    public static long RialsToToman(long rials) => rials / 10;

    private static MonitoringMetric Metric(
        string id, string label, long? value, string unit, string period, string definition,
        DateTimeOffset updatedAt, string? currency = null, string? state = null) =>
        new(id, label, value, unit, period, definition, value is null ? null : updatedAt, currency, state);
}
