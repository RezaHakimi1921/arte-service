using Arte.Api.Security;
using Arte.Core.Data;

namespace Arte.Api.Monitoring;

public static class MonitoringEndpoints
{
    public static void MapMonitoring(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/monitoring")
            .AllowAnonymous()
            .RequireRateLimiting("monitoring");

        g.MapGet("/summary", async (
            HttpContext http,
            MonitoringSummaryService summary,
            Audit audit,
            ArteDbContext db,
            IConfiguration config,
            ILoggerFactory logFactory,
            CancellationToken ct) =>
        {
            if (!MonitoringAuth.TryAuthorize(http.Request, config, out var status))
            {
                audit.Record("monitoring.summary_read", tenantId: null, userId: null, detail: $"status={status}");
                await db.SaveChangesAsync(ct);
                return Results.StatusCode(status);
            }

            try
            {
                var body = await summary.BuildAsync(ct);
                audit.Record("monitoring.summary_read", tenantId: null, userId: null, detail: "status=200");
                await db.SaveChangesAsync(ct);

                http.Response.Headers["X-Contract-Version"] = MonitoringSummaryService.ContractVersion.ToString();
                http.Response.Headers.CacheControl = "no-store";
                return Results.Json(body);
            }
            catch (Exception ex)
            {
                logFactory.CreateLogger("Monitoring").LogError(ex, "monitoring summary failed");
                audit.Record("monitoring.summary_read", tenantId: null, userId: null, detail: "status=500");
                try { await db.SaveChangesAsync(CancellationToken.None); } catch { /* best-effort */ }
                return Results.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "درخواست انجام نشد.");
            }
        });

        g.MapMethods("/summary", ["POST", "PUT", "PATCH", "DELETE"], () =>
            Results.StatusCode(StatusCodes.Status405MethodNotAllowed));
    }
}
