using Arte.Api.Licensing;
using Arte.Api.Options;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.Extensions.Options;

namespace Arte.Api.Sms.SmartX;

/// <summary>
/// Sends through SmartX's direct-send. Per message: pick the text (the branch's approved one or the system's),
/// fill the tags, keep to Arte's sending hours, count the parts, take them from the right balance, send, and give
/// the parts back if SmartX did not accept the message. «Accepted» means SmartX took it, not that a phone got it.
/// </summary>
public sealed class SmartXSmsProvider(
    SmartXSmsClient client,
    SmsWalletService wallet,
    SmsTemplateService templates,
    SmsOutboundQueueService queue,
    ArteDbContext db,
    IClock clock,
    IOptions<SmartXSmsOptions> options,
    ILogger<SmartXSmsProvider> logger) : ISmsProvider
{
    public const string NotApproved = SmsSendErrors.NotApproved;
    public const string OutsideHours = SmsSendErrors.OutsideHours;
    public const string SendFailed = "smartx_not_accepted";
    public const string SkippedNoCredit = SmsSendErrors.SkippedNoCredit;
    public const string QueuedNoCredit = SmsSendErrors.QueuedNoCredit;
    public const string SkippedLicense = SmsSendErrors.SkippedLicense;
    public const string OtpNotViaSmartX = "otp_not_via_smartx";

    private static readonly TimeSpan Tehran = TimeSpan.FromHours(3.5);   // Iran has no DST since 2022.

    public string Name => "smartx";

    public Task<SmsSendResult> SendTemplateAsync(string mobile, string messageKey, IReadOnlyDictionary<string, string> tokens, CancellationToken ct) =>
        SendAsync(new SmsRequest(mobile, messageKey, tokens), ct);

    public async Task<SmsSendResult> SendAsync(SmsRequest request, CancellationToken ct)
    {
        var o = options.Value;
        if (request.MessageKey == MessageKeys.AuthOtp) return new SmsSendResult(false, null, OtpNotViaSmartX);

        // Trial case cap: no SMS for this branch until a paid/gift licence.
        if (request.TenantId is { } licenseTenant)
        {
            var access = await LicenseService.AccessAsync(db, licenseTenant, clock.UtcNow, ct);
            if (!access.CanSendSms) return new SmsSendResult(false, null, SkippedLicense);
        }

        // 1) The text. Digest may pass a finished body in Extra["_body"].
        string body;
        if (request.Extra?.TryGetValue("_body", out var rawBody) == true && !string.IsNullOrWhiteSpace(rawBody))
        {
            body = rawBody.Trim();
        }
        else
        {
            var text = request.MessageKey == MessageKeys.SignupWelcome
                ? await Arte.Api.Platform.PlatformSmsTextService.ResolveAsync(db, request.MessageKey, ct)
                : SmsTemplates.DefaultFor(request.MessageKey);
            if (request.TenantId is { } tid)
            {
                var approved = await templates.ApprovedTextAsync(tid, request.MessageKey, ct);
                if (approved is not null) text = approved;
                else if (o.RequireApprovedTemplate) return new SmsSendResult(false, null, NotApproved);
            }
            if (text.Length == 0) return new SmsSendResult(false, null, "unknown_message_key");
            body = SmsTags.Fill(text, SmsTemplateService.Values(request.MessageKey, request.Tokens, request.Extra, o.LinkBase)).Trim();
        }

        // 2) Arte's own window; the login code goes out at any hour.
        if (!InSendingHours(clock.UtcNow, o.SendFromHour, o.SendUntilHour))
            return new SmsSendResult(false, null, OutsideHours, 0, Name, body);

        // 3) Parts from the branch (+ central). Soft-skip when the branch cannot pay so the shop action still works.
        var parts = SmsParts.Count(body);
        var (reservation, error) = await wallet.ReserveAsync(request.TenantId, parts, request.MessageKey, ct);
        if (reservation is null)
        {
            if (error == SmsWalletService.InsufficientCredit)
            {
                if (request.EnqueueIfNoCredit && request.TenantId is not null && request.MessageKey != MessageKeys.AuthOtp)
                {
                    await queue.EnqueueAsync(request, ct);
                    return new SmsSendResult(false, null, QueuedNoCredit, 0, Name, body);
                }
                return new SmsSendResult(false, null, SkippedNoCredit, 0, Name, body);
            }
            return new SmsSendResult(false, null, error, 0, Name, body);
        }

        // 4) Send. Any failure hands the parts back.
        try
        {
            // recipientId is set inside SmartXSmsClient from the mobile (national long > 0).
            var result = await client.SendAsync(
                [new SmsRecipient(0, request.Mobile, body)],
                null,
                ct);
            if (result.AllAccepted && result.Batches.Count == 1)
                return new SmsSendResult(true, result.Batches[0].BatchId.ToString("N"), null, parts, Name, body, reservation.LedgerEntryId);

            await wallet.RefundAsync(reservation);
            logger.LogWarning("SmartX did not accept {MessageKey}: {Reason}", request.MessageKey,
                result.Batches.FirstOrDefault()?.Error ?? (result.Invalid.Count > 0 ? "invalid mobile or empty text" : "unknown"));
            return new SmsSendResult(false, null, SendFailed, 0, Name, body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await wallet.RefundAsync(reservation);
            logger.LogError(ex, "SmartX send of {MessageKey} failed", request.MessageKey);
            return new SmsSendResult(false, null, SendFailed, 0, Name, body);
        }
        catch (OperationCanceledException)
        {
            await wallet.RefundAsync(reservation);
            throw;
        }
    }

    public static bool InSendingHours(DateTimeOffset utc, int fromHour, int untilHour)
    {
        var hour = utc.ToOffset(Tehran).Hour;
        return hour >= fromHour && hour < untilHour;
    }
}
