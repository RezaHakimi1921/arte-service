using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Platform;

public static class PlatformSettingsService
{
    public static async Task<PlatformSettings> EnsureAsync(ArteDbContext db, IConfiguration config, CancellationToken ct)
    {
        var row = await db.PlatformSettings.SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (row is not null) return row;
        row = new PlatformSettings
        {
            Id = 1,
            SupportPhone = NormalizePhone(config["Platform:SupportPhone"]) ?? "",
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.PlatformSettings.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    public static string? ShownPhone(PlatformSettings row, IConfiguration config) =>
        string.IsNullOrWhiteSpace(row.SupportPhone) ? config["Platform:SupportPhone"] : row.SupportPhone;

    /// <summary>Empty is allowed. A value must be an 09 mobile. Persian digits are accepted.</summary>
    public static string? NormalizePhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return Mobile.TryNormalize(raw, out var mobile) ? mobile : null;
    }

    public static bool TryMobiles(IEnumerable<string>? raw, out string[] mobiles, out string? error)
    {
        mobiles = [];
        error = null;
        if (raw is null) return true;
        var list = new List<string>();
        foreach (var item in raw)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            if (!Mobile.TryNormalize(item, out var mobile))
            {
                error = "شمارهٔ گیرنده باید موبایل ۱۱ رقمی باشد.";
                return false;
            }
            if (!list.Contains(mobile)) list.Add(mobile);
        }
        if (list.Count > 5)
        {
            error = "حداکثر ۵ شماره برای هشدار ثبت‌نام.";
            return false;
        }
        mobiles = list.ToArray();
        return true;
    }
}
