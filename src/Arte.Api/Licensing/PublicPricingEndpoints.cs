using Arte.Api.Platform;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

/// <summary>Anonymous pricing for the marketing site and shared comparison admin (doc 49 §7).</summary>
public static class PublicPricingEndpoints
{
    public sealed record ComparisonInput(string? Title, string? FreeValue, string? CoreValue, string? FullValue, bool? IsActive, int? SortOrder);

    public static void MapPublicPricing(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/public/pricing", async (ArteDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var packages = await db.LicensePackages.AsNoTracking()
                .Where(p => p.IsActiveForPurchase && p.ShowOnSite)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Months)
                .ToListAsync(ct);
            var comparison = await db.LicenseComparisonRows.AsNoTracking()
                .Where(r => r.IsActive)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Title)
                .Select(r => new { r.Id, r.Title, r.SortOrder, r.FreeValue, r.CoreValue, r.FullValue })
                .ToListAsync(ct);
            return Results.Ok(new
            {
                SupportPhone = PlatformSettingsService.ShownPhone(await PlatformSettingsService.EnsureAsync(db, config, ct), config),
                Packages = packages.Select(PackagePublic),
                Comparison = comparison,
            });
        }).AllowAnonymous().RequireRateLimiting("session");

        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();

        admin.MapGet("/license-comparison", async (ArteDbContext db, CancellationToken ct) =>
            Results.Ok(await db.LicenseComparisonRows.AsNoTracking()
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Title)
                .Select(r => new { r.Id, r.Title, r.SortOrder, r.IsActive, r.FreeValue, r.CoreValue, r.FullValue, r.UpdatedAt })
                .ToListAsync(ct)));

        admin.MapPost("/license-comparison", async (ComparisonInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            if (Validate(req, creating: true) is { } problem) return problem;
            var now = clock.UtcNow;
            var row = new LicenseComparisonRow
            {
                Title = req.Title!.Trim(), FreeValue = req.FreeValue!.Trim(), CoreValue = req.CoreValue!.Trim(),
                FullValue = req.FullValue!.Trim(), IsActive = req.IsActive ?? true,
                SortOrder = req.SortOrder ?? await db.LicenseComparisonRows.CountAsync(ct),
                CreatedAt = now, UpdatedAt = now,
            };
            db.LicenseComparisonRows.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/license-comparison/{row.Id}",
                new { row.Id, row.Title, row.SortOrder, row.IsActive, row.FreeValue, row.CoreValue, row.FullValue });
        });

        admin.MapPatch("/license-comparison/{id:guid}", async (Guid id, ComparisonInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var row = await db.LicenseComparisonRows.SingleOrDefaultAsync(r => r.Id == id, ct);
            if (row is null) return Results.NotFound();
            if (Validate(req, creating: false) is { } problem) return problem;
            if (req.Title is not null) row.Title = req.Title.Trim();
            if (req.FreeValue is not null) row.FreeValue = req.FreeValue.Trim();
            if (req.CoreValue is not null) row.CoreValue = req.CoreValue.Trim();
            if (req.FullValue is not null) row.FullValue = req.FullValue.Trim();
            if (req.IsActive is { } active) row.IsActive = active;
            if (req.SortOrder is { } order) row.SortOrder = order;
            row.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id, row.Title, row.SortOrder, row.IsActive, row.FreeValue, row.CoreValue, row.FullValue });
        });
    }

    internal static object PackagePublic(LicensePackage p) => new
    {
        p.Id, p.Name, p.Months, p.ProductKey, p.ListPriceRials, p.FinalPriceRials,
        DiscountPercent = LicensePricing.DiscountPercent(p.ListPriceRials, p.FinalPriceRials),
        FreeMonths = LicensePricing.FreeMonthsEquivalent(p.ListPriceRials, p.FinalPriceRials, p.Months),
    };

    private static IResult? Validate(ComparisonInput req, bool creating)
    {
        var errors = new Dictionary<string, string[]>();
        if ((creating || req.Title is not null) && (string.IsNullOrWhiteSpace(req.Title) || req.Title.Trim().Length > 80))
            errors["title"] = ["عنوان لازم است (حداکثر ۸۰ حرف)."];
        foreach (var (key, value) in new[] { ("freeValue", req.FreeValue), ("coreValue", req.CoreValue), ("fullValue", req.FullValue) })
        {
            if (creating || value is not null)
            {
                if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 40)
                    errors[key] = ["مقدار لازم است (حداکثر ۴۰ حرف)."];
            }
        }
        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }
}
