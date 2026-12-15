using Arte.Core.Common;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Arte.Api.Usage;

/// <summary>
/// 02:00 Tehran. Recomputes the last three Tehran days (late events) and any missing day in the last two weeks.
/// Deletes and inserts only inside the analytics schema. Flow with no flow_done and 30 minutes of silence is abandoned.
/// </summary>
public sealed class AnalyticsNightlyJob(IServiceScopeFactory scopes, IClock clock, ILogger<AnalyticsNightlyJob> logger) : BackgroundService
{
    public const string JobName = "analytics_nightly";
    private DateOnly? _doneFor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await MaybeRunAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Analytics nightly check failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task MaybeRunAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var tehran = now.ToOffset(Jalali.TehranOffset);
        if (tehran.Hour < 2) return;
        var today = DateOnly.FromDateTime(tehran.DateTime);
        if (_doneFor == today) return;
        if (await RanAfterTwoAsync(today, ct))
        {
            _doneFor = today;
            return;
        }
        await RunOnceAsync(ct, now);
        _doneFor = today;
    }

    /// <summary>One pass. Tests pass <paramref name="at"/> so the Tehran day is fixed.</summary>
    public async Task RunOnceAsync(CancellationToken ct, DateTimeOffset? at = null)
    {
        var now = at ?? clock.UtcNow;
        await EnsurePartitionsAsync(now, ct);
        var today = Jalali.ToTehranDate(now);
        var days = new SortedSet<DateOnly>();
        for (var i = 0; i <= 2; i++) days.Add(today.AddDays(-i));
        var from = today.AddDays(-13);
        var to = today.AddDays(-3);
        var done = await CompletedDaysAsync(from, to, ct);
        for (var d = from; d <= to; d = d.AddDays(1))
            if (!done.Contains(d)) days.Add(d);

        foreach (var day in days)
        {
            try { await RecomputeDayAsync(day, now, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Analytics recompute failed for {Day}", day);
                await MarkFailedAsync(day, now, ct);
            }
        }
    }

    private async Task<bool> RanAfterTwoAsync(DateOnly today, CancellationToken ct)
    {
        var from = new DateTimeOffset(today.ToDateTime(new TimeOnly(2, 0)), Jalali.TehranOffset).ToUniversalTime();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var n = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM analytics.job_run
            WHERE job_name = {JobName} AND status = 'ok' AND finished_at >= {from}
            """).SingleAsync(ct);
        return n > 0;
    }

    private async Task<HashSet<DateOnly>> CompletedDaysAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var rows = await db.Database.SqlQuery<DateOnly>(
            $"""
            SELECT DISTINCT day AS "Value" FROM analytics.job_run
            WHERE job_name = {JobName} AND status = 'ok' AND day >= {from} AND day <= {to}
            """).ToListAsync(ct);
        return rows.ToHashSet();
    }

    private async Task EnsurePartitionsAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync(ct);
        var month = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);
        for (var i = 0; i <= 2; i++)
        {
            await using var cmd = new NpgsqlCommand("SELECT usage.ensure_month_partition(@d)", conn);
            cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Date) { Value = month.AddMonths(i) });
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
        }
    }

    private async Task RecomputeDayAsync(DateOnly day, DateTimeOffset now, CancellationToken ct)
    {
        var started = now;
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Jalali.TehranOffset).ToUniversalTime();
        var end = start.AddDays(1);

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await UpsertDateAsync(db, day, ct);
        var business = await LoadBusinessAsync(db, start, end, ct);
        await UpsertTenantsAsync(db, business, ct);
        await UpsertMembersAsync(db, business.Select(b => b.TenantId).ToList(), ct);

        await db.Database.ExecuteSqlAsync($"DELETE FROM analytics.fact_usage_daily WHERE date_key = {day}", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM analytics.fact_business_daily WHERE date_key = {day}", ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO analytics.fact_usage_daily (
              date_key, tenant_id, role, event_name, screen,
              event_count, user_count, session_count, duration_avg_ms, duration_p95_ms, error_count)
            SELECT
              {day},
              tenant_id,
              role,
              name,
              coalesce(screen, ''),
              count(*)::int,
              count(DISTINCT user_id)::int,
              count(DISTINCT session_id)::int,
              (avg(duration_ms) FILTER (WHERE duration_ms IS NOT NULL))::int,
              (percentile_cont(0.95) WITHIN GROUP (ORDER BY duration_ms) FILTER (WHERE duration_ms IS NOT NULL))::int,
              (count(*) FILTER (WHERE name IN ('form_error', 'api_error') OR ok IS FALSE))::int
            FROM usage.events
            WHERE occurred_at >= {start} AND occurred_at < {end}
            GROUP BY tenant_id, role, name, coalesce(screen, '')
            """, ct);

        await db.Database.ExecuteSqlAsync(
            $"""
            DELETE FROM analytics.fact_flow_session AS f
            WHERE EXISTS (
              SELECT 1 FROM usage.events AS e
              WHERE e.session_id = f.session_id AND e.flow = f.flow
                AND e.name IN ('flow_start', 'flow_step', 'flow_done', 'flow_abandon')
                AND e.occurred_at >= {start} AND e.occurred_at < {end}
            )
            """, ct);

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO analytics.fact_flow_session (
              session_id, flow, tenant_id, user_id, role, started_at, ended_at, duration_ms, last_step, status)
            SELECT
              session_id,
              flow,
              (array_agg(tenant_id ORDER BY occurred_at))[1],
              (array_agg(user_id ORDER BY occurred_at))[1],
              (array_agg(role ORDER BY occurred_at))[1],
              coalesce(min(occurred_at) FILTER (WHERE name = 'flow_start'), min(occurred_at)),
              CASE
                WHEN bool_or(name = 'flow_done') THEN min(occurred_at) FILTER (WHERE name = 'flow_done')
                WHEN {now} - max(occurred_at) >= interval '30 minutes' THEN max(occurred_at)
                ELSE NULL
              END,
              CASE
                WHEN bool_or(name = 'flow_done') OR ({now} - max(occurred_at) >= interval '30 minutes')
                THEN GREATEST(0, (EXTRACT(EPOCH FROM (
                  CASE
                    WHEN bool_or(name = 'flow_done') THEN min(occurred_at) FILTER (WHERE name = 'flow_done')
                    ELSE max(occurred_at)
                  END
                  - coalesce(min(occurred_at) FILTER (WHERE name = 'flow_start'), min(occurred_at))
                )) * 1000))::int
                ELSE NULL
              END,
              (array_agg(step ORDER BY occurred_at DESC) FILTER (WHERE step IS NOT NULL))[1],
              CASE
                WHEN bool_or(name = 'flow_done') THEN 'done'
                WHEN {now} - max(occurred_at) >= interval '30 minutes' THEN 'abandoned'
                ELSE 'open'
              END
            FROM usage.events
            WHERE flow IS NOT NULL
              AND name IN ('flow_start', 'flow_step', 'flow_done', 'flow_abandon')
              AND (session_id, flow) IN (
                SELECT session_id, flow FROM usage.events
                WHERE occurred_at >= {start} AND occurred_at < {end}
                  AND flow IS NOT NULL
                  AND name IN ('flow_start', 'flow_step', 'flow_done', 'flow_abandon')
              )
            GROUP BY session_id, flow
            """, ct);

        foreach (var row in business)
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO analytics.fact_business_daily (
                  date_key, tenant_id, intake_count, delivery_count, received_rials, survey_sent, survey_responses)
                VALUES ({day}, {row.TenantId}, {row.IntakeCount}, {row.DeliveryCount}, {row.ReceivedRials}, {row.SurveySent}, {row.SurveyResponses})
                """, ct);
        }

        var usageRows = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM analytics.fact_usage_daily WHERE date_key = {day}").SingleAsync(ct);
        var flowRows = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM analytics.fact_flow_session AS f
            WHERE EXISTS (
              SELECT 1 FROM usage.events AS e
              WHERE e.session_id = f.session_id AND e.flow = f.flow
                AND e.occurred_at >= {start} AND e.occurred_at < {end}
            )
            """).SingleAsync(ct);
        var rowCount = usageRows + business.Count + flowRows;
        var finished = clock.UtcNow;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO analytics.job_run (job_name, day, status, row_count, error, started_at, finished_at)
            VALUES ({JobName}, {day}, 'ok', {rowCount}, NULL, {started}, {finished})
            """, ct);

        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Same definitions as report V2 (doc 50):
    /// intake = non-sample cases opened in the Tehran day (<see cref="Arte.Api.Reports.ReportV2Endpoints"/> work list),
    /// delivery = non-sample cases whose FirstDeliveredAt falls in the day (<see cref="Arte.Api.Reports.ReportPeriod.SalesAsync"/>),
    /// received = sum of payment rials in the day on non-sample, non-deleted cases (<see cref="Arte.Api.Reports.ReportPeriod.ReceivedAsync"/>),
    /// survey = invites sent in the day, and how many of that cohort were answered, only when the branch has surveys on
    /// (<see cref="Arte.Api.Surveys.SurveyEndpoints.BuildPeriodAsync"/>).
    /// </summary>
    private static async Task<List<BusinessDayRow>> LoadBusinessAsync(ArteDbContext db, DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        // Doc 58 §8.1: ExcludeFromStats shops are omitted from the platform analytics warehouse.
        var tenants = await db.Tenants.AsNoTracking()
            .Where(t => !t.ExcludeFromStats)
            .Select(t => new { t.Id, t.BusinessType, t.CreatedAt, t.Name, t.IsActive, t.SurveyEnabled })
            .ToListAsync(ct);
        var byId = tenants.ToDictionary(t => t.Id);

        var intake = await db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(c => !c.IsSample && c.OpenedAt >= start && c.OpenedAt < end)
            .GroupBy(c => c.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        var delivery = await db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(c => !c.IsSample && c.FirstDeliveredAt >= start && c.FirstDeliveredAt < end)
            .GroupBy(c => c.TenantId)
            .Select(g => new { TenantId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.TenantId, x => x.Count, ct);

        var received = await (
            from p in db.Payments.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            join c in db.Cases.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking() on p.CaseId equals c.Id
            where p.PaidAt >= start && p.PaidAt < end && c.DeletedAt == null && !c.IsSample
            group p by c.TenantId
            into g
            select new { TenantId = g.Key, Rials = g.Sum(x => (long?)x.AmountRials) }
        ).ToListAsync(ct);
        var receivedMap = received.ToDictionary(x => x.TenantId, x => x.Rials ?? 0);

        var invites = await db.SurveyInvites.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(i => i.SentAt >= start && i.SentAt < end)
            .Select(i => new { i.TenantId, i.AnsweredAt })
            .ToListAsync(ct);
        var surveySent = new Dictionary<Guid, int>();
        var surveyAnswers = new Dictionary<Guid, int>();
        foreach (var invite in invites)
        {
            if (!byId.TryGetValue(invite.TenantId, out var tenant) || !tenant.SurveyEnabled) continue;
            surveySent[invite.TenantId] = surveySent.GetValueOrDefault(invite.TenantId) + 1;
            if (invite.AnsweredAt is not null)
                surveyAnswers[invite.TenantId] = surveyAnswers.GetValueOrDefault(invite.TenantId) + 1;
        }

        var ids = tenants.Where(t => t.IsActive).Select(t => t.Id).ToHashSet();
        foreach (var id in intake.Keys) if (byId.ContainsKey(id)) ids.Add(id);
        foreach (var id in delivery.Keys) if (byId.ContainsKey(id)) ids.Add(id);
        foreach (var id in receivedMap.Keys) if (byId.ContainsKey(id)) ids.Add(id);
        foreach (var id in surveySent.Keys) if (byId.ContainsKey(id)) ids.Add(id);

        var rows = new List<BusinessDayRow>();
        foreach (var id in ids)
        {
            byId.TryGetValue(id, out var tenant);
            rows.Add(new BusinessDayRow(
                id,
                tenant?.BusinessType,
                tenant?.CreatedAt,
                Cut(tenant?.Name, 160),
                intake.GetValueOrDefault(id),
                delivery.GetValueOrDefault(id),
                receivedMap.GetValueOrDefault(id),
                surveySent.GetValueOrDefault(id),
                surveyAnswers.GetValueOrDefault(id)));
        }
        return rows;
    }

    private static async Task UpsertDateAsync(ArteDbContext db, DateOnly day, CancellationToken ct)
    {
        var (jy, jm, jd) = Jalali.Parts(day);
        var weekday = ((int)day.DayOfWeek + 1) % 7;
        var holiday = day.DayOfWeek == DayOfWeek.Friday;
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO analytics.dim_date (
              date_key, gregorian_year, gregorian_month, gregorian_day,
              jalali_year, jalali_month, jalali_day, weekday, is_holiday)
            VALUES ({day}, {day.Year}, {day.Month}, {day.Day}, {jy}, {jm}, {jd}, {weekday}, {holiday})
            ON CONFLICT (date_key) DO UPDATE SET
              jalali_year = EXCLUDED.jalali_year,
              jalali_month = EXCLUDED.jalali_month,
              jalali_day = EXCLUDED.jalali_day,
              weekday = EXCLUDED.weekday,
              is_holiday = EXCLUDED.is_holiday
            """, ct);
    }

    private static async Task UpsertTenantsAsync(ArteDbContext db, List<BusinessDayRow> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO analytics.dim_tenant (tenant_id, business_type, joined_at, name)
                VALUES ({row.TenantId}, {row.BusinessType}, {row.JoinedAt}, {row.Name})
                ON CONFLICT (tenant_id) DO UPDATE SET
                  business_type = EXCLUDED.business_type,
                  joined_at = EXCLUDED.joined_at,
                  name = EXCLUDED.name
                """, ct);
        }
    }

    private static async Task UpsertMembersAsync(ArteDbContext db, List<Guid> tenantIds, CancellationToken ct)
    {
        if (tenantIds.Count == 0) return;
        var members = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]).AsNoTracking()
            .Where(m => tenantIds.Contains(m.TenantId))
            .Select(m => new { m.Id, m.TenantId, m.UserId, m.Role })
            .ToListAsync(ct);
        foreach (var m in members)
        {
            var role = m.Role.Length <= 32 ? m.Role : m.Role[..32];
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO analytics.dim_member (membership_id, tenant_id, user_id, role)
                VALUES ({m.Id}, {m.TenantId}, {m.UserId}, {role})
                ON CONFLICT (membership_id) DO UPDATE SET
                  tenant_id = EXCLUDED.tenant_id,
                  user_id = EXCLUDED.user_id,
                  role = EXCLUDED.role
                """, ct);
        }
    }

    private async Task MarkFailedAsync(DateOnly day, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO analytics.job_run (job_name, day, status, row_count, error, started_at, finished_at)
                VALUES ({JobName}, {day}, 'error', 0, 'recompute_failed', {now}, {now})
                """, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not record analytics failure for {Day}", day);
        }
    }

    private static string? Cut(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length <= max ? t : t[..max];
    }

    private sealed record BusinessDayRow(
        Guid TenantId,
        string? BusinessType,
        DateTimeOffset? JoinedAt,
        string? Name,
        int IntakeCount,
        int DeliveryCount,
        long ReceivedRials,
        int SurveySent,
        int SurveyResponses);
}
