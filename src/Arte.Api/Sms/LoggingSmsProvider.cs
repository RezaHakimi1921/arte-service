using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;

namespace Arte.Api.Sms;

/// <summary>
/// Wraps the real provider and writes one <see cref="SmsSendLog"/> row per attempt. The log is best effort and
/// uses its own scope, so a failure to write it never changes the result of the send.
/// The login code is logged too (its parts are already spent from the central balance by OtpService), but its
/// text is stored without the code and its mobile is masked.
/// </summary>
public sealed class LoggingSmsProvider(
    ISmsProvider inner,
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<LoggingSmsProvider> logger) : ISmsProvider
{
    public string Name => inner.Name;

    public Task<SmsSendResult> SendTemplateAsync(string mobile, string messageKey,
        IReadOnlyDictionary<string, string> tokens, CancellationToken ct) =>
        SendAsync(new SmsRequest(mobile, messageKey, tokens), ct);

    public async Task<SmsSendResult> SendAsync(SmsRequest request, CancellationToken ct)
    {
        var result = await inner.SendAsync(request, ct);
        await LogAsync(request, result);
        return result;
    }

    internal static string StatusOf(SmsSendResult r) =>
        r.Accepted ? SmsSendLogStatuses.Sent
        : r.Error == SmsSendErrors.QueuedNoCredit ? SmsSendLogStatuses.Queued
        : r.Error is SmsSendErrors.SkippedNoCredit or SmsSendErrors.OutsideHours or SmsSendErrors.NotApproved
            or SmsSendErrors.SkippedLicense or "unknown_message_key" ? SmsSendLogStatuses.Skipped
        : SmsSendLogStatuses.Failed;

    internal static string MaskMobile(string mobile) =>
        mobile.Length == 11 ? $"{mobile[..4]}***{mobile[7..]}" : new string('*', Math.Min(mobile.Length, 11));

    private async Task LogAsync(SmsRequest request, SmsSendResult result)
    {
        try
        {
            // A retry from the durable queue that did not go out leaves its state on the queue row, not a new log row.
            if (request.OutboundMessageId is not null && !result.Accepted) return;

            var isOtp = request.MessageKey == MessageKeys.AuthOtp;
            var mobile = request.Mobile;
            var body = result.Body;
            var parts = result.Parts;
            if (isOtp)
            {
                var code = request.Tokens.GetValueOrDefault("code") ?? "";
                var template = SmsTemplates.OtpDefault;
                body = SmsTags.Fill(template, new Dictionary<string, string> { [SmsTags.Code] = new string('*', Math.Max(code.Length, 1)) });
                var real = SmsTags.Fill(template, new Dictionary<string, string> { [SmsTags.Code] = code });
                parts = result.Accepted ? Math.Max(1, SmsParts.Count(real)) : 0;
                mobile = MaskMobile(mobile);
            }
            if (body is { Length: > SmsSendLog.MaxBody }) body = body[..SmsSendLog.MaxBody];

            var error = string.IsNullOrWhiteSpace(result.Error) ? null : result.Error.Trim();
            if (error is { Length: > 80 }) error = error[..80];

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            db.SmsSendLogs.Add(new SmsSendLog
            {
                TenantId = request.TenantId,
                CaseId = request.CaseId,
                MessageKey = request.MessageKey,
                Mobile = mobile,
                Status = StatusOf(result),
                Error = error,
                Parts = parts,
                Provider = result.Provider ?? inner.Name,
                ProviderMessageId = result.ProviderMessageId is { Length: > 80 } id ? id[..80] : result.ProviderMessageId,
                BodyText = body,
                LedgerEntryId = result.LedgerEntryId,
                OutboundMessageId = request.OutboundMessageId,
                IdempotencyKey = request.IdempotencyKey is { Length: > 120 } k ? k[..120] : request.IdempotencyKey,
                CreatedAt = clock.UtcNow,
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "SMS send log for {MessageKey} could not be written", request.MessageKey);
        }
    }
}
