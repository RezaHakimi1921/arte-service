using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Arte.Api.Usage;

/// <summary>Writes a batch with ON CONFLICT DO NOTHING. Tests call <see cref="FlushAsync"/> when the timer is off.</summary>
public sealed class UsageEventWriter(UsageEventQueue queue, IServiceScopeFactory scopes, ILogger<UsageEventWriter> logger)
{
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        var written = 0;
        while (!ct.IsCancellationRequested)
        {
            var batch = new List<UsageEventRow>(100);
            while (batch.Count < 100 && queue.Reader.TryRead(out var row))
                batch.Add(row);
            if (batch.Count == 0) return written;
            try
            {
                await InsertAsync(batch, ct);
                written += batch.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Usage batch of {Count} events was dropped after a write failure", batch.Count);
            }
        }
        return written;
    }

    private async Task InsertAsync(List<UsageEventRow> batch, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        var sql = new System.Text.StringBuilder();
        sql.Append("""
            INSERT INTO usage.events (
              event_id, occurred_at, received_at, tenant_id, user_id, role,
              session_id, name, screen, flow, step, duration_ms, ok,
              app_version, device, props)
            VALUES
            """);
        for (var i = 0; i < batch.Count; i++)
        {
            if (i > 0) sql.Append(',');
            sql.Append($"(@id{i},@oc{i},@rc{i},@tn{i},@us{i},@ro{i},@se{i},@nm{i},@sc{i},@fl{i},@st{i},@du{i},@ok{i},@av{i},@dv{i},@pr{i})");
            var row = batch[i];
            cmd.Parameters.Add(new NpgsqlParameter($"id{i}", row.EventId));
            cmd.Parameters.Add(new NpgsqlParameter($"oc{i}", row.OccurredAt));
            cmd.Parameters.Add(new NpgsqlParameter($"rc{i}", row.ReceivedAt));
            cmd.Parameters.Add(new NpgsqlParameter($"tn{i}", row.TenantId));
            cmd.Parameters.Add(new NpgsqlParameter($"us{i}", row.UserId));
            cmd.Parameters.Add(new NpgsqlParameter($"ro{i}", row.Role));
            cmd.Parameters.Add(new NpgsqlParameter($"se{i}", row.SessionId));
            cmd.Parameters.Add(new NpgsqlParameter($"nm{i}", row.Name));
            cmd.Parameters.Add(new NpgsqlParameter($"sc{i}", (object?)row.Screen ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"fl{i}", (object?)row.Flow ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"st{i}", (object?)row.Step ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"du{i}", (object?)row.DurationMs ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"ok{i}", (object?)row.Ok ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"av{i}", (object?)row.AppVersion ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"dv{i}", (object?)row.Device ?? DBNull.Value));
            cmd.Parameters.Add(new NpgsqlParameter($"pr{i}", NpgsqlDbType.Jsonb) { Value = (object?)row.PropsJson ?? DBNull.Value });
        }
        sql.Append(" ON CONFLICT (event_id, occurred_at) DO NOTHING");
        cmd.CommandText = sql.ToString();
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class UsageEventWriterService(UsageEventQueue queue, UsageEventWriter writer, ILogger<UsageEventWriterService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await queue.Reader.WaitToReadAsync(stoppingToken)) return;
                await writer.FlushAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Usage writer loop failed");
                try { await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); } catch { return; }
            }
        }
    }
}
