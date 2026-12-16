using System.Collections.Concurrent;
using Arte.Core.Common;
using Arte.Core.Messaging;

namespace Arte.Api.Sms;

/// <summary>Development stand-in: writes the message to the log instead of sending it.</summary>
public sealed class FakeSmsProvider(ILogger<FakeSmsProvider> logger) : ISmsProvider
{
    public string Name => "fake";

    /// <summary>Last message per mobile, read by tests.</summary>
    public ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Sent { get; } = new();

    /// <summary>Every message key sent per mobile, in order, read by tests.</summary>
    public ConcurrentDictionary<string, ConcurrentQueue<string>> Keys { get; } = new();

    /// <summary>Optional finished bodies (Extra["_body"]) per mobile, in order.</summary>
    public ConcurrentDictionary<string, ConcurrentQueue<string>> Bodies { get; } = new();

    public Task<SmsSendResult> SendTemplateAsync(string mobile, string messageKey,
        IReadOnlyDictionary<string, string> tokens, CancellationToken ct) =>
        SendAsync(new SmsRequest(mobile, messageKey, tokens), ct);

    public Task<SmsSendResult> SendAsync(SmsRequest request, CancellationToken ct)
    {
        Sent[request.Mobile] = request.Tokens;
        Keys.GetOrAdd(request.Mobile, _ => new ConcurrentQueue<string>()).Enqueue(request.MessageKey);
        string? body = null;
        if (request.Extra?.TryGetValue("_body", out var raw) == true && !string.IsNullOrWhiteSpace(raw))
        {
            body = raw.Trim();
            Bodies.GetOrAdd(request.Mobile, _ => new ConcurrentQueue<string>()).Enqueue(body);
        }
        logger.LogWarning("FAKE SMS {MessageKey} to {Mobile}: {Tokens}",
            request.MessageKey, Mobile.Mask(request.Mobile), string.Join(", ", request.Tokens.Select(t => $"{t.Key}={t.Value}")));
        return Task.FromResult(new SmsSendResult(true, Guid.NewGuid().ToString("N"), null, Body: body, Provider: Name));
    }
}
