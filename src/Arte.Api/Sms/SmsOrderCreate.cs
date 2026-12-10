using System.Security.Cryptography;
using Arte.Api.Cases;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

public sealed record PackageOrderCreated(
    Guid OrderId,
    Guid ChargeRequestId,
    long BaseAmountRial,
    long TaxRial,
    long TotalRial,
    long Parts,
    long SalePricePerPartRial,
    DateTimeOffset CreatedAt);

/// <summary>Shared package-based SMS credit order creation (shop orders + charge-request alias).</summary>
public static class SmsOrderCreate
{
    public static string ChargesRoot(IConfiguration config, IHostEnvironment env) =>
        Path.GetFullPath(Path.Combine(AttachmentEndpoints.Root(config, env), "sms-charges"));

    public static async Task<(IResult? Error, PackageOrderCreated? Value)> TryCreatePackageAsync(
        IFormCollection form,
        Guid tenantId,
        Guid userId,
        ArteDbContext db,
        SmsWalletService wallet,
        IClock clock,
        IConfiguration config,
        IHostEnvironment env,
        Audit audit,
        CancellationToken ct)
    {
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0)
            return (Results.Problem(statusCode: 400, title: "عکس رسید ارسال نشده است."), null);
        if (file.Length > AttachmentEndpoints.MaxBytes)
            return (Results.Problem(statusCode: 400, title: "حجم عکس حداکثر ۶ مگابایت است."), null);

        var packageCode = form["packageCode"].ToString().Trim();
        if (string.IsNullOrEmpty(packageCode))
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["packageCode"] = ["بسته‌ی شارژ را انتخاب کنید."] }), null);

        var qtyRaw = OnlyDigits(form["quantity"].ToString());
        var quantity = string.IsNullOrEmpty(qtyRaw) ? 1 : int.TryParse(qtyRaw, out var q) ? q : 0;
        if (quantity is < 1 or > 20)
            return (Results.ValidationProblem(new Dictionary<string, string[]> { ["quantity"] = ["تعداد باید بین ۱ تا ۲۰ باشد."] }), null);

        var note = form["note"].ToString().Trim();
        if (note.Length > 300) note = note[..300];

        var catalog = await SmsCatalogService.ReadAsync(db, ct);
        var package = catalog.Packages.FirstOrDefault(p =>
            p.IsActive && string.Equals(p.Code, packageCode, StringComparison.OrdinalIgnoreCase));
        if (package is null)
            return (Results.Problem(statusCode: 400, title: "بسته‌ی انتخاب‌شده فعال نیست یا وجود ندارد."), null);

        var status = await wallet.StatusAsync(ct);
        var packageAmountRial = (long)package.AmountToman * 10;
        var (baseAmountRial, taxRial, totalRial, parts) = SmsOrderAmounts.ForPackage(
            packageAmountRial, quantity, catalog.TaxRateBp, status.SalePricePerPartRial);
        if (parts < 1)
            return (Results.Problem(statusCode: 400,
                title: $"با این بسته حداقل یک پارت (حدود {status.SalePricePerPartRial / 10:N0} تومان) لازم است."), null);

        var pending = await db.SmsOrders.CountAsync(x =>
            x.TenantId == tenantId && x.Status == SmsOrderStatuses.Pending, ct);
        if (pending >= SmsChargeEndpoints.MaxPendingPerTenant)
            return (Results.Problem(statusCode: 429, title: "چند درخواست در انتظار بررسی دارید؛ تا تأیید یا رد آن‌ها صبر کنید."), null);

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        if (AttachmentEndpoints.Sniff(bytes) is not { } kind)
            return (Results.Problem(statusCode: 400, title: "فقط عکس JPG، PNG یا WebP قابل بارگذاری است."), null);

        var receiptHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var duplicateReceipt = await db.SmsOrderPayments.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .AnyAsync(p => p.ReceiptSha256 == receiptHash && p.Status == SmsOrderPaymentStatuses.Succeeded, ct);
        if (duplicateReceipt)
            return (Results.Problem(statusCode: 409, title: "این رسید قبلاً برای شارژ دیگری تأیید شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "duplicate_receipt" }), null);

        var chargeId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        var paymentId = Guid.CreateVersion7();
        var relative = Path.Combine(tenantId.ToString("N"), $"{chargeId:N}.{kind.Ext}");
        var full = Path.Combine(ChargesRoot(config, env), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, bytes, ct);

        var now = clock.UtcNow;
        var storagePath = relative.Replace('\\', '/');
        db.SmsChargeRequests.Add(new SmsChargeRequest
        {
            Id = chargeId,
            TenantId = tenantId,
            AmountRial = totalRial,
            Parts = parts,
            SalePricePerPartRial = status.SalePricePerPartRial,
            Status = SmsChargeRequestStates.Pending,
            StoragePath = storagePath,
            ContentType = kind.Type,
            SizeBytes = bytes.Length,
            Note = note.Length == 0 ? null : note,
            RequestedBy = userId,
            CreatedAt = now,
        });
        db.SmsOrders.Add(new SmsOrder
        {
            Id = orderId,
            TenantId = tenantId,
            PackageCode = package.Code,
            Quantity = quantity,
            BaseAmountRial = baseAmountRial,
            TaxRateBp = catalog.TaxRateBp,
            TaxRial = taxRial,
            TotalRial = totalRial,
            UnitPriceRial = status.SalePricePerPartRial,
            Parts = parts,
            Status = SmsOrderStatuses.Pending,
            CreatedBy = userId,
            CreatedAt = now,
            Note = note.Length == 0 ? null : note,
            ChargeRequestId = chargeId,
        });
        db.SmsOrderPayments.Add(new SmsOrderPayment
        {
            Id = paymentId,
            OrderId = orderId,
            TenantId = tenantId,
            Method = SmsOrderPaymentMethods.ManualReceipt,
            Status = SmsOrderPaymentStatuses.Pending,
            AmountRial = totalRial,
            StoragePath = storagePath,
            ContentType = kind.Type,
            SizeBytes = bytes.Length,
            ReceiptSha256 = receiptHash,
            CreatedAt = now,
        });
        audit.Record("sms.charge_requested", tenantId, userId, $"{parts} parts / {totalRial} rial package {package.Code}");
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("ReceiptSha256", StringComparison.OrdinalIgnoreCase) == true
                                         || ex.InnerException?.Message.Contains("IX_SmsOrderPayments_ReceiptSha256", StringComparison.OrdinalIgnoreCase) == true)
        {
            return (Results.Problem(statusCode: 409, title: "این رسید قبلاً برای شارژ دیگری تأیید شده است.",
                extensions: new Dictionary<string, object?> { ["code"] = "duplicate_receipt" }), null);
        }

        return (null, new PackageOrderCreated(orderId, chargeId, baseAmountRial, taxRial, totalRial, parts, status.SalePricePerPartRial, now));
    }

    private static string OnlyDigits(string s)
    {
        Span<char> buf = stackalloc char[s.Length];
        var n = 0;
        foreach (var ch in s)
        {
            var c = ch is >= '۰' and <= '۹' ? (char)('0' + (ch - '۰'))
                : ch is >= '٠' and <= '٩' ? (char)('0' + (ch - '٠')) : ch;
            if (c is >= '0' and <= '9') buf[n++] = c;
        }
        return new string(buf[..n]);
    }
}