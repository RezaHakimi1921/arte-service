using System.Security.Cryptography;
using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Arte.Core.Platform;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Licensing;

public static class LicenseOrderEndpoints
{
    public sealed record ReviewInput(string? Reason);
    public sealed record RemoveFeatureInput(string? Feature, string? Reason);
    public sealed record BillingInput(string? SupportPhone, string? BankCardNumber, string? BankCardHolderName, bool? SignupAlertEnabled, string[]? SignupAlertMobiles, int? SignupDigestMinutes);

    public static void MapLicenseOrders(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/license/payment-info", PaymentInfoAsync).RequirePermission(Arte.Core.Identity.Permissions.SettingsManage);
        app.MapGet("/api/v1/license/addon-quote", AddonQuoteAsync).RequirePermission(Arte.Core.Identity.Permissions.SettingsManage);
        app.MapGet("/api/v1/license/orders", ListMineAsync).RequirePermission(Arte.Core.Identity.Permissions.SettingsManage);
        app.MapPost("/api/v1/license/orders", CreateAsync).RequirePermission(Arte.Core.Identity.Permissions.SettingsManage);
        app.MapGet("/api/v1/license/orders/{id:guid}/receipt", DownloadMineAsync).RequirePermission(Arte.Core.Identity.Permissions.SettingsManage);

        var admin = app.MapGroup("/api/v1/admin").RequirePlatformAdmin();
        admin.MapGet("/license-orders", ListAdminAsync);
        admin.MapGet("/license-orders/{id:guid}/receipt", DownloadAdminAsync);
        admin.MapPost("/license-orders/{id:guid}/approve", ApproveAsync);
        admin.MapPost("/license-orders/{id:guid}/reject", RejectAsync);
        admin.MapPost("/license-orders/{id:guid}/cancel", CancelAsync);
        admin.MapPost("/licenses/{id:guid}/features/remove", RemoveFeatureAsync);
        admin.MapGet("/billing-settings", GetBillingAsync);
        admin.MapPut("/billing-settings", PutBillingAsync);
    }

    public static string OrdersRoot(IConfiguration config, IHostEnvironment env) =>
        Path.GetFullPath(Path.Combine(AttachmentEndpoints.Root(config, env), "license-orders"));

    private static async Task<IResult> PaymentInfoAsync(ArteDbContext db, IConfiguration config, CancellationToken ct)
    {
        var row = await PlatformSettingsRead.RowAsync(db, ct);
        return Results.Ok(new
        {
            CardNumber = row.BankCardNumber,
            CardHolderName = row.BankCardHolderName,
            SupportPhone = PlatformSettingsRead.PublicPhone(row, config),
        });
    }

    private static async Task<IResult> AddonQuoteAsync(RequestUser me, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var now = clock.UtcNow;
        var quote = await QuoteAddonAsync(db, tid, now, ct);
        if (quote is null) return Results.Ok(new { Available = false });
        var priced = await FestivalService.PriceAsync(db, tid, now, [LicenseFeatureCodes.MediaSurvey], quote.FinalPriceRials, ct);
        return Results.Ok(new
        {
            Available = true,
            quote.ListPriceRials,
            FinalPriceRials = priced.FinalPriceRials,
            quote.DiscountRials,
            priced.PreFestivalPriceRials,
            FestivalDiscountPercent = priced.Percent,
            Periods = quote.Slices.Count,
            Features = new[] { LicenseFeatureCodes.MediaSurvey },
        });
    }

    private static async Task<IResult> ListMineAsync(RequestUser me, ArteDbContext db, CancellationToken ct)
    {
        var tid = me.RequiredMembership.TenantId;
        var rows = await db.LicenseOrders.AsNoTracking().Where(o => o.TenantId == tid)
            .OrderByDescending(o => o.CreatedAt).Take(30)
            .Select(o => new
            {
                o.Id, o.Kind, o.PackageName, o.Features, o.Months, o.ListPriceRials, o.DiscountRials, o.FinalPriceRials,
                o.PreFestivalPriceRials, o.FestivalDiscountPercent, o.FestivalDiscountRials,
                o.Status, o.CreatedAt, o.ReviewedAt, o.RejectReason,
            }).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> CreateAsync(HttpRequest request, RequestUser me, ArteDbContext db, IClock clock,
        IConfiguration config, IHostEnvironment env, Audit audit, CancellationToken ct)
    {
        if (!request.HasFormContentType) return Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است.");
        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است.");
        if (file.Length > AttachmentEndpoints.MaxBytes) return Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است.");

        var kind = form["kind"].ToString().Trim();
        if (!LicenseOrderKinds.All.Contains(kind))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["نوع سفارش نامعتبر است."] });

        var note = form["note"].ToString().Trim();
        if (note.Length > 300) note = note[..300];
        var tid = me.RequiredMembership.TenantId;
        var now = clock.UtcNow;

        if (await db.LicenseOrders.AnyAsync(o => o.TenantId == tid && o.Status == LicenseOrderStatuses.Pending, ct))
            return Results.Problem(statusCode: 409, title: "یک سفارش در انتظار بررسی دارید.",
                extensions: new Dictionary<string, object?> { ["code"] = "pending_exists" });

        Guid? packageId = null;
        string packageName;
        string[] features;
        int months;
        long list;
        long final;
        long discount;
        string? affected = null;

        if (kind == LicenseOrderKinds.Purchase)
        {
            if (!Guid.TryParse(form["packageId"].ToString(), out var pid))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["packageId"] = ["پکیج را انتخاب کنید."] });
            var package = await db.LicensePackages.AsNoTracking().Include(p => p.Products).ThenInclude(p => p.Product)
                .SingleOrDefaultAsync(p => p.Id == pid && p.IsActiveForPurchase, ct);
            if (package is null) return Results.Problem(statusCode: 400, title: "پکیج پیدا نشد یا برای خرید فعال نیست.");
            packageId = package.Id;
            packageName = package.Name;
            features = LicenseService.FeaturesForGrant(package.Products.Select(p => p.Product?.Code ?? ""), hasPackage: true);
            months = package.Months;
            list = package.ListPriceRials;
            final = package.FinalPriceRials;
            discount = Math.Max(0, list - final);
        }
        else
        {
            var quote = await QuoteAddonAsync(db, tid, now, ct);
            if (quote is null)
                return Results.Problem(statusCode: 400, title: "افزونه‌ای برای دورهٔ فعلی قابل افزودن نیست. اشتراک را از پکیج بخرید.");
            packageName = "افزونه رسانه و نظرسنجی";
            features = [LicenseFeatureCodes.MediaSurvey];
            months = 0;
            list = quote.ListPriceRials;
            final = quote.FinalPriceRials;
            discount = quote.DiscountRials;
            affected = string.Join(',', quote.Slices.Select(s => s.LicenseId.ToString("N")));
        }

        var festival = await FestivalService.PriceAsync(db, tid, now, features, final, ct);
        var preFestival = festival.PreFestivalPriceRials;
        var festivalPercent = festival.Percent;
        var festivalCut = festival.FestivalDiscountRials;
        final = festival.FinalPriceRials;
        if (kind != LicenseOrderKinds.Purchase && preFestival < 1)
            return Results.Problem(statusCode: 400, title: "مبلغ افزونه محاسبه نشد.");

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (AttachmentEndpoints.Sniff(bytes) is not { } sniffed)
            return Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP قابل بارگذاری است.");

        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var duplicate = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .AnyAsync(o => o.ReceiptSha256 == hash && (o.Status == LicenseOrderStatuses.Pending || o.Status == LicenseOrderStatuses.Approved), ct);
        if (duplicate)
            return Results.Problem(statusCode: 409, title: "این رسید قبلاً برای سفارش دیگری ثبت شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "duplicate_receipt" });

        var id = Guid.CreateVersion7();
        var relative = Path.Combine(tid.ToString("N"), $"{id:N}.{sniffed.Ext}");
        var full = Path.Combine(OrdersRoot(config, env), relative);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, bytes, ct);
        }
        catch (IOException)
        {
            return Results.Problem(statusCode: 500, title: "ذخیرهٔ عکس رسید انجام نشد. دوباره تلاش کنید.");
        }

        db.LicenseOrders.Add(new LicenseOrder
        {
            Id = id, TenantId = tid, Kind = kind, PackageId = packageId, PackageName = packageName,
            Features = features, Months = months, ListPriceRials = list, DiscountRials = discount, FinalPriceRials = final,
            PreFestivalPriceRials = preFestival, FestivalDiscountPercent = festivalPercent, FestivalDiscountRials = festivalCut,
            Status = LicenseOrderStatuses.Pending, ReceiptPath = relative.Replace('\\', '/'), ContentType = sniffed.Type,
            SizeBytes = bytes.Length, ReceiptSha256 = hash, AffectedLicenseIds = affected,
            CreatedBy = me.RequiredUserId, CreatedAt = now,
        });
        audit.Record("license.order_submitted", tid, me.RequiredUserId, note.Length == 0 ? $"{kind} {packageName} {final}" : $"{kind} {packageName} {final} {note}");
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            try { File.Delete(full); } catch { /* best-effort cleanup */ }
            return Results.Problem(statusCode: 409, title: "این سفارش را نمی‌توان ثبت کرد. یک سفارش در انتظار دارید یا رسید تکراری است.",
                extensions: new Dictionary<string, object?> { ["code"] = "conflict" });
        }
        return Results.Created($"/api/v1/license/orders/{id}", new
        {
            Id = id, Status = LicenseOrderStatuses.Pending, FinalPriceRials = final,
            PreFestivalPriceRials = preFestival, FestivalDiscountPercent = festivalPercent,
        });
    }

    private static async Task<IResult> DownloadMineAsync(Guid id, RequestUser me, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var order = await db.LicenseOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && o.TenantId == me.RequiredMembership.TenantId, ct);
        if (order?.ReceiptPath is null) return Results.NotFound();
        return ReceiptFile(order, config, env);
    }

    private static async Task<IResult> ListAdminAsync(string? status, ArteDbContext db, CancellationToken ct)
    {
        var q = db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status.Trim());
        var rows = await q.OrderByDescending(o => o.CreatedAt).Take(200)
            .Select(o => new
            {
                o.Id, o.TenantId, Shop = db.Tenants.Where(t => t.Id == o.TenantId).Select(t => t.Name).FirstOrDefault(),
                o.Kind, o.PackageName, o.Features, o.Months, o.FinalPriceRials, o.Status, o.CreatedAt, o.RejectReason,
            }).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static async Task<IResult> DownloadAdminAsync(Guid id, ArteDbContext db, IConfiguration config, IHostEnvironment env, CancellationToken ct)
    {
        var order = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == id, ct);
        if (order?.ReceiptPath is null) return Results.NotFound();
        return ReceiptFile(order, config, env);
    }

    private static async Task<IResult> ApproveAsync(Guid id, RequestUser me, ArteDbContext db, IClock clock, Audit audit, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var adminId = me.RequiredUserId;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == id && o.Status == LicenseOrderStatuses.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, LicenseOrderStatuses.Approved)
                .SetProperty(o => o.ReviewedBy, adminId)
                .SetProperty(o => o.ReviewedAt, now), ct);
        if (claimed == 0)
        {
            var exists = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AnyAsync(o => o.Id == id, ct);
            return exists
                ? Results.Problem(statusCode: 409, title: "این سفارش قبلاً بررسی شده است.", extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" })
                : Results.NotFound();
        }

        var order = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking().SingleAsync(o => o.Id == id, ct);
        Guid? licenseId = null;
        if (order.Kind == LicenseOrderKinds.AddonUpgrade)
        {
            var ids = ParseIds(order.AffectedLicenseIds);
            var rows = await db.Licenses.Where(l => ids.Contains(l.Id) && l.TenantId == order.TenantId).ToListAsync(ct);
            foreach (var lic in rows)
            {
                var merged = LicenseService.FeaturesForGrant(lic.Features.Concat(order.Features), hasPackage: true);
                lic.Features = merged;
            }
            licenseId = rows.FirstOrDefault()?.Id;
            audit.Record("admin.license_addon_applied", order.TenantId, adminId, string.Join(',', order.Features));
        }
        else
        {
            var latest = await LicenseService.LatestPaidOrGiftAsync(db, order.TenantId, ct);
            var start = LicensePolicy.NextStart(latest?.EndsAt, now);
            var months = order.Months < 1 ? 1 : order.Months;
            var license = new License
            {
                TenantId = order.TenantId, Kind = LicenseKinds.Paid, PackageId = order.PackageId,
                PlanName = order.PackageName, Features = order.Features,
                StartsAt = start, EndsAt = start.AddMonths(months),
                PriceRials = order.FinalPriceRials, Note = "خرید با رسید",
                CreatedBy = adminId, CreatedAt = now,
            };
            db.Licenses.Add(license);
            licenseId = license.Id;
            audit.Record("admin.license_order_approved", order.TenantId, adminId, $"{order.PackageName} → {license.EndsAt:yyyy-MM-dd}");
        }

        await db.SaveChangesAsync(ct);
        if (licenseId is { } lid)
        {
            await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(o => o.Id == id)
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.LicenseId, lid), ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { Id = id, Status = LicenseOrderStatuses.Approved, LicenseId = licenseId });
    }

    private static async Task<IResult> RejectAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock, Audit audit, CancellationToken ct)
    {
        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is < 2 or > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل رد لازم است (۲ تا ۵۰۰ حرف)."] });
        return await DecideAsync(id, LicenseOrderStatuses.Rejected, reason, me, db, clock, audit, "admin.license_order_rejected", ct);
    }

    private static async Task<IResult> CancelAsync(Guid id, ReviewInput req, RequestUser me, ArteDbContext db, IClock clock, Audit audit, CancellationToken ct)
    {
        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is < 2 or > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل لغو لازم است (۲ تا ۵۰۰ حرف)."] });

        var order = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .SingleOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return Results.NotFound();
        if (order.Status is LicenseOrderStatuses.Rejected or LicenseOrderStatuses.Cancelled)
            return Results.Problem(statusCode: 409, title: "این سفارش بسته شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });

        var now = clock.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (order.Status == LicenseOrderStatuses.Approved)
        {
            if (order.Kind == LicenseOrderKinds.Purchase && order.LicenseId is { } lid)
            {
                var lic = await db.Licenses.SingleOrDefaultAsync(l => l.Id == lid, ct);
                if (lic is not null) { lic.DeletedAt = now; lic.DeletedBy = me.RequiredUserId; }
            }
            else if (order.Kind == LicenseOrderKinds.AddonUpgrade)
            {
                var ids = ParseIds(order.AffectedLicenseIds);
                var rows = await db.Licenses.Where(l => ids.Contains(l.Id)).ToListAsync(ct);
                foreach (var lic in rows)
                    lic.Features = lic.Features.Where(f => !order.Features.Contains(f) || f == LicenseFeatureCodes.Core).ToArray();
            }
        }

        var n = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == id && (o.Status == LicenseOrderStatuses.Pending || o.Status == LicenseOrderStatuses.Approved))
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, LicenseOrderStatuses.Cancelled)
                .SetProperty(o => o.RejectReason, reason)
                .SetProperty(o => o.ReviewedBy, me.RequiredUserId)
                .SetProperty(o => o.ReviewedAt, now), ct);
        if (n == 0)
            return Results.Problem(statusCode: 409, title: "این سفارش بسته شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
        audit.Record("admin.license_order_cancelled", order.TenantId, me.RequiredUserId, reason);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { Id = id, Status = LicenseOrderStatuses.Cancelled });
    }

    private static async Task<IResult> RemoveFeatureAsync(Guid id, RemoveFeatureInput req, RequestUser me, ArteDbContext db, Audit audit, CancellationToken ct)
    {
        var feature = req.Feature?.Trim() ?? "";
        var reason = req.Reason?.Trim() ?? "";
        if (feature != LicenseFeatureCodes.MediaSurvey)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["feature"] = ["فقط افزونهٔ رسانه و نظرسنجی را می‌شود برداشت."] });
        if (reason.Length is < 2 or > 500)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["دلیل لازم است."] });
        var lic = await db.Licenses.SingleOrDefaultAsync(l => l.Id == id, ct);
        if (lic is null) return Results.NotFound();
        lic.Features = lic.Features.Where(f => f != feature).ToArray();
        audit.Record("admin.license_feature_removed", lic.TenantId, me.RequiredUserId, $"{feature}: {reason}");
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetBillingAsync(ArteDbContext db, IConfiguration config, CancellationToken ct)
    {
        var row = await PlatformSettingsRead.RowAsync(db, ct);
        return Results.Ok(new
        {
            row.SupportPhone,
            row.BankCardNumber,
            row.BankCardHolderName,
            row.SignupAlertEnabled,
            row.SignupAlertMobiles,
            row.SignupDigestMinutes,
            FallbackSupportPhone = config["Platform:SupportPhone"],
        });
    }

    private static async Task<IResult> PutBillingAsync(BillingInput req, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var phone = req.SupportPhone?.Trim() ?? "";
        if (phone.Length > 20) errors["supportPhone"] = ["شمارهٔ پشتیبانی حداکثر ۲۰ حرف."];
        var card = new string((req.BankCardNumber ?? "").Where(char.IsDigit).ToArray());
        if (card.Length is not (0 or 16)) errors["bankCardNumber"] = ["شماره کارت ۱۶ رقم است."];
        var holder = req.BankCardHolderName?.Trim() ?? "";
        if (holder.Length > 80) errors["bankCardHolderName"] = ["نام صاحب کارت حداکثر ۸۰ حرف."];
        var mobiles = new List<string>();
        foreach (var raw in req.SignupAlertMobiles ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Mobile.TryNormalize(raw, out var mobile)) { errors["signupAlertMobiles"] = ["شمارهٔ گیرنده معتبر نیست."]; break; }
            if (!mobiles.Contains(mobile)) mobiles.Add(mobile);
        }
        if (mobiles.Count > 8) errors["signupAlertMobiles"] = ["حداکثر ۸ گیرنده."];
        if (req.SignupDigestMinutes is { } dig && dig is < 5 or > 240)
            errors["signupDigestMinutes"] = ["فاصلهٔ خلاصهٔ ثبت‌نام باید بین ۵ تا ۲۴۰ دقیقه باشد."];
        if (errors.Count > 0) return Results.ValidationProblem(errors);

        var row = await PlatformSettingsRead.RowAsync(db, ct);
        if (req.SupportPhone is not null) row.SupportPhone = phone;
        if (req.BankCardNumber is not null) row.BankCardNumber = card;
        if (req.BankCardHolderName is not null) row.BankCardHolderName = holder;
        if (req.SignupAlertEnabled is { } on) row.SignupAlertEnabled = on;
        if (req.SignupAlertMobiles is not null) row.SignupAlertMobiles = mobiles.ToArray();
        if (req.SignupDigestMinutes is { } minutes) row.SignupDigestMinutes = minutes;
        row.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DecideAsync(Guid id, string status, string reason, RequestUser me, ArteDbContext db, IClock clock, Audit audit, string auditType, CancellationToken ct)
    {
        var order = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(o => o.Id == id).Select(o => new { o.TenantId, o.Status }).SingleOrDefaultAsync(ct);
        if (order is null) return Results.NotFound();
        var n = await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(o => o.Id == id && o.Status == LicenseOrderStatuses.Pending)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.Status, status)
                .SetProperty(o => o.RejectReason, reason)
                .SetProperty(o => o.ReviewedBy, me.RequiredUserId)
                .SetProperty(o => o.ReviewedAt, clock.UtcNow), ct);
        if (n == 0)
            return Results.Problem(statusCode: 409, title: "این سفارش قبلاً بررسی شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "already_reviewed" });
        audit.Record(auditType, order.TenantId, me.RequiredUserId, reason);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Id = id, Status = status });
    }

    private static IResult ReceiptFile(LicenseOrder order, IConfiguration config, IHostEnvironment env)
    {
        var root = OrdersRoot(config, env);
        var full = Path.GetFullPath(Path.Combine(root, order.ReceiptPath!.Replace('/', Path.DirectorySeparatorChar)));
        var rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return Results.NotFound();
        return Results.File(full, order.ContentType ?? "image/jpeg");
    }

    internal static async Task<LicenseAddonPricing.Quote?> QuoteAddonAsync(ArteDbContext db, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var licenses = await db.Licenses.AsNoTracking()
            .Where(l => l.TenantId == tenantId && (l.Kind == LicenseKinds.Paid || l.Kind == LicenseKinds.Gift) && l.EndsAt > now)
            .ToListAsync(ct);
        licenses = licenses.Where(l => !(l.Features ?? []).Contains(LicenseFeatureCodes.MediaSurvey)).ToList();
        if (licenses.Count == 0) return null;

        var packages = await db.LicensePackages.AsNoTracking().Where(p => p.IsActiveForPurchase)
            .Select(p => new { p.Id, p.Months, p.ProductKey, p.FinalPriceRials }).ToListAsync(ct);
        var prices = packages.GroupBy(p => (p.Months, p.ProductKey)).ToDictionary(g => g.Key, g => g.First().FinalPriceRials);
        var monthsByPackage = packages.ToDictionary(p => p.Id, p => p.Months);
        var addonMonthly = await db.LicenseProducts.AsNoTracking()
            .Where(p => p.Code == LicenseFeatureCodes.MediaSurvey).Select(p => p.MonthlyPriceRials).SingleAsync(ct);

        var periods = licenses.Select(l =>
        {
            int months;
            if (l.PackageId is { } pid && monthsByPackage.TryGetValue(pid, out var fromPackage)) months = fromPackage;
            else
            {
                var approx = (int)Math.Round((l.EndsAt - l.StartsAt).TotalDays / 30.0);
                months = LicensePricing.AllowedMonths.OrderBy(m => Math.Abs(m - approx)).First();
            }
            return (l, months);
        }).ToList();
        return LicenseAddonPricing.ForPeriods(periods, now, prices, addonMonthly);
    }

    private static List<Guid> ParseIds(string? csv)
    {
        var list = new List<Guid>();
        if (string.IsNullOrWhiteSpace(csv)) return list;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Guid.TryParse(part, out var id)) list.Add(id);
        return list;
    }
}

public static class PlatformSettingsRead
{
    public static async Task<PlatformSettings> RowAsync(ArteDbContext db, CancellationToken ct)
    {
        var row = await db.PlatformSettings.SingleOrDefaultAsync(x => x.Id == 1, ct);
        if (row is not null) return row;
        row = new PlatformSettings { Id = 1, UpdatedAt = DateTimeOffset.UtcNow };
        db.PlatformSettings.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    public static string? PublicPhone(PlatformSettings row, IConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(row.SupportPhone)) return row.SupportPhone.Trim();
        var fallback = config["Platform:SupportPhone"];
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
    }
}
