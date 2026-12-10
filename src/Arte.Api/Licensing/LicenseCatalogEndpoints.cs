using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

/// <summary>Platform-admin CRUD for licence products and packages (doc 49 §3).</summary>
public static class LicenseCatalogEndpoints
{
    public sealed record ProductInput(string? Code, string? NameFa, long? MonthlyPriceRials, bool? IsActive, int? SortOrder);
    public sealed record PackageInput(
        string? Name, int? Months, long? FinalPriceRials, bool? ShowOnSite, bool? IsActiveForPurchase,
        int? SortOrder, Guid[]? ProductIds);

    public static void MapLicenseCatalog(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();

        admin.MapGet("/license-products", async (ArteDbContext db, CancellationToken ct) =>
            Results.Ok(await db.LicenseProducts.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.Code)
                .Select(p => new { p.Id, p.Code, p.NameFa, p.MonthlyPriceRials, p.IsActive, p.SortOrder, p.UpdatedAt })
                .ToListAsync(ct)));

        admin.MapPost("/license-products", async (ProductInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var errors = ValidateProduct(req, creating: true);
            if (errors is not null) return errors;
            var code = req.Code!.Trim();
            if (await db.LicenseProducts.AnyAsync(p => p.Code == code, ct))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["این کد قبلاً ثبت شده است."] });
            var now = clock.UtcNow;
            var row = new LicenseProduct
            {
                Code = code, NameFa = req.NameFa!.Trim(), MonthlyPriceRials = req.MonthlyPriceRials!.Value,
                IsActive = req.IsActive ?? true, SortOrder = req.SortOrder ?? 0, CreatedAt = now, UpdatedAt = now,
            };
            db.LicenseProducts.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/admin/license-products/{row.Id}", new { row.Id, row.Code, row.NameFa, row.MonthlyPriceRials, row.IsActive, row.SortOrder });
        });

        admin.MapPatch("/license-products/{id:guid}", async (Guid id, ProductInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var row = await db.LicenseProducts.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (row is null) return Results.NotFound();
            // Code is immutable after create (packages and history key off it).
            var errors = ValidateProduct(req, creating: false);
            if (errors is not null) return errors;
            if (req.NameFa is not null) row.NameFa = req.NameFa.Trim();
            if (req.MonthlyPriceRials is { } price) row.MonthlyPriceRials = price;
            if (req.IsActive is { } active) row.IsActive = active;
            if (req.SortOrder is { } order) row.SortOrder = order;
            row.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { row.Id, row.Code, row.NameFa, row.MonthlyPriceRials, row.IsActive, row.SortOrder });
        });

        admin.MapGet("/license-packages", async (ArteDbContext db, CancellationToken ct) =>
        {
            var rows = await db.LicensePackages.AsNoTracking()
                .Include(p => p.Products).ThenInclude(pp => pp.Product)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Months).ToListAsync(ct);
            return Results.Ok(rows.Select(PackageView));
        });

        admin.MapPost("/license-packages", async (PackageInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var built = await BuildPackageAsync(req, db, creating: true, existing: null, ct);
            if (built.Error is not null) return built.Error;
            var now = clock.UtcNow;
            var pkg = built.Package!;
            pkg.CreatedAt = now;
            pkg.UpdatedAt = now;
            db.LicensePackages.Add(pkg);
            await db.SaveChangesAsync(ct);
            var saved = await db.LicensePackages.AsNoTracking().Include(p => p.Products).ThenInclude(pp => pp.Product)
                .SingleAsync(p => p.Id == pkg.Id, ct);
            return Results.Created($"/api/v1/admin/license-packages/{pkg.Id}", PackageView(saved));
        });

        admin.MapPatch("/license-packages/{id:guid}", async (Guid id, PackageInput req, ArteDbContext db, IClock clock, CancellationToken ct) =>
        {
            var pkg = await db.LicensePackages.Include(p => p.Products).SingleOrDefaultAsync(p => p.Id == id, ct);
            if (pkg is null) return Results.NotFound();
            var built = await BuildPackageAsync(req, db, creating: false, existing: pkg, ct);
            if (built.Error is not null) return built.Error;
            pkg.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            var saved = await db.LicensePackages.AsNoTracking().Include(p => p.Products).ThenInclude(pp => pp.Product)
                .SingleAsync(p => p.Id == pkg.Id, ct);
            return Results.Ok(PackageView(saved));
        });
    }

    private static object PackageView(LicensePackage p) => new
    {
        p.Id, p.Name, p.Months, p.ListPriceRials, p.FinalPriceRials,
        DiscountPercent = LicensePricing.DiscountPercent(p.ListPriceRials, p.FinalPriceRials),
        p.ShowOnSite, p.IsActiveForPurchase, p.SortOrder, p.ProductKey, p.UpdatedAt,
        Products = p.Products.OrderBy(x => x.Product!.SortOrder).Select(x => new
        {
            x.ProductId, x.Product!.Code, x.Product.NameFa, x.Product.MonthlyPriceRials,
        }),
    };

    private static IResult? ValidateProduct(ProductInput req, bool creating)
    {
        var errors = new Dictionary<string, string[]>();
        if (creating || req.Code is not null)
        {
            var code = req.Code?.Trim() ?? "";
            if (!LicenseFeatureCodes.All.Contains(code))
                errors["code"] = ["کد باید یکی از core یا media_survey باشد."];
        }
        if ((creating || req.NameFa is not null) && (string.IsNullOrWhiteSpace(req.NameFa) || req.NameFa.Trim().Length > 80))
            errors["nameFa"] = ["نام محصول لازم است (حداکثر ۸۰ حرف)."];
        if ((creating || req.MonthlyPriceRials is not null) && req.MonthlyPriceRials is not (>= 0 and <= 100_000_000_000))
            errors["monthlyPriceRials"] = ["قیمت ماهانه نامعتبر است."];
        return errors.Count > 0 ? Results.ValidationProblem(errors) : null;
    }

    private static async Task<(IResult? Error, LicensePackage? Package)> BuildPackageAsync(
        PackageInput req, ArteDbContext db, bool creating, LicensePackage? existing, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = creating ? req.Name?.Trim() : req.Name?.Trim() ?? existing!.Name;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) errors["name"] = ["نام پکیج لازم است (حداکثر ۸۰ حرف)."];

        var months = creating ? req.Months : req.Months ?? existing!.Months;
        if (months is null || !LicensePricing.AllowedMonths.Contains(months.Value))
            errors["months"] = ["مدت باید ۱، ۳، ۶، ۹ یا ۱۲ ماه باشد."];

        var final = creating ? req.FinalPriceRials : req.FinalPriceRials ?? existing!.FinalPriceRials;
        if (final is not (>= 0 and <= 100_000_000_000)) errors["finalPriceRials"] = ["قیمت نهایی نامعتبر است."];

        Guid[] productIds;
        if (req.ProductIds is { Length: > 0 }) productIds = req.ProductIds.Distinct().ToArray();
        else if (!creating) productIds = existing!.Products.Select(p => p.ProductId).ToArray();
        else productIds = [];
        if (productIds.Length == 0) errors["productIds"] = ["حداقل یک محصول انتخاب کنید."];

        if (errors.Count > 0) return (Results.ValidationProblem(errors), null);

        var products = await db.LicenseProducts.Where(p => productIds.Contains(p.Id) && p.IsActive).ToListAsync(ct);
        if (products.Count != productIds.Length)
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["یکی از محصولات پیدا نشد یا غیرفعال است."] }), null);
        if (products.All(p => p.Code != LicenseFeatureCodes.Core))
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["productIds"] = ["هر پکیج باید محصول پایه (core) داشته باشد."] }), null);

        var key = LicensePricing.ProductKeyOf(products.Select(p => p.Code));
        var list = LicensePricing.ListPriceRials(products.Select(p => p.MonthlyPriceRials), months!.Value);
        if (final > list)
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["finalPriceRials"] = ["قیمت نهایی نباید از قیمت اصلی بیشتر باشد."] }), null);

        var activeForPurchase = creating ? req.IsActiveForPurchase ?? true : req.IsActiveForPurchase ?? existing!.IsActiveForPurchase;
        if (activeForPurchase)
        {
            var clash = await db.LicensePackages.AnyAsync(p =>
                p.IsActiveForPurchase && p.ProductKey == key && p.Months == months
                && (existing == null || p.Id != existing.Id), ct);
            if (clash)
                return (Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["productIds"] = ["برای این ترکیب محصول و مدت، پکیج فعال دیگری برای خرید وجود دارد."],
                }), null);
        }

        if (creating)
        {
            var pkg = new LicensePackage
            {
                Name = name!, Months = months.Value, ListPriceRials = list, FinalPriceRials = final!.Value,
                ShowOnSite = req.ShowOnSite ?? false, IsActiveForPurchase = activeForPurchase,
                SortOrder = req.SortOrder ?? months.Value * 10, ProductKey = key,
            };
            foreach (var p in products)
                pkg.Products.Add(new LicensePackageProduct { ProductId = p.Id });
            return (null, pkg);
        }

        existing!.Name = name!;
        existing.Months = months.Value;
        existing.ListPriceRials = list;
        existing.FinalPriceRials = final!.Value;
        if (req.ShowOnSite is { } site) existing.ShowOnSite = site;
        existing.IsActiveForPurchase = activeForPurchase;
        if (req.SortOrder is { } sort) existing.SortOrder = sort;
        existing.ProductKey = key;
        if (req.ProductIds is { Length: > 0 })
        {
            db.LicensePackageProducts.RemoveRange(existing.Products);
            existing.Products.Clear();
            foreach (var p in products)
                existing.Products.Add(new LicensePackageProduct { PackageId = existing.Id, ProductId = p.Id });
        }
        return (null, existing);
    }
}
