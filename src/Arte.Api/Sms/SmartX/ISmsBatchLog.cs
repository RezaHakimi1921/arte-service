using System.Collections.Concurrent;

namespace Arte.Api.Sms.SmartX;

/// <summary>
/// Records each batch UUID before the HTTP call so in-process retries can reuse the same
/// <c>correlationId</c>. Default implementation is in-memory only.
/// </summary>
/// <remarks>
/// <see cref="SmartXSmsClient.ResumePendingAsync"/> is not scheduled by the host. Do not wire a
/// background resume until SmartX confirms that repeating the same batch <c>correlationId</c> is
/// safe (idempotent). After process restart, Pending rows here are gone — outcome of an interrupted
/// send may stay unknown (Arte may already have refunded parts while SmartX still accepted).
/// Durable batch log vs accepting that limit is a product choice (docs/47 R1); Phase 0 keeps the limit.
/// </remarks>
public interface ISmsBatchLog
{
    /// <summary>Call before the first network attempt. Locks the batch briefly so a concurrent claim skips it.</summary>
    Task BeginAsync(Guid batchId, IReadOnlyList<SmsRecipient> recipients, CancellationToken ct);

    Task UpdateAsync(Guid batchId, SmsBatchState state, int? httpStatus, string? error, CancellationToken ct);

    /// <summary>Returns unlocked Pending batches and locks them for a short window. Used only by explicit ResumePendingAsync (tests / future job).</summary>
    Task<IReadOnlyList<PendingBatch>> ClaimPendingAsync(int max, CancellationToken ct);
}

/// <summary>In-process only; cleared on restart. Not a durable outbox.</summary>
public sealed class InMemorySmsBatchLog : ISmsBatchLog
{
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    private sealed class Entry
    {
        public required IReadOnlyList<SmsRecipient> Recipients { get; init; }
        public SmsBatchState State;
        public DateTimeOffset? LockedUntil;
        public int? HttpStatus;
        public string? Error;
    }

    private readonly ConcurrentDictionary<Guid, Entry> _items = new();

    public Task BeginAsync(Guid batchId, IReadOnlyList<SmsRecipient> recipients, CancellationToken ct)
    {
        _items[batchId] = new Entry
        {
            Recipients = recipients,
            State = SmsBatchState.Pending,
            LockedUntil = DateTimeOffset.UtcNow + LockFor,
        };
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Guid batchId, SmsBatchState state, int? httpStatus, string? error, CancellationToken ct)
    {
        if (_items.TryGetValue(batchId, out var e))
            lock (e)
            {
                e.State = state;
                e.HttpStatus = httpStatus;
                e.Error = error;
                e.LockedUntil = null;
            }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PendingBatch>> ClaimPendingAsync(int max, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var result = new List<PendingBatch>();
        foreach (var (id, e) in _items)
        {
            if (result.Count >= max) break;
            lock (e)
            {
                if (e.State != SmsBatchState.Pending || (e.LockedUntil is { } l && l > now)) continue;
                e.LockedUntil = now + LockFor;
                result.Add(new PendingBatch(id, e.Recipients));
            }
        }
        return Task.FromResult<IReadOnlyList<PendingBatch>>(result);
    }

    /// <summary>For tests and diagnostics.</summary>
    public (SmsBatchState State, int? HttpStatus, string? Error)? Get(Guid batchId) =>
        _items.TryGetValue(batchId, out var e) ? (e.State, e.HttpStatus, e.Error) : null;
}
