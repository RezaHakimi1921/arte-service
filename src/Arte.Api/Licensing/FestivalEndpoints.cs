using System.Text.RegularExpressions;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

public static partial class FestivalEndpoints
{
    public sealed record FestivalInput(
        bool? Enabled, int? Capacity, int? FreeMonths, int? DiscountPercent,
        int? DiscountMonths, bool? DiscountUnlimited, string[]? ExcludedProductCodes,
        string? CardTitle, string? CardBody);

    public sealed record ReleaseInput(string? Mobile);

    public static void MapFestival(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/public/festival", PublicAsync).AllowAnonymous().RequireRateLimiting("session");

        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();
        admin.MapGet("/festival", GetAsync);
        admin.MapPatch("/festival", PatchAsync);
        admin.MapPost("/festival/release", ReleaseAsync);
    }

    private static async Task<IResult> PublicAsync(ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var settings = await FestivalService.EnsureAsync(db, now, ct);
        var used = await FestivalService.SlotsUsedAsync(db, ct);
        return Results.Ok(PublicDto(settings, used));
    }

    private static async Task<IResult> GetAsync(ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var settings = await FestivalService.EnsureAsync(db, now, ct);
        var used = await FestivalService.SlotsUsedAsync(db, ct);
        return Results.Ok(AdminDto(settings, used));
    }

    private static async Task<IResult> PatchAsync(FestivalInput req, ArteDbContext db, IClock clock, Audit audit, RequestUser me, CancellationToken ct)
    {
        // Partial update (doc 65 bug 4): a field that is not sent keeps its stored value.
        var now = clock.UtcNow;
        var settings = await FestivalService.EnsureAsync(db, now, ct);
        var errors = new Dictionary<string, string[]>();
        var capacity = req.Capacity ?? settings.Capacity;
        var freeMonths = req.FreeMonths ?? settings.FreeMonths;
        var percent = req.DiscountPercent ?? settings.DiscountPercent;
        if (capacity is < 1 or > 100_000) errors["capacity"] = ["ظرفیت باید بین ۱ و ۱۰۰۰۰۰ باشد."];
        if (freeMonths is < 1 or > 60) errors["freeMonths"] = ["ماه‌های رایگان باید بین ۱ و ۶۰ باشد."];
        if (percent is < 0 or > 100) errors["discountPercent"] = ["درصد تخفیف باید بین ۰ و ۱۰۰ باشد."];
        int? months;
        if (req.DiscountUnlimited == true) months = null;
        else if (req.DiscountMonths is not null) months = req.DiscountMonths;
        else months = settings.DiscountMonths;
        var unlimited = months is null;
        if (!unlimited && months is < 1 or > 120) errors["discountMonths"] = ["مدت تخفیف باید بین ۱ و ۱۲۰ ماه باشد، یا نامحدود."];
        if (req.DiscountUnlimited == false && months is null) errors["discountMonths"] = ["مدت تخفیف باید بین ۱ و ۱۲۰ ماه باشد، یا نامحدود."];
        string[] excluded = settings.ExcludedProductCodes ?? [];
        if (req.ExcludedProductCodes is not null)
        {
            excluded = [];
            if (req.ExcludedProductCodes.Length > 30) errors["excludedProductCodes"] = ["حداکثر ۳۰ کد محصول."];
            else
            {
                var list = new List<string>();
                foreach (var raw in req.ExcludedProductCodes)
                {
                    var code = raw?.Trim().ToLowerInvariant() ?? "";
                    if (!ProductCode().IsMatch(code))
                    {
                        errors["excludedProductCodes"] = ["کد محصول فقط حرف کوچک انگلیسی، عدد و _ است."];
                        break;
                    }
                    if (!list.Contains(code)) list.Add(code);
                }
                excluded = list.ToArray();
            }
        }
        var title = req.CardTitle is null ? settings.CardTitle : Clip(req.CardTitle, 120);
        var body = req.CardBody is null ? settings.CardBody : Clip(req.CardBody, 400);
        if (req.CardTitle is not null && req.CardTitle.Trim().Length > 120) errors["cardTitle"] = ["عنوان کارت حداکثر ۱۲۰ حرف."];
        if (req.CardBody is not null && req.CardBody.Trim().Length > 400) errors["cardBody"] = ["متن کارت حداکثر ۴۰۰ حرف."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        settings.Enabled = req.Enabled ?? settings.Enabled;
        settings.Capacity = capacity;
        settings.FreeMonths = freeMonths;
        settings.DiscountPercent = percent;
        settings.DiscountMonths = months;
        settings.ExcludedProductCodes = excluded;
        settings.CardTitle = title;
        settings.CardBody = body;
        settings.UpdatedAt = now;
        audit.Record("admin.festival_updated", null, me.RequiredUserId,
            $"on={settings.Enabled} cap={settings.Capacity} months={settings.FreeMonths} off={settings.DiscountPercent}");
        await db.SaveChangesAsync(ct);
        var used = await FestivalService.SlotsUsedAsync(db, ct);
        return Results.Ok(AdminDto(settings, used));
    }

    private static async Task<IResult> ReleaseAsync(ReleaseInput req, ArteDbContext db, Audit audit, RequestUser me, CancellationToken ct)
    {
        if (!Mobile.TryNormalize(req.Mobile, out var mobile))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["mobile"] = ["شماره موبایل معتبر نیست."] });
        var released = await FestivalService.ReleaseMobileAsync(db, mobile, ct);
        if (released == 0)
            return Results.Problem(statusCode: 404, title: "سهمی برای این موبایل در جشنواره نیست.");
        audit.Record("admin.festival_released", null, me.RequiredUserId, Mobile.Mask(mobile));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Released = released });
    }

    private static object PublicDto(FestivalSettings settings, int used) => new
    {
        Active = settings.Enabled,
        settings.Capacity,
        Remaining = Math.Max(0, settings.Capacity - used),
        settings.FreeMonths,
        settings.DiscountPercent,
        settings.DiscountMonths,
        settings.CardTitle,
        settings.CardBody,
    };

    private static object AdminDto(FestivalSettings settings, int used) => new
    {
        settings.Enabled,
        settings.Capacity,
        Used = used,
        Remaining = Math.Max(0, settings.Capacity - used),
        settings.FreeMonths,
        settings.DiscountPercent,
        settings.DiscountMonths,
        DiscountUnlimited = settings.DiscountMonths is null,
        settings.ExcludedProductCodes,
        settings.CardTitle,
        settings.CardBody,
        settings.UpdatedAt,
    };

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= max ? t : t[..max];
    }

    [GeneratedRegex("^[a-z0-9_]{1,40}$")]
    private static partial Regex ProductCode();
}
