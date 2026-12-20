using System.Data;
using System.Text.Json;
using Arte.Api.Security;
using Arte.Core.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Arte.Api.Usage;

/// <summary>Anonymous landing funnel (doc 58 §6). Never stores IP, mobile, or form text.</summary>
public static class SiteEventsEndpoints
{
    public static readonly HashSet<string> AllowedNames = new(StringComparer.Ordinal)
    {
        "page_view", "pricing_view", "festival_view", "cta_click",
        "signup_open", "otp_requested", "signup_completed",
    };

    public sealed record SiteEventInput(
        string? Name, Guid? VisitorId, string? UtmSource, string? UtmMedium, string? UtmCampaign,
        string? ReferrerHost, string? Device, string? Placement);

    public sealed record SiteEventsBatch(List<SiteEventInput>? Events);

    public static void MapSiteEvents(this IEndpointRouteBuilder app)
    {
        // A short-lived signed token keeps scripts that never opened the site from posting fake events (doc 65 bug 9).
        app.MapGet("/api/v1/public/events/token", TokenAsync)
            .AllowAnonymous()
            .RequireRateLimiting("session")
            .RequireCors("landing");

        app.MapPost("/api/v1/public/events", PostAsync)
            .AllowAnonymous()
            .RequireRateLimiting("session")
            .RequireCors("landing");

        app.MapGet("/api/v1/admin/site-events/summary", SummaryAsync)
            .RequirePlatformAdmin()
            .RequireRateLimiting("session");
    }

    private const int MaxBodyBytes = 8_192;
    private static readonly TimeSpan TokenLife = TimeSpan.FromMinutes(30);
    private static long _partitionHour;

    private static IResult TokenAsync(IDataProtectionProvider dp)
    {
        var token = dp.CreateProtector("site-events.v1").ToTimeLimitedDataProtector().Protect("ok", TokenLife);
        return Results.Ok(new { token });
    }

    private static async Task<IResult> PostAsync(HttpRequest request, ArteDbContext db, IDataProtectionProvider dp, CancellationToken ct)
    {
        var token = request.Headers["X-Site-Token"].ToString();
        try { _ = dp.CreateProtector("site-events.v1").ToTimeLimitedDataProtector().Unprotect(token); }
        catch { return Results.Problem(statusCode: 403, title: "نشان نامعتبر یا منقضی."); }

        if (request.ContentLength is > MaxBodyBytes)
            return Results.Problem(statusCode: 413, title: "بدنه خیلی بزرگ است.");

        // Chunked bodies have no ContentLength: read at most MaxBodyBytes + 1 ourselves.
        using var ms = new MemoryStream();
        var buf = new byte[2048];
        int n;
        while ((n = await request.Body.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > MaxBodyBytes) return Results.Problem(statusCode: 413, title: "بدنه خیلی بزرگ است.");
        }
        ms.Position = 0;

        SiteEventsBatch? body;
        try { body = await JsonSerializer.DeserializeAsync<SiteEventsBatch>(ms, JsonSerializerOptions.Web, ct); }
        catch { return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["JSON نامعتبر."] }); }

        var events = body?.Events;
        if (events is null || events.Count == 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["events"] = ["حداقل یک رویداد لازم است."] });
        if (events.Count > 20)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["events"] = ["حداکثر ۲۰ رویداد در هر درخواست."] });

        await using var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(ct);

        var hour = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600;
        if (Interlocked.Exchange(ref _partitionHour, hour) != hour)
        {
            await using var ensure = new NpgsqlCommand(
                "SELECT usage.ensure_site_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC'))::date)", conn);
            await ensure.ExecuteNonQueryAsync(ct);
        }

        var inserted = 0;
        foreach (var e in events)
        {
            if (e.Name is null || !AllowedNames.Contains(e.Name)) continue;
            if (e.VisitorId is null || e.VisitorId == Guid.Empty) continue;
            var device = NormalizeDevice(e.Device);
            var utmS = Clip(e.UtmSource, 80);
            var utmM = Clip(e.UtmMedium, 80);
            var utmC = Clip(e.UtmCampaign, 120);
            var refHost = Clip(e.ReferrerHost, 200);
            var place = Clip(e.Placement, 40);

            await using var cmd = new NpgsqlCommand("""
                INSERT INTO usage.site_events
                  (name, visitor_id, utm_source, utm_medium, utm_campaign, referrer_host, device, placement)
                VALUES (@n, @v, @us, @um, @uc, @rh, @d, @p)
                """, conn);
            cmd.Parameters.AddWithValue("n", e.Name);
            cmd.Parameters.AddWithValue("v", e.VisitorId.Value);
            cmd.Parameters.AddWithValue("us", (object?)utmS ?? DBNull.Value);
            cmd.Parameters.AddWithValue("um", (object?)utmM ?? DBNull.Value);
            cmd.Parameters.AddWithValue("uc", (object?)utmC ?? DBNull.Value);
            cmd.Parameters.AddWithValue("rh", (object?)refHost ?? DBNull.Value);
            cmd.Parameters.AddWithValue("d", (object?)device ?? DBNull.Value);
            cmd.Parameters.AddWithValue("p", (object?)place ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
            inserted++;
        }

        return Results.Accepted(value: new { inserted });
    }

    private static async Task<IResult> SummaryAsync(ArteDbContext db, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var end = to ?? DateTimeOffset.UtcNow;
        var start = from ?? end.AddDays(-30);
        if (end < start) (start, end) = (end, start);

        await using var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != ConnectionState.Open) await conn.OpenAsync(ct);

        await using var cmd = new NpgsqlCommand("""
            SELECT name, count(*)::int AS c, count(DISTINCT visitor_id)::int AS visitors
            FROM usage.site_events
            WHERE occurred_at >= @from AND occurred_at < @to
            GROUP BY name
            ORDER BY name
            """, conn);
        cmd.Parameters.AddWithValue("from", start);
        cmd.Parameters.AddWithValue("to", end);

        var map = new Dictionary<string, (int Count, int Visitors)>(StringComparer.Ordinal);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                map[r.GetString(0)] = (r.GetInt32(1), r.GetInt32(2));
        }

        await using var bySrcCmd = new NpgsqlCommand("""
            SELECT coalesce(nullif(utm_source, ''), '(none)') AS src,
                   name,
                   count(*)::int AS c,
                   count(DISTINCT visitor_id)::int AS visitors
            FROM usage.site_events
            WHERE occurred_at >= @from AND occurred_at < @to
            GROUP BY 1, 2
            ORDER BY 1, 2
            """, conn);
        bySrcCmd.Parameters.AddWithValue("from", start);
        bySrcCmd.Parameters.AddWithValue("to", end);

        var bySourceRows = new List<(string Src, string Name, int Count, int Visitors)>();
        await using (var r = await bySrcCmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                bySourceRows.Add((r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)));
        }

        object Slot(string n)
        {
            var t = map.TryGetValue(n, out var v) ? v : (Count: 0, Visitors: 0);
            return new { count = t.Count, visitors = t.Visitors };
        }

        return Results.Ok(new
        {
            from = start, to = end,
            funnel = new
            {
                pageView = Slot("page_view"),
                pricingView = Slot("pricing_view"),
                festivalView = Slot("festival_view"),
                ctaClick = Slot("cta_click"),
                signupOpen = Slot("signup_open"),
                otpRequested = Slot("otp_requested"),
                signupCompleted = Slot("signup_completed"),
            },
            byName = map.Select(kv => new { name = kv.Key, count = kv.Value.Count, visitors = kv.Value.Visitors })
                .OrderBy(x => x.name).ToList(),
            bySource = bySourceRows
                .GroupBy(x => x.Src)
                .Select(g => new
                {
                    source = g.Key,
                    events = g.Select(x => new { name = x.Name, count = x.Count, visitors = x.Visitors }).ToList(),
                })
                .OrderBy(x => x.source)
                .ToList(),
        });
    }

    private static string? Clip(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length <= max ? t : t[..max];
    }

    private static string? NormalizeDevice(string? d) =>
        d is "mobile" or "desktop" or "tablet" ? d : null;
}
