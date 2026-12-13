using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>Hard-deletes branch-cancelled SMS queue rows after retention (default 7 days).</summary>
public sealed class SmsOutboundCancelledPurge(
    IServiceScopeFactory scopes,
    IClock clock,
    IConfiguration config,
    ILogger<SmsOutboundCancelledPurge> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    public const int DefaultDays = 7;

    public static TimeSpan Retention(IConfiguration config) =>
        TimeSpan.FromDays(config.GetValue("Sms:CancelledRetentionDays", DefaultDays));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "SMS cancelled purge failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Removes cancelled rows older than retention. Returns how many were deleted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct, DateTimeOffset? at = null)
    {
        var cutoff = (at ?? clock.UtcNow) - Retention(config);
        var total = 0;
        while (true)
        {
            var batch = await PurgeBatchAsync(cutoff, ct);
            total += batch;
            if (batch == 0) break;
        }
        if (total > 0) logger.LogInformation("Purged {Count} cancelled SMS queue rows older than {Cutoff:O}", total, cutoff);
        return total;
    }

    private async Task<int> PurgeBatchAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        List<(Guid Id, Guid TenantId)> rows;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            rows = (await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(x => x.Status == SmsOutboundStatuses.Cancelled && x.CancelledAt != null && x.CancelledAt < cutoff)
                .OrderBy(x => x.CancelledAt)
                .Take(50)
                .Select(x => new { x.Id, x.TenantId })
                .ToListAsync(ct)).Select(x => (x.Id, x.TenantId)).ToList();
        }

        var removed = 0;
        foreach (var (id, tenantId) in rows)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                var row = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                    .SingleOrDefaultAsync(x => x.Id == id && x.Status == SmsOutboundStatuses.Cancelled, ct);
                if (row is null) continue;
                db.SmsOutboundMessages.Remove(row);
                await db.SaveChangesAsync(ct);
                removed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Removing cancelled SMS {MessageId} failed", id);
            }
        }
        return removed;
    }
}