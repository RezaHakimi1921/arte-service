using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Identity;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>
/// Send-log reads: platform admin sees every tenant (doc 47 phase 2);
/// the branch sees only its own shop messages (doc 47 phase 6 — no OTP).
/// <see cref="SmsSendLog"/> is not tenant-filtered; every query names TenantId.
/// </summary>
public static class SmsSendLogEndpoints
{
    public const int DefaultTake = 50;
    public const int MaxTake = 100;

    public static void MapSmsSendLogs(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/v1/admin/sms/send-logs").RequirePlatformAdmin();
        admin.MapGet("", AdminListAsync);

        app.MapGet("/api/v1/sms/send-logs", ShopListAsync).RequirePermission(Permissions.ReportsView);
    }

    private static Task<IResult> AdminListAsync(
        Guid? tenantId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? messageKey,
        string? status,
        string? mobile,
        int? skip,
        int? take,
        ArteDbContext db,
        CancellationToken ct) =>
        ListAsync(tenantId, from, to, messageKey, status, mobile, skip, take, shopOnly: false, db, ct);

    private static Task<IResult> ShopListAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? messageKey,
        string? status,
        string? mobile,
        int? skip,
        int? take,
        RequestUser me,
        ArteDbContext db,
        CancellationToken ct) =>
        ListAsync(me.RequiredMembership.TenantId, from, to, messageKey, status, mobile, skip, take, shopOnly: true, db, ct);

    private static async Task<IResult> ListAsync(
        Guid? tenantId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? messageKey,
        string? status,
        string? mobile,
        int? skip,
        int? take,
        bool shopOnly,
        ArteDbContext db,
        CancellationToken ct)
    {
        var pageSkip = Math.Max(0, skip ?? 0);
        var pageTake = Math.Clamp(take ?? DefaultTake, 1, MaxTake);

        var q = db.SmsSendLogs.AsNoTracking().AsQueryable();
        if (tenantId is { } tid) q = q.Where(x => x.TenantId == tid);
        // Branch panel: never OTP (Arte-paid, may leak codes) and never other tenants.
        if (shopOnly)
        {
            if (tenantId is null) return Results.Problem(statusCode: 403, title: "دسترسی لازم را ندارید.");
            q = q.Where(x => x.MessageKey != MessageKeys.AuthOtp);
            if (!string.IsNullOrWhiteSpace(messageKey) && messageKey.Trim() == MessageKeys.AuthOtp)
                return Results.Ok(new { Skip = pageSkip, Take = pageTake, HasMore = false, Items = Array.Empty<object>() });
        }
        if (from is { } f) q = q.Where(x => x.CreatedAt >= f);
        if (to is { } t) q = q.Where(x => x.CreatedAt <= t);
        if (!string.IsNullOrWhiteSpace(messageKey)) q = q.Where(x => x.MessageKey == messageKey.Trim());
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(mobile))
        {
            var digits = DigitsOnly(mobile);
            if (digits.Length > 0)
            {
                // OTP rows store a masked mobile (09xx***xxxx). Match the real number, the mask form,
                // or digits with '*' stripped so partial / pasted-mask searches still hit.
                if (Mobile.TryNormalize(digits, out var normalized))
                {
                    var masked = LoggingSmsProvider.MaskMobile(normalized);
                    q = q.Where(x => x.Mobile == normalized || x.Mobile == masked
                        || x.Mobile.Replace("*", "").Contains(digits));
                }
                else
                {
                    q = q.Where(x => x.Mobile.Replace("*", "").Contains(digits) || x.Mobile.Contains(digits));
                }
            }
        }

        var rows = await q
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip(pageSkip)
            .Take(pageTake + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > pageTake;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        var tenantIds = rows.Where(x => x.TenantId is not null).Select(x => x.TenantId!.Value).Distinct().ToList();
        var caseIds = rows.Where(x => x.CaseId is not null).Select(x => x.CaseId!.Value).Distinct().ToList();

        var tenantNames = tenantIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Tenants.AsNoTracking()
                .Where(t => tenantIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name, ct);

        var caseNumbers = caseIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(c => caseIds.Contains(c.Id) && c.DeletedAt == null)
                .ToDictionaryAsync(c => c.Id, c => c.Number, ct);

        return Results.Ok(new
        {
            Skip = pageSkip,
            Take = pageTake,
            HasMore = hasMore,
            Items = rows.Select(x => new
            {
                x.Id,
                x.TenantId,
                TenantName = x.TenantId is { } id && tenantNames.TryGetValue(id, out var name) ? name : null,
                x.CaseId,
                CaseNumber = x.CaseId is { } cid && caseNumbers.TryGetValue(cid, out var n) ? n : (long?)null,
                x.MessageKey,
                MessageTitle = MessageTitle(x.MessageKey),
                x.Mobile,
                x.Status,
                StatusTitle = StatusTitle(x.Status),
                x.Error,
                ErrorText = PersianError(x.Error),
                x.Parts,
                x.Provider,
                x.ProviderMessageId,
                x.BodyText,
                x.LedgerEntryId,
                x.OutboundMessageId,
                x.CreatedAt,
            }),
        });
    }

    public static string MessageTitle(string key) =>
        key == MessageKeys.AuthOtp ? "کد ورود"
        : SmsTemplates.Find(key)?.Title ?? key;

    public static string StatusTitle(string status) => status switch
    {
        SmsSendLogStatuses.Sent => "ارسال‌شده",
        SmsSendLogStatuses.Queued => "در صف",
        SmsSendLogStatuses.Skipped => "رد شده (بدون ارسال)",
        SmsSendLogStatuses.Failed => "ناموفق",
        _ => status,
    };

    public static string? PersianError(string? code) => code switch
    {
        null or "" => null,
        SmsSendErrors.OutsideHours => "پیامک فقط از ساعت ۸ تا ۲۳ فرستاده می‌شود.",
        SmsSendErrors.NotApproved => "متن این پیامک هنوز توسط مدیریت آرته تأیید نشده است.",
        SmsSendErrors.SkippedNoCredit => "شارژ پیامک شعبه کافی نبود.",
        SmsSendErrors.QueuedNoCredit => "اعتبار کافی نبود؛ پیام در صف ماند.",
        SmsSendErrors.SkippedLicense => "به‌خاطر اتمام پرونده‌های رایگان، پیامک فرستاده نشد.",
        SmsSendErrors.SendFailed => "سرویس‌دهنده پیام را نپذیرفت.",
        SmsSendErrors.QueueCancelled => "از صف پیامک حذف شد.",
        "unknown_message_key" => "نوع پیامک ناشناخته است.",
        "otp_not_via_smartx" => "کد ورود از مسیر اسمارت ارسال نمی‌شود.",
        _ => code,
    };

    private static string DigitsOnly(string input)
    {
        Span<char> buf = stackalloc char[input.Length];
        var n = 0;
        foreach (var ch in input)
        {
            var c = ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                _ => ch,
            };
            if (c is >= '0' and <= '9') buf[n++] = c;
        }
        return new string(buf[..n]);
    }
}
