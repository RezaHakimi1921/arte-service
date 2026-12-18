using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Sms;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Arte.Tests;

/// <summary>
/// Runs the real API against a real Postgres (Testcontainers), so tenant filters, xmin concurrency
/// and migrations are exercised exactly as in production.
/// Set ARTE_TEST_DB to an existing connection string to skip the container.
/// </summary>
public class ArteApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string InviteCode = "test-invite-code";
    public const string MonitoringToken = "test-monitoring-token-artegroups";
    public const string BackupToken = "test-backup-token-arte";

    public string BackupDir { get; } = Path.Combine(Path.GetTempPath(), "arte-test-backups-" + Guid.NewGuid().ToString("N"));

    private PostgreSqlContainer? _pg;
    private string _connectionString = Environment.GetEnvironmentVariable("ARTE_TEST_DB") ?? "";

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString))
        {
            _pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _pg.StartAsync();
            _connectionString = _pg.GetConnectionString();
        }
        Directory.CreateDirectory(BackupDir);
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        if (_pg is not null) await _pg.DisposeAsync();
        try { if (Directory.Exists(BackupDir)) Directory.Delete(BackupDir, true); } catch { /* test temp */ }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jwt:Key", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i * 7 + 3)).ToArray()));
        builder.UseSetting("Otp:Pepper", "test-pepper-test-pepper-test-pepper-1234");
        builder.UseSetting("Signup:InviteCode", InviteCode);
        builder.UseSetting("Auth:PasswordLoginEnabled", "true");
        // Tests count cases and customers; the sample set is covered by OnboardingTests via its endpoint.
        builder.UseSetting("Onboarding:SampleData", "false");
        builder.UseSetting("Storage:Root", Path.Combine(Path.GetTempPath(), "arte-test-uploads"));
        // Tests log in many users from one IP; the per-IP limits have their own test.
        builder.UseSetting("RateLimits:AuthPerMinute", "100000");
        builder.UseSetting("RateLimits:SessionPerMinute", "100000");
        builder.UseSetting("RateLimits:GlobalPerMinute", "100000");
        builder.UseSetting("Otp:MaxPerIpPerHour", "100000");
        // Shared factory runs hundreds of OTP logins; the production global cap has its own fixture.
        builder.UseSetting("Otp:MaxPerDayGlobal", "100000");
        builder.UseSetting("Otp:WarnGlobalDailyAt", "100000");
        // The survey sender runs on a timer in production; tests run it by hand with a chosen time.
        builder.UseSetting("Surveys:SenderEnabled", "false");
        builder.UseSetting("Sms:OutboundDispatcherEnabled", "false");
        builder.UseSetting("Sms:CancelledPurgeEnabled", "false");
        builder.UseSetting("Storage:VideoTrashEnabled", "false");
        // Existing video tests expect an immediately downloadable file; queue is covered by VideoTranscodeTests.
        builder.UseSetting("Storage:VideoTranscodeEnabled", "false");
        builder.UseSetting("Storage:UseFfmpeg", "false");
        // ArteGroups monitoring API (docs/52–53); production token comes from env, not this value.
        builder.UseSetting("Monitoring:Token", MonitoringToken);
        builder.UseSetting("Monitoring:Environment", "testing");
        builder.UseSetting("Monitoring:RateLimitPerMinute", "100000");
        builder.UseSetting("Usage:WriterEnabled", "false");
        builder.UseSetting("Usage:RateLimitPerMinute", "100000");
        builder.UseSetting("Analytics:JobEnabled", "false");
        builder.UseSetting("Backup:Token", BackupToken);
        builder.UseSetting("Backup:Dir", BackupDir);
        builder.UseSetting("Backup:RateLimitPerMinute", "100000");
        // Freshness job runs on a timer in production; tests call RunOnceAsync by hand.
        builder.UseSetting("Backup:FreshnessEnabled", "false");
        // Signup digest / deferred welcome: tests call RunOnceAsync by hand.
        builder.UseSetting("Signup:DigestEnabled", "false");
        Configure(builder);
    }

    protected virtual void Configure(IWebHostBuilder builder) { }

    public FakeSmsProvider Sms => Services.GetRequiredService<FakeSmsProvider>();

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = true,
    });

    private static int _mobileSeq = 1_000_000;

    public static string NewMobile() => $"0912{Interlocked.Increment(ref _mobileSeq):D7}";

    /// <summary>Logs in with OTP; returns a client carrying the access token.</summary>
    public async Task<(HttpClient Client, JsonElement Session)> LoginAsync(string mobile)
    {
        var client = Client();
        (await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile })).EnsureSuccessStatusCode();
        var code = Sms.Sent[mobile]["code"];
        var res = await client.PostAsJsonAsync("/api/v1/auth/otp/verify", new { mobile, code });
        res.EnsureSuccessStatusCode();
        var session = await res.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
        return (client, session);
    }

    /// <summary>
    /// New owner with a new business, already selected. Most tests open cases without an assignee,
    /// so the "assignee required at intake" setting is switched off unless asked for.
    /// </summary>
    public async Task<(HttpClient Client, Guid TenantId)> NewBusinessAsync(
        string? mobile = null, bool requireAssignee = false, string businessType = "motorcycle_repair", string[]? serviceKeys = null)
    {
        var (client, _) = await LoginAsync(mobile ?? NewMobile());
        var keys = serviceKeys ?? (businessType switch
        {
            "car_repair" => new[] { "car.engine", "car.brakes", "oil.engine" },
            "quick_service" => new[] { "oil.engine", "tire.replace", "elec.battery" },
            "multi" or "other" => new[] { "moto.periodic", "car.engine", "oil.engine" },
            _ => new[] { "moto.periodic", "moto.brakes", "moto.engine" },
        });
        var payload = businessType == "other"
            ? (object)new
            {
                name = "تعمیرگاه تست", ownerName = "مالک تست", businessType,
                otherActivityText = "خدمات متفرقه", serviceKeys = keys, acquisitionSource = "instagram",
            }
            : new
            {
                name = "تعمیرگاه تست", ownerName = "مالک تست", businessType,
                serviceKeys = keys, acquisitionSource = "instagram",
            };
        var res = await client.PostAsJsonAsync("/api/v1/tenants", payload);
        res.EnsureSuccessStatusCode();
        var tenantId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await SelectAsync(client, tenantId);
        if (!requireAssignee)
            (await client.PutAsJsonAsync("/api/v1/settings/business", new { requireAssigneeOnIntake = false })).EnsureSuccessStatusCode();
        return (client, tenantId);
    }

    public static async Task SelectAsync(HttpClient client, Guid tenantId)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/select-tenant", new { tenantId });
        res.EnsureSuccessStatusCode();
        var session = await res.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ArteApiFactory>
{
    public const string Name = "api";
}

/// <summary>Same API with sign-in switched off (Auth:OpenMode).</summary>
public sealed class OpenModeApiFactory : ArteApiFactory
{
    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Auth:OpenMode", "true");
}

[CollectionDefinition(Name)]
public sealed class OpenModeCollection : ICollectionFixture<OpenModeApiFactory>
{
    public const string Name = "open-mode";
}
