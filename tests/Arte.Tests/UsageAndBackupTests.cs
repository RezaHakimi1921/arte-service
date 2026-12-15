using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Arte.Api.Usage;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class UsageAndBackupTests(ArteApiFactory api)
{
    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Users.Where(u => u.Mobile == mobile).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    [Fact]
    public async Task Post_without_auth_is_401()
    {
        var res = await api.Client().PostAsJsonAsync("/api/v1/usage/events", new { events = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Unknown_names_are_dropped_and_valid_events_are_inserted()
    {
        var (client, _) = await api.NewBusinessAsync();
        var kept = Guid.NewGuid();
        var dropped = Guid.NewGuid();
        var session = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var res = await client.PostAsJsonAsync("/api/v1/usage/events", new
        {
            events = new object[]
            {
                new { eventId = dropped, sessionId = session, occurredAt = now, name = "keystrokes", screen = "home" },
                new
                {
                    eventId = kept, sessionId = session, occurredAt = now, name = "form_error", screen = "intake",
                    props = new Dictionary<string, object>
                    {
                        ["mobile"] = "09129998877",
                        ["field"] = "odometer",
                        ["code"] = "required",
                        ["note"] = "متن آزاد مشتری",
                    },
                },
            },
        });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        await Flush();

        Assert.Equal(0, await CountEvent(dropped));
        Assert.Equal(1, await CountEvent(kept));
        var props = await PropsText(kept);
        Assert.Contains("odometer", props);
        Assert.Contains("required", props);
        Assert.DoesNotContain("09129998877", props);
        Assert.DoesNotContain("متن آزاد", props);
    }

    [Fact]
    public async Task Duplicate_event_id_is_not_inserted_twice()
    {
        var (client, _) = await api.NewBusinessAsync();
        var id = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new
        {
            events = new[]
            {
                new { eventId = id, sessionId = Guid.NewGuid(), occurredAt = DateTimeOffset.UtcNow, name = "screen_view", screen = "cases" },
            },
        });
        HttpContent Body() => new StringContent(payload, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/v1/usage/events", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/v1/usage/events", Body())).StatusCode);
        await Flush();
        Assert.Equal(1, await CountEvent(id));
    }

    [Fact]
    public async Task Support_session_is_skipped()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var userId = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter])
                .Where(m => m.TenantId == tenantId).Select(m => m.UserId).SingleAsync();
            await db.Users.Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
            await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter, ArteDbContext.SupportFilter])
                .Where(m => m.TenantId == tenantId && m.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsSupport, true));
        }

        var id = Guid.NewGuid();
        var res = await client.PostAsJsonAsync("/api/v1/usage/events", new
        {
            events = new[]
            {
                new { eventId = id, sessionId = Guid.NewGuid(), occurredAt = DateTimeOffset.UtcNow, name = "screen_view", screen = "home" },
            },
        });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        await Flush();
        Assert.Equal(0, await CountEvent(id));
    }

    [Fact]
    public async Task Oversized_body_or_too_many_events_is_400()
    {
        var (client, _) = await api.NewBusinessAsync();
        var big = new StringContent(new string('x', UsageCatalog.MaxBodyBytes + 1), Encoding.UTF8, "application/json");
        var tooBig = await client.PostAsync("/api/v1/usage/events", big);
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
        Assert.Contains("۳۲", await tooBig.Content.ReadAsStringAsync());

        var now = DateTimeOffset.UtcNow;
        var events = Enumerable.Range(0, UsageCatalog.MaxEvents + 1).Select(i => new
        {
            eventId = Guid.NewGuid(),
            sessionId = Guid.NewGuid(),
            occurredAt = now,
            name = "screen_view",
            screen = "home",
        }).ToArray();
        var tooMany = await client.PostAsJsonAsync("/api/v1/usage/events", new { events });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("۵۰", await tooMany.Content.ReadAsStringAsync());
        await Flush();
        Assert.Equal(0, await CountEvent(events[0].eventId));
    }

    [Fact]
    public async Task Clock_skew_over_48_hours_uses_received_at()
    {
        var (client, _) = await api.NewBusinessAsync();
        var id = Guid.NewGuid();
        var res = await client.PostAsJsonAsync("/api/v1/usage/events", new
        {
            events = new[]
            {
                new
                {
                    eventId = id, sessionId = Guid.NewGuid(),
                    occurredAt = DateTimeOffset.UtcNow.AddDays(-10),
                    name = "action", screen = "home",
                    props = new { name = "case_open" },
                },
            },
        });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        await Flush();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var when = await db.Database.SqlQuery<WhenRow>(
            $"""
            SELECT occurred_at AS "OccurredAt", received_at AS "ReceivedAt"
            FROM usage.events WHERE event_id = {id}
            """).SingleAsync();
        Assert.True((when.OccurredAt - when.ReceivedAt).Duration() < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Event_outside_prepared_months_lands_in_the_default_partition()
    {
        var id = Guid.NewGuid();
        var far = DateTimeOffset.UtcNow.AddMonths(8);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO usage.events (
              event_id, occurred_at, received_at, tenant_id, user_id, role, session_id, name)
            VALUES ({id}, {far}, {DateTimeOffset.UtcNow}, {Guid.NewGuid()}, {Guid.NewGuid()}, 'owner', {Guid.NewGuid()}, 'screen_view')
            """);
        var table = await db.Database.SqlQuery<string>(
            $"""SELECT tableoid::regclass::text AS "Value" FROM usage.events WHERE event_id = {id}""").SingleAsync();
        Assert.Equal("usage.events_default", table);
    }

    [Fact]
    public async Task Backup_without_token_is_401_and_with_token_lists_and_downloads()
    {
        var name = "arte-sample.dump";
        var bytes = "arte-backup-bytes"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(api.BackupDir, name), bytes);

        var anon = api.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/api/v1/backups")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync($"/api/v1/backups/{name}")).StatusCode);

        var client = api.Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ArteApiFactory.BackupToken);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/v1/backups");
        var file = list.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);
        Assert.Equal("database", file.GetProperty("kind").GetString());
        Assert.Equal(bytes.Length, file.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), file.GetProperty("sha256").GetString());

        var downloaded = await client.GetByteArrayAsync($"/api/v1/backups/{name}");
        Assert.Equal(bytes, downloaded);

        var range = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/backups/{name}");
        range.Headers.Range = new RangeHeaderValue(0, 3);
        var ranged = await client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, ranged.StatusCode);
        Assert.Equal("arte", Encoding.UTF8.GetString(await ranged.Content.ReadAsByteArrayAsync()));

        var header = api.Client();
        header.DefaultRequestHeaders.Add("X-Backup-Token", ArteApiFactory.BackupToken);
        Assert.Equal(HttpStatusCode.OK, (await header.GetAsync("/api/v1/backups")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/backups/missing.dump")).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Type == "backup.download" && e.Detail == name));
    }

    [Fact]
    public void Empty_backup_token_disables_the_routes()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var ctx = new DefaultHttpContext();
        Assert.False(BackupAuth.TryAuthorize(ctx.Request, cfg, out var status));
        Assert.Equal(StatusCodes.Status404NotFound, status);
        Assert.False(BackupFiles.IsSafeName(".."));
        Assert.False(BackupFiles.IsSafeName("../etc/passwd"));
        Assert.False(BackupFiles.IsSafeName("a/b.dump"));
        Assert.True(BackupFiles.IsSafeName("usage-202612.dump.age"));
        Assert.True(BackupFiles.IsSafeName("uploads-inc-20261214.tar"));
        Assert.True(BackupFiles.IsSafeName("uploads-inc-20261214.tar.age"));
        Assert.True(BackupFiles.IsSafeName("uploads-full-20261214-0315.tar"));
        Assert.False(BackupFiles.IsDownloadableName(BackupFreshnessJob.MarkerFileName));
        Assert.False(BackupFiles.IsDownloadableName("last-success.stamp"));
        Assert.True(BackupFiles.IsDownloadableName("uploads-inc-20261214.tar.age"));
    }

    [Fact]
    public async Task Backup_marker_and_mirror_are_not_downloadable()
    {
        await File.WriteAllTextAsync(Path.Combine(api.BackupDir, BackupFreshnessJob.MarkerFileName), "2026-12-01T00:00:00Z");
        Directory.CreateDirectory(Path.Combine(api.BackupDir, "mirror"));
        await File.WriteAllBytesAsync(Path.Combine(api.BackupDir, "mirror", "secret.bin"), [1, 2, 3]);
        var inc = "uploads-inc-20261214.tar";
        var bytes = "inc-bytes"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(api.BackupDir, inc), bytes);

        var client = api.Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ArteApiFactory.BackupToken);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/v1/backups");
        var names = list.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToHashSet();
        Assert.Contains(inc, names);
        Assert.DoesNotContain(BackupFreshnessJob.MarkerFileName, names);
        Assert.DoesNotContain("secret.bin", names);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/backups/{BackupFreshnessJob.MarkerFileName}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/backups/mirror/secret.bin")).StatusCode);
        Assert.Equal(bytes, await client.GetByteArrayAsync($"/api/v1/backups/{inc}"));
    }

    [Fact]
    public async Task Backup_freshness_alerts_signup_recipients_when_marker_is_stale()
    {
        var admin = await AdminAsync();
        var alertMobile = ArteApiFactory.NewMobile();
        try
        {
            var saved = await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                supportPhone = "09120000000",
                bankCardNumber = "6037991000000001",
                bankCardHolderName = "آرته",
                signupAlertEnabled = true,
                signupAlertMobiles = new[] { alertMobile },
            });
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

            var at = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(3.5)); // 10:00 Tehran
            var job = api.Services.GetRequiredService<BackupFreshnessJob>();
            job.ClearAlertMemoryForTests();

            var marker = Path.Combine(api.BackupDir, BackupFreshnessJob.MarkerFileName);
            if (File.Exists(marker)) File.Delete(marker);
            var missing = await job.RunOnceAsync(CancellationToken.None, at);
            Assert.Equal("stale_alerted", missing.Status);
            Assert.True(api.Sms.Keys.TryGetValue(alertMobile, out var keys) && keys.Contains(MessageKeys.BackupStale));

            await File.WriteAllTextAsync(marker, at.AddHours(-40).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"));
            var again = await job.RunOnceAsync(CancellationToken.None, at);
            Assert.Equal("stale_alerted", again.Status);

            await File.WriteAllTextAsync(marker, at.AddHours(-1).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"));
            var ok = await job.RunOnceAsync(CancellationToken.None, at);
            Assert.Equal("ok", ok.Status);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/admin/billing-settings", new
            {
                signupAlertEnabled = false,
                signupAlertMobiles = Array.Empty<string>(),
            });
        }
    }

    [Fact]
    public async Task Backup_freshness_logs_only_when_signup_alert_is_off()
    {
        var at = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(3.5));
        var marker = Path.Combine(api.BackupDir, BackupFreshnessJob.MarkerFileName);
        if (File.Exists(marker)) File.Delete(marker);
        var before = api.Sms.Keys.Sum(kv => kv.Value.Count);
        var job = api.Services.GetRequiredService<BackupFreshnessJob>();
        job.ClearAlertMemoryForTests();
        var result = await job.RunOnceAsync(CancellationToken.None, at);
        Assert.Equal("stale_logged", result.Status);
        Assert.Equal(before, api.Sms.Keys.Sum(kv => kv.Value.Count));
    }

    [Fact]
    public async Task Analytics_recompute_same_day_twice_keeps_the_same_counts()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        var job = api.Services.GetRequiredService<AnalyticsNightlyJob>();
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, (await ReadBusiness(tenantId)).Intake);

        var created = await client.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            customerName = "مشتری",
            request = "سرویس",
            newAsset = new { title = "پژو ۲۰۶", identifier = "12ب345-11", kind = "car" },
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var paid = await client.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 1_500_000, method = "cash" });
        Assert.True(paid.IsSuccessStatusCode, await paid.Content.ReadAsStringAsync());

        var session = Guid.NewGuid();
        var posted = await client.PostAsJsonAsync("/api/v1/usage/events", new
        {
            events = new object[]
            {
                new { eventId = Guid.NewGuid(), sessionId = session, occurredAt = DateTimeOffset.UtcNow, name = "screen_view", screen = "home", durationMs = 1500 },
                new { eventId = Guid.NewGuid(), sessionId = session, occurredAt = DateTimeOffset.UtcNow.AddMinutes(-45), name = "flow_start", flow = "intake", step = "essentials", screen = "intake" },
            },
        });
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        await Flush();

        await job.RunOnceAsync(CancellationToken.None);
        var first = await ReadBusiness(tenantId);
        var usage = await UsageCount(tenantId);
        var flow = await FlowStatus(session);
        Assert.Equal(1, first.Intake);
        Assert.Equal(0, first.Delivery);
        Assert.Equal(1_500_000, first.Received);
        Assert.Equal(0, first.Sent);
        Assert.True(usage >= 2, $"usage rows {usage}");
        Assert.Equal("abandoned", flow);

        await job.RunOnceAsync(CancellationToken.None);
        var second = await ReadBusiness(tenantId);
        Assert.Equal(Snap(first), Snap(second));
        Assert.Equal(usage, await UsageCount(tenantId));
        Assert.Equal("abandoned", await FlowStatus(session));
    }

    private static (int Intake, int Delivery, long Received, int Sent, int Responses) Snap(BusinessSnap row) =>
        (row.Intake, row.Delivery, row.Received, row.Sent, row.Responses);

    private Task Flush() => api.Services.GetRequiredService<UsageEventWriter>().FlushAsync(CancellationToken.None);

    private async Task<int> CountEvent(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM usage.events WHERE event_id = {id}").SingleAsync();
    }

    private async Task<string> PropsText(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.Database.SqlQuery<string>(
            $"SELECT coalesce(props::text, '') AS \"Value\" FROM usage.events WHERE event_id = {id}").SingleAsync();
    }

    private async Task<BusinessSnap> ReadBusiness(Guid tenantId)
    {
        var day = Jalali.ToTehranDate(DateTimeOffset.UtcNow);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var row = await db.Database.SqlQuery<BusinessSnap>(
            $"""
            SELECT intake_count AS "Intake", delivery_count AS "Delivery", received_rials AS "Received",
                   survey_sent AS "Sent", survey_responses AS "Responses"
            FROM analytics.fact_business_daily
            WHERE date_key = {day} AND tenant_id = {tenantId}
            """).FirstOrDefaultAsync();
        return row ?? new BusinessSnap();
    }

    private async Task<int> UsageCount(Guid tenantId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.Database.SqlQuery<int>(
            $"SELECT coalesce(sum(event_count), 0)::int AS \"Value\" FROM analytics.fact_usage_daily WHERE tenant_id = {tenantId}").SingleAsync();
    }

    private async Task<string?> FlowStatus(Guid sessionId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.Database.SqlQuery<string>(
            $"""SELECT status AS "Value" FROM analytics.fact_flow_session WHERE session_id = {sessionId} AND flow = 'intake'""")
            .FirstOrDefaultAsync();
    }

    private sealed class WhenRow
    {
        public DateTimeOffset OccurredAt { get; set; }
        public DateTimeOffset ReceivedAt { get; set; }
    }

    private sealed class BusinessSnap
    {
        public int Intake { get; set; }
        public int Delivery { get; set; }
        public long Received { get; set; }
        public int Sent { get; set; }
        public int Responses { get; set; }
    }
}
