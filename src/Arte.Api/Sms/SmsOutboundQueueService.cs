using System.Text.Json;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Sms;

/// <summary>Durable queue for shop SMS that could not spend wallet credit. OTP never enters this queue.</summary>
public sealed class SmsOutboundQueueService(
    ArteDbContext db,
    TenantContext tenant,
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<SmsOutboundQueueService> logger)
{
    public const int MaxAttempts = 8;
    public const int MaxCancelBatch = 50;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly int[] BackoffMinutes = [1, 2, 5, 15, 30, 60, 120, 240];

    public static TimeSpan BackoffForAttempt(int attemptsAfterFailure)
    {
        var i = Math.Clamp(attemptsAfterFailure - 1, 0, BackoffMinutes.Length - 1);
        return TimeSpan.FromMinutes(BackoffMinutes[i]);
    }

    public async Task<SmsOutboundMessage?> EnqueueAsync(SmsRequest request, CancellationToken ct)
    {
        if (request.TenantId is not { } tid) return null;
        if (request.MessageKey == MessageKeys.AuthOtp) return null;

        // A scope may already be bound to another tenant (tests / multi-tenant batch). Guard stays:
        // writes always happen under a DbContext whose CurrentTenantId equals the message tenant.
        if (tenant.TenantId is { } current && current != tid)
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>().EnqueueAsync(request, ct);
        }

        var key = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"{tid:N}:{request.MessageKey}:{request.Mobile}:{request.CaseId:N}"
            : request.IdempotencyKey.Trim();
        if (key.Length > 120) key = key[..120];

        var existing = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.TenantId == tid && x.IdempotencyKey == key && x.DeletedAt == null
                        && x.Status != SmsOutboundStatuses.Cancelled)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (existing is not null
            && existing.Status is SmsOutboundStatuses.Queued or SmsOutboundStatuses.Sending or SmsOutboundStatuses.Sent)
            return existing;

        if (tenant.TenantId is null) tenant.Set(tid);

        var now = clock.UtcNow;
        var row = new SmsOutboundMessage
        {
            TenantId = tid,
            CaseId = request.CaseId,
            MessageKey = request.MessageKey,
            Mobile = request.Mobile,
            TokensJson = JsonSerializer.Serialize(request.Tokens, Json),
            ExtraJson = request.Extra is null ? null : JsonSerializer.Serialize(request.Extra, Json),
            Status = SmsOutboundStatuses.Queued,
            Attempts = 0,
            NextAttemptAt = now,
            IdempotencyKey = key,
            CreatedAt = now,
            LastError = SmsSendErrors.QueuedNoCredit,
        };
        db.SmsOutboundMessages.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return row;
        }
        catch (DbUpdateException ex)
        {
            logger.LogInformation(ex, "SMS queue idempotency race for {Key}", key);
            db.Entry(row).State = EntityState.Detached;
            return await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(x => x.TenantId == tid && x.IdempotencyKey == key && x.DeletedAt == null)
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(ct);
        }
    }

    public async Task PulseTenantAsync(Guid tenantId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.TenantId == tenantId && x.DeletedAt == null && x.Status == SmsOutboundStatuses.Queued)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.NextAttemptAt, now), ct);
    }

    public async Task<IReadOnlyList<Guid>> ClaimDueAsync(int take, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var stale = now - TimeSpan.FromMinutes(10);
        var ids = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.DeletedAt == null && x.CancelledAt == null
                        && ((x.Status == SmsOutboundStatuses.Queued && x.NextAttemptAt <= now)
                            || (x.Status == SmsOutboundStatuses.Sending && x.NextAttemptAt < stale))
                        && x.Attempts < MaxAttempts)
            .OrderBy(x => x.CreatedAt)
            .Take(take)
            .Select(x => x.Id)
            .ToListAsync(ct);

        var claimed = new List<Guid>();
        foreach (var id in ids)
        {
            var n = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == id && x.DeletedAt == null && x.CancelledAt == null
                            && (x.Status == SmsOutboundStatuses.Queued
                                || (x.Status == SmsOutboundStatuses.Sending && x.NextAttemptAt < stale)))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsOutboundStatuses.Sending)
                    .SetProperty(x => x.NextAttemptAt, now), ct);
            if (n == 1) claimed.Add(id);
        }
        return claimed;
    }

    public async Task MarkSentAsync(Guid id, string? providerMessageId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.Id == id && x.Status == SmsOutboundStatuses.Sending && x.CancelledAt == null && x.DeletedAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsOutboundStatuses.Sent)
                .SetProperty(x => x.SentAt, now)
                .SetProperty(x => x.ProviderMessageId, providerMessageId)
                .SetProperty(x => x.LastError, (string?)null)
                .SetProperty(x => x.Attempts, x => x.Attempts + 1), ct);
    }

    public async Task MarkRetryOrFailAsync(Guid id, string? error, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var cut = CutError(error);

        // ExecuteUpdate avoids stale tracked entities (enqueue left Status=queued in the tracker while DB is sending).
        if (error is SmsSendErrors.SkippedNoCredit or SmsSendErrors.QueuedNoCredit or SmsWalletService.InsufficientCredit)
        {
            await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == id && x.Status == SmsOutboundStatuses.Sending && x.CancelledAt == null && x.DeletedAt == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsOutboundStatuses.Queued)
                    .SetProperty(x => x.LastError, cut)
                    .SetProperty(x => x.NextAttemptAt, now.AddYears(1)), ct);
            return;
        }

        var info = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.Id == id && x.DeletedAt == null && x.CancelledAt == null && x.Status == SmsOutboundStatuses.Sending)
            .Select(x => new { x.Attempts })
            .SingleOrDefaultAsync(ct);
        if (info is null) return;

        var attempts = info.Attempts + 1;
        var permanent = attempts >= MaxAttempts || error is SmsSendErrors.NotApproved or SmsSendErrors.SkippedLicense;
        if (permanent)
        {
            await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => x.Id == id && x.Status == SmsOutboundStatuses.Sending && x.DeletedAt == null)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsOutboundStatuses.Failed)
                    .SetProperty(x => x.Attempts, attempts)
                    .SetProperty(x => x.LastError, cut), ct);
            return;
        }

        var nextAt = now + BackoffForAttempt(attempts);
        await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => x.Id == id && x.Status == SmsOutboundStatuses.Sending && x.DeletedAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsOutboundStatuses.Queued)
                .SetProperty(x => x.Attempts, attempts)
                .SetProperty(x => x.LastError, cut)
                .SetProperty(x => x.NextAttemptAt, nextAt), ct);
    }

    public async Task<(IReadOnlyList<Guid> CancelledIds, int Skipped)> CancelAsync(IReadOnlyList<Guid> ids, Guid by, CancellationToken ct)
    {
        if (ids.Count == 0) return ([], 0);
        if (ids.Count > MaxCancelBatch) throw new ArgumentOutOfRangeException(nameof(ids), "too many ids");
        var now = clock.UtcNow;
        var eligible = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.DeletedAt == null && x.CancelledAt == null
                        && (x.Status == SmsOutboundStatuses.Queued || x.Status == SmsOutboundStatuses.Failed))
            .Select(x => x.Id)
            .ToListAsync(ct);
        if (eligible.Count == 0) return ([], ids.Count);

        await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
            .Where(x => eligible.Contains(x.Id))
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsOutboundStatuses.Cancelled)
                .SetProperty(x => x.CancelledAt, now)
                .SetProperty(x => x.CancelledBy, by), ct);
        return (eligible, ids.Count - eligible.Count);
    }

    public async Task<int> PurgeCancelledOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var removed = 0;
        while (true)
        {
            var ids = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
                .Where(x => x.Status == SmsOutboundStatuses.Cancelled && x.CancelledAt != null && x.CancelledAt < cutoff)
                .OrderBy(x => x.CancelledAt)
                .Take(50)
                .Select(x => x.Id)
                .ToListAsync(ct);
            if (ids.Count == 0) break;
            removed += await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(x => ids.Contains(x.Id))
                .ExecuteDeleteAsync(ct);
        }
        return removed;
    }

    /// <summary>After a queued SMS is sent, mark the matching case timeline row as delivered (R3).</summary>
    public Task PatchCaseSmsTimelineAfterSentAsync(Guid outboundMessageId, CancellationToken ct) =>
        PatchCaseSmsTimelineFromOutboundAsync(outboundMessageId, sent: true, error: null, ct);

    public async Task PatchCaseSmsTimelineAfterCancelAsync(IEnumerable<Guid> outboundIds, CancellationToken ct)
    {
        foreach (var id in outboundIds.Distinct())
        {
            await PatchCaseSmsTimelineFromOutboundAsync(id, sent: false, SmsSendErrors.QueueCancelled, ct);
        }
    }

    /// <summary>
    /// If the queue row was cancelled but the case SMS card still says «در صف», rewrite those timeline rows.
    /// Safe to call on every case detail load (no-op when nothing is out of sync).
    /// </summary>
    public async Task RepairCancelledTimelineForCaseAsync(Guid tenantId, Guid caseId, CancellationToken ct)
    {
        if (tenant.TenantId != tenantId) tenant.Set(tenantId);
        var keys = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CaseId == caseId && x.DeletedAt == null
                        && x.Status == SmsOutboundStatuses.Cancelled)
            .Select(x => x.MessageKey)
            .Distinct()
            .ToListAsync(ct);
        foreach (var key in keys)
            await PatchMatchingSmsEventAsync(tenantId, caseId, key, sent: false, SmsSendErrors.QueueCancelled, ct);
    }

    public Task PatchCaseSmsTimelineForMessageAsync(Guid tenantId, Guid caseId, string messageKey, bool sent, string? error, CancellationToken ct)
    {
        if (tenant.TenantId != tenantId) tenant.Set(tenantId);
        return PatchMatchingSmsEventAsync(tenantId, caseId, messageKey, sent, error, ct);
    }

    private async Task PatchCaseSmsTimelineFromOutboundAsync(Guid outboundMessageId, bool sent, string? error, CancellationToken ct)
    {
        var row = await db.SmsOutboundMessages.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(x => x.Id == outboundMessageId)
            .Select(x => new { x.TenantId, x.CaseId, x.MessageKey })
            .SingleOrDefaultAsync(ct);
        if (row?.CaseId is not { } caseId) return;
        if (tenant.TenantId != row.TenantId) tenant.Set(row.TenantId);
        await PatchMatchingSmsEventAsync(row.TenantId, caseId, row.MessageKey, sent, error, ct);
    }

    private async Task PatchMatchingSmsEventAsync(Guid tenantId, Guid caseId, string messageKey, bool sent, string? error, CancellationToken ct)
    {
        var eventType = messageKey.StartsWith("staff.", StringComparison.Ordinal) ? "staff.sms" : "customer.sms";
        var events = await db.CaseEvents.AsNoTracking()
            .Where(e => e.TenantId == tenantId && e.CaseId == caseId && e.Type == eventType)
            .OrderByDescending(e => e.OccurredAt)
            .Take(30)
            .ToListAsync(ct);

        CaseEvent? target = null;
        foreach (var ev in events)
        {
            if (ev.Data is null) continue;
            var root = ev.Data.RootElement;
            if (!TrySmsKind(root, out var kind) || kind != messageKey) continue;
            if (root.TryGetProperty("sent", out var alreadySent) || root.TryGetProperty("Sent", out alreadySent))
            {
                if (alreadySent.ValueKind == JsonValueKind.True) continue;
            }
            // Already marked cancelled — nothing to rewrite for a cancel patch.
            if (!sent && error == SmsSendErrors.QueueCancelled
                && TrySmsError(root, out var existing) && existing == SmsSendErrors.QueueCancelled)
                continue;
            target = ev;
            break;
        }
        if (target is null) return;

        var tracked = await db.CaseEvents.SingleAsync(e => e.Id == target.Id, ct);
        tracked.Data?.Dispose();
        tracked.Data = PatchSmsEventData(target.Data!.RootElement, sent, error);
        await db.SaveChangesAsync(ct);
    }

    private static bool TrySmsKind(JsonElement root, out string? kind)
    {
        if (root.TryGetProperty("kind", out var k) || root.TryGetProperty("Kind", out k))
        {
            kind = k.GetString();
            return !string.IsNullOrEmpty(kind);
        }
        kind = null;
        return false;
    }

    private static bool TrySmsError(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("error", out var e) || root.TryGetProperty("Error", out e))
        {
            error = e.ValueKind == JsonValueKind.Null ? null : e.GetString();
            return true;
        }
        error = null;
        return false;
    }

    private static JsonDocument PatchSmsEventData(JsonElement root, bool sent, string? error)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            var wroteSent = false;
            var wroteError = false;
            foreach (var prop in root.EnumerateObject())
            {
                // Normalize to camelCase so the case SMS card always reads the patched fields.
                if (prop.NameEquals("sent") || prop.NameEquals("Sent"))
                {
                    if (wroteSent) continue;
                    writer.WriteBoolean("sent", sent);
                    wroteSent = true;
                }
                else if (prop.NameEquals("error") || prop.NameEquals("Error"))
                {
                    if (wroteError) continue;
                    if (error is null) writer.WriteNull("error");
                    else writer.WriteString("error", error);
                    wroteError = true;
                }
                else prop.WriteTo(writer);
            }
            if (!wroteSent) writer.WriteBoolean("sent", sent);
            if (!wroteError)
            {
                if (error is null) writer.WriteNull("error");
                else writer.WriteString("error", error);
            }
            writer.WriteEndObject();
        }
        return JsonDocument.Parse(stream.ToArray());
    }

    private static string? CutError(string? error) =>
        string.IsNullOrWhiteSpace(error) ? null : error.Trim()[..Math.Min(80, error.Trim().Length)];
}
