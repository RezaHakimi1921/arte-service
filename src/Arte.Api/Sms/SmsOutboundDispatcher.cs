using System.Text.Json;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>Sends queued shop SMS after credit returns. Never handles OTP.</summary>
public sealed class SmsOutboundDispatcher(
    IServiceScopeFactory scopes,
    ILogger<SmsOutboundDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "SMS outbound dispatcher run failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        List<Guid> claimed;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
            claimed = (await queue.ClaimDueAsync(20, ct)).ToList();
        }

        var sent = 0;
        foreach (var id in claimed)
        {
            try
            {
                if (await SendOneAsync(id, ct)) sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Outbound SMS {Id} failed", id);
            }
        }
        return sent;
    }

    private async Task<bool> SendOneAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var queue = sp.GetRequiredService<SmsOutboundQueueService>();
        var sms = sp.GetRequiredService<ISmsProvider>();

        var row = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .SingleOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct);
        if (row is null || row.Status != SmsOutboundStatuses.Sending || row.CancelledAt is not null)
            return false;

        sp.GetRequiredService<TenantContext>().Set(row.TenantId);
        var tokens = JsonSerializer.Deserialize<Dictionary<string, string>>(row.TokensJson, Json)
                     ?? new Dictionary<string, string>();
        Dictionary<string, string>? extra = row.ExtraJson is null
            ? null
            : JsonSerializer.Deserialize<Dictionary<string, string>>(row.ExtraJson, Json);

        var request = new SmsRequest(row.Mobile, row.MessageKey, tokens, row.TenantId, extra,
            row.CaseId, row.IdempotencyKey, EnqueueIfNoCredit: false, OutboundMessageId: row.Id);
        var result = await sms.SendAsync(request, ct);
        if (result.Accepted)
        {
            await queue.MarkSentAsync(id, result.ProviderMessageId, ct);
            await queue.PatchCaseSmsTimelineAfterSentAsync(id, ct);
            return true;
        }

        await queue.MarkRetryOrFailAsync(id, result.Error, ct);
        return false;
    }
}
