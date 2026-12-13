using System.Text.Json;
using Arte.Api.Security;
using Arte.Core.Common;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Usage;

public static class UsageEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapUsage(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/usage/events", PostAsync)
            .RequireAuthorization()
            .RequireRateLimiting("usage");

        app.MapGet("/api/v1/admin/usage/summary", SummaryAsync)
            .RequirePlatformAdmin()
            .RequireRateLimiting("usage");
    }

    private static async Task<IResult> PostAsync(
        HttpContext http,
        RequestUser me,
        UsageEventQueue queue,
        IClock clock,
        ILoggerFactory logs,
        CancellationToken ct)
    {
        if (me.Membership is null)
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "ابتدا کسب‌وکار را انتخاب کنید.");

        if (http.Request.ContentLength is > UsageCatalog.MaxBodyBytes)
            return TooBig();

        var buffer = new byte[UsageCatalog.MaxBodyBytes + 1];
        var read = 0;
        while (read <= UsageCatalog.MaxBodyBytes)
        {
            var n = await http.Request.Body.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
            if (n == 0) break;
            read += n;
        }
        if (read > UsageCatalog.MaxBodyBytes) return TooBig();
        if (read == 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["بدنه خالی است."] });

        UsageBatchRequest? batch;
        try
        {
            batch = JsonSerializer.Deserialize<UsageBatchRequest>(buffer.AsSpan(0, read), Json);
        }
        catch (JsonException)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["بدنه نامعتبر است."] });
        }

        if (batch?.Events is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["events"] = ["فهرست رویداد لازم است."] });
        if (batch.Events.Count > UsageCatalog.MaxEvents)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["events"] = ["در هر ارسال حداکثر ۵۰ رویداد مجاز است."] });

        if (me.Membership.IsSupport || http.User.HasClaim(c => c.Type == ArteClaims.OpenMode))
            return Results.Json(new { accepted = 0, dropped = batch.Events.Count }, statusCode: StatusCodes.Status202Accepted);

        var received = clock.UtcNow;
        var accepted = 0;
        var dropped = 0;
        var log = logs.CreateLogger("Usage");
        foreach (var ev in batch.Events)
        {
            if (!UsageCatalog.TryAccept(ev, received, me.Membership.TenantId, me.RequiredUserId, me.Membership.Role, out var row))
            {
                dropped++;
                continue;
            }
            if (queue.TryEnqueue(row)) accepted++;
            else
            {
                dropped++;
                log.LogWarning("Usage queue is full; event dropped (total dropped {Dropped})", queue.Dropped);
            }
        }

        return Results.Json(new { accepted, dropped }, statusCode: StatusCodes.Status202Accepted);
    }

    private static IResult TooBig() =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["حجم درخواست بیش از ۳۲ کیلوبایت است."] });

    private static async Task<IResult> SummaryAsync(UsageEventQueue queue, ArteDbContext db, IClock clock, CancellationToken ct)
    {
        var start = new DateTimeOffset(Jalali.ToTehranDate(clock.UtcNow).ToDateTime(TimeOnly.MinValue), Jalali.TehranOffset).ToUniversalTime();
        var eventsToday = await db.Database.SqlQuery<long>(
            $"SELECT count(*)::bigint AS \"Value\" FROM usage.events WHERE occurred_at >= {start}").SingleAsync(ct);
        var last = await db.Database.SqlQuery<UsageJobRow>(
            $"""
            SELECT status AS "Status", day AS "Day", row_count AS "RowCount", finished_at AS "FinishedAt"
            FROM analytics.job_run
            WHERE job_name = 'analytics_nightly'
            ORDER BY id DESC
            LIMIT 1
            """).FirstOrDefaultAsync(ct);

        return Results.Ok(new
        {
            eventsToday,
            dropped = queue.Dropped,
            lastJob = last is null ? null : new { last.Status, last.Day, last.RowCount, last.FinishedAt },
        });
    }

    private sealed class UsageJobRow
    {
        public string Status { get; set; } = "";
        public DateOnly Day { get; set; }
        public int RowCount { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
    }
}
