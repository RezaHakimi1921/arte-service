using System.Text.Json;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

public sealed record SmsCatalogDto(int TaxRateBp, IReadOnlyList<SmsPackageDefinition> Packages);

public sealed record SmsCatalogPatch(int? TaxRateBp, List<SmsPackageDefinition>? Packages);

public static class SmsCatalogService
{
    // Case-insensitive read so camelCase API bodies and PascalCase DB seed both work.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task<SmsCatalogDto> ReadAsync(ArteDbContext db, CancellationToken ct)
    {
        var row = await db.SmsSettings.AsNoTracking().SingleAsync(x => x.Id == 1, ct);
        return new SmsCatalogDto(row.TaxRateBp, ParsePackages(row.PackagesJson));
    }

    public static IReadOnlyList<SmsPackageDefinition> ParsePackages(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return SmsPackageCatalog.DefaultPackages;
        try
        {
            var list = JsonSerializer.Deserialize<List<SmsPackageDefinition>>(json, JsonOptions);
            return list is { Count: > 0 } ? list.OrderBy(p => p.SortOrder).ToList() : SmsPackageCatalog.DefaultPackages;
        }
        catch (JsonException)
        {
            return SmsPackageCatalog.DefaultPackages;
        }
    }

    public static async Task<string?> SaveAsync(ArteDbContext db, IClock clock, SmsCatalogPatch patch, CancellationToken ct)
    {
        if (patch.TaxRateBp is { } tax && (tax < 0 || tax > 10_000))
            return "نرخ مالیات باید بین ۰ تا ۱۰۰٪ باشد.";
        if (patch.Packages is { } pkgs)
        {
            if (pkgs.Count == 0) return "حداقل یک بسته لازم است.";
            foreach (var p in pkgs)
            {
                if (string.IsNullOrWhiteSpace(p.Code) || p.Code.Length > 40) return "کد بسته نامعتبر است.";
                if (string.IsNullOrWhiteSpace(p.Title) || p.Title.Length > 80) return "عنوان بسته نامعتبر است.";
                if (p.AmountToman < 1 || p.AmountToman > 1_000_000_000) return "مبلغ بسته نامعتبر است.";
            }
            if (pkgs.Select(p => p.Code.Trim()).Distinct(StringComparer.Ordinal).Count() != pkgs.Count)
                return "کد بسته‌ها نباید تکراری باشد.";
        }

        var row = await db.SmsSettings.SingleAsync(x => x.Id == 1, ct);
        if (patch.TaxRateBp is { } t) row.TaxRateBp = t;
        if (patch.Packages is { } list)
        {
            var normalized = list.Select((p, i) => new SmsPackageDefinition(
                p.Code.Trim(),
                p.Title.Trim(),
                p.AmountToman,
                p.IsActive,
                p.SortOrder == 0 ? i + 1 : p.SortOrder)).OrderBy(p => p.SortOrder).ToList();
            row.PackagesJson = JsonSerializer.Serialize(normalized, JsonOptions);
        }
        row.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return null;
    }
}