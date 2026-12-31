using Arte.Api.Onboarding;
using Arte.Api.Diagnostics;
using System.Threading.RateLimiting;
using Arte.Api.Account;
using Arte.Api.Auth;
using Arte.Api.Billing;
using Arte.Api.Cases;
using Arte.Api.Customers;
using Arte.Api.Options;
using Arte.Api.Reports;
using Arte.Api.Security;
using Arte.Api.Sms;
using Arte.Api.Sms.SmartX;
using Arte.Api.Staff;
using Microsoft.Extensions.Options;
using Arte.Api.Tenants;
using Arte.Api.Workflows;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 1 * 1024 * 1024;
});

// Error tracking (Bugsink, Sentry protocol) only when a DSN is configured. No request bodies, cookies or
// user data are sent, and SMS logs (which hold codes in development) never become breadcrumbs.
if (!string.IsNullOrWhiteSpace(builder.Configuration["Sentry:Dsn"]))
{
    builder.WebHost.UseSentry(o =>
    {
        o.Dsn = builder.Configuration["Sentry:Dsn"];
        o.Environment = builder.Environment.EnvironmentName.ToLowerInvariant();
        o.SendDefaultPii = false;
        o.MaxRequestBodySize = Sentry.Extensibility.RequestSize.None;
        o.MinimumEventLevel = LogLevel.Error;
        o.SetBeforeBreadcrumb(b => b.Category?.Contains("Sms", StringComparison.OrdinalIgnoreCase) == true ? null : b);
    });
}

var config = builder.Configuration;
builder.Services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
builder.Services.Configure<OtpOptions>(config.GetSection(OtpOptions.Section));
builder.Services.Configure<SignupOptions>(config.GetSection(SignupOptions.Section));
builder.Services.Configure<SmsOptions>(config.GetSection(SmsOptions.Section));

var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
var otp = config.GetSection(OtpOptions.Section).Get<OtpOptions>() ?? new OtpOptions();
var smsOptions = config.GetSection(SmsOptions.Section).Get<SmsOptions>() ?? new SmsOptions();
StartupChecks.Validate(builder.Environment, jwt, otp, smsOptions, config.GetConnectionString("Default"),
    config.GetSection(SmartXSmsOptions.Section).Get<SmartXSmsOptions>() ?? new SmartXSmsOptions());

builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
builder.Services.AddScoped<RequestUser>();
builder.Services.AddDbContext<ArteDbContext>(o => o.UseNpgsql(config.GetConnectionString("Default")));
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Audit>();
builder.Services.AddScoped<OtpService>();
builder.Services.AddScoped<Arte.Api.Tracking.CustomerNotifier>();
builder.Services.AddScoped<Arte.Api.Push.PushNotifier>();
builder.Services.AddScoped<Arte.Api.Surveys.SurveyService>();
builder.Services.AddSingleton<Arte.Api.Surveys.SurveySender>();
// Tests switch the timer off and run the sender by hand.
if (config.GetValue("Surveys:SenderEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Surveys.SurveySender>());
builder.Services.AddSingleton<Arte.Api.Cases.VideoTrash>();
if (config.GetValue("Storage:VideoTrashEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Cases.VideoTrash>());
// Phone-video pipeline (doc 63). Tests use CopyVideoTranscoder and usually leave the job off.
if (config.GetValue("Storage:UseFfmpeg", true))
    builder.Services.AddSingleton<Arte.Api.Cases.IVideoTranscoder, Arte.Api.Cases.FfmpegVideoTranscoder>();
else
    builder.Services.AddSingleton<Arte.Api.Cases.IVideoTranscoder, Arte.Api.Cases.CopyVideoTranscoder>();
builder.Services.AddSingleton<Arte.Api.Cases.VideoTranscodeJob>();
if (config.GetValue("Storage:VideoTranscodeEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Cases.VideoTranscodeJob>());
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<FakeSmsProvider>();
// SmartX (direct-send) is always registered; RoutingSmsProvider decides per message via SMARTX_ALL / SMARTX_KEYS.
builder.Services.AddSmartXSms(config);
builder.Services.AddScoped<SmsWalletService>();
builder.Services.AddScoped<SmsTemplateService>();
builder.Services.AddScoped<SmsOutboundQueueService>();
builder.Services.AddScoped<SmartXSmsProvider>();
builder.Services.AddSingleton<SmsOutboundDispatcher>();
if (config.GetValue("Sms:OutboundDispatcherEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SmsOutboundDispatcher>());
builder.Services.AddSingleton<SmsOutboundCancelledPurge>();
if (config.GetValue("Sms:CancelledPurgeEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SmsOutboundCancelledPurge>());
builder.Services.AddSingleton<Arte.Api.Usage.UsageEventQueue>();
builder.Services.AddSingleton<Arte.Api.Usage.UsageEventWriter>();
if (config.GetValue("Usage:WriterEnabled", true))
    builder.Services.AddHostedService<Arte.Api.Usage.UsageEventWriterService>();
builder.Services.AddSingleton<Arte.Api.Usage.AnalyticsNightlyJob>();
if (config.GetValue("Analytics:JobEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Usage.AnalyticsNightlyJob>());
builder.Services.AddSingleton<Arte.Api.Usage.BackupFreshnessJob>();
if (config.GetValue("Backup:FreshnessEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Usage.BackupFreshnessJob>());
builder.Services.AddSingleton<Arte.Api.Platform.SignupDigestJob>();
if (config.GetValue("Signup:DigestEnabled", true))
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Arte.Api.Platform.SignupDigestJob>());
var smartxKeys = smsOptions.SmartXKeyList().ToHashSet();
var smartxEnabled = smsOptions.SmartXAll || smartxKeys.Count > 0;
if (smsOptions.Provider == "iranpayamak")
{
    builder.Services.AddHttpClient("iranpayamak", c =>
    {
        c.BaseAddress = new Uri(smsOptions.IranPayamak.BaseUrl);
        c.Timeout = TimeSpan.FromSeconds(15);
        c.DefaultRequestHeaders.Add("Api-Key", smsOptions.IranPayamak.ApiKey);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    });
    builder.Services.AddScoped<IranPayamakProvider>(sp =>
        new IranPayamakProvider(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("iranpayamak"),
            sp.GetRequiredService<IOptions<SmsOptions>>(),
            sp.GetRequiredService<SmsTemplateService>(),
            sp.GetRequiredService<ArteDbContext>(),
            sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<ILogger<IranPayamakProvider>>()));
}

// Faraz carries the login code always, and every other message unless it is routed to SmartX.
builder.Services.AddScoped<ISmsProvider>(sp =>
{
    ISmsProvider legacy = smsOptions.Provider switch
    {
        "iranpayamak" => sp.GetRequiredService<IranPayamakProvider>(),
        _ => sp.GetRequiredService<FakeSmsProvider>(),
    };
    ISmsProvider routed = !smartxEnabled
        ? legacy
        : new RoutingSmsProvider(legacy, sp.GetRequiredService<SmartXSmsProvider>(), smartxKeys, smsOptions.SmartXAll);
    // Every send, whichever provider carried it, leaves one row in SmsSendLogs.
    return new LoggingSmsProvider(routed, sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<IClock>(),
        sp.GetRequiredService<ILogger<LoggingSmsProvider>>());
});

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.SigningKey(jwt),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = ArteClaims.UserId,
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimits:GlobalPerMinute", 300), Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("auth", http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimits:AuthPerMinute", 10), Window = TimeSpan.FromMinutes(1),
        }));
    // Token refresh, switching business, logout: not credential guessing, so a looser limit;
    // reloads and several open tabs must not log people out.
    o.AddPolicy("session", http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimits:SessionPerMinute", 60), Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("monitoring", http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("Monitoring:RateLimitPerMinute",
                config.GetValue("RateLimits:MonitoringPerMinute", 60)),
            Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("usage", http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("Usage:RateLimitPerMinute", 60),
            Window = TimeSpan.FromMinutes(1),
        }));
    o.AddPolicy("backup", http =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(http), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("Backup:RateLimitPerMinute", 30),
            Window = TimeSpan.FromMinutes(1),
        }));
});
builder.Services.AddScoped<Arte.Api.Monitoring.MonitoringSummaryService>();

// The API is only reachable through the reverse proxy on the internal Docker network.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// Marketing site (artepersia.com) reads public pricing from this API.
builder.Services.AddCors(o => o.AddPolicy("landing", p => p
    .WithOrigins(
        "https://artepersia.com",
        "https://www.artepersia.com",
        "http://localhost:5174",
        "http://127.0.0.1:5174")
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

app.UseForwardedHeaders();
app.UseCors("landing");
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler(e => e.Run(async http =>
{
    var error = http.Features.Get<IExceptionHandlerFeature>()?.Error;
    var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Errors");
    switch (error)
    {
        case TenantViolationException:
            logger.LogCritical(error, "Tenant isolation violation on {Path}", http.Request.Path);
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            break;
        case BadHttpRequestException bad:
            http.Response.StatusCode = bad.StatusCode;
            break;
        default:
            logger.LogError(error, "Unhandled error on {Path}", http.Request.Path);
            http.Response.StatusCode = StatusCodes.Status500InternalServerError;
            break;
    }
    // Never echo exception details to the client.
    await Results.Problem(statusCode: http.Response.StatusCode, title: "درخواست انجام نشد.").ExecuteAsync(http);
}));
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseMiddleware<Arte.Api.Licensing.LicenseEnforcementMiddleware>();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).DisableRateLimiting();
Arte.Api.Monitoring.MonitoringEndpoints.MapMonitoring(app);
Arte.Api.Usage.UsageEndpoints.MapUsage(app);
Arte.Api.Usage.BackupEndpoints.MapBackups(app);
app.MapAuth();
app.MapOpenMode();
app.MapAccount();
app.MapTenants();
Arte.Api.Tenants.BusinessTypeAdminEndpoints.MapBusinessTypeAdmin(app);
Arte.Api.Tenants.BranchEndpoints.MapBranches(app);
app.MapStaff();
app.MapStaffDocuments();
app.MapCustomers();
app.MapWorkflows();
app.MapCases();
app.MapCaseServices();
app.MapServiceWork();
Arte.Api.Cases.DamageEndpoints.MapDamage(app);
app.MapBilling();
Arte.Api.Billing.StandardCatalogEndpoints.MapStandardCatalog(app);
app.MapAttachments();
app.MapClientErrors();
app.MapOnboarding();
Arte.Api.Tracking.TrackingEndpoints.MapTracking(app);
Arte.Api.Workshop.WorkshopEndpoints.MapWorkshop(app);
Arte.Api.Billing.FinanceEndpoints.MapFinance(app);
Arte.Api.Push.PushEndpoints.MapPush(app);
Arte.Api.Cases.VideoTrashEndpoints.MapVideoTrash(app);
Arte.Api.Surveys.SurveyEndpoints.MapSurveys(app);
// Public, for the sign-in and tracking pages: how to reach Arte support.
app.MapGet("/api/v1/public/info", async (ArteDbContext db, IConfiguration c, CancellationToken ct) =>
{
    var row = await Arte.Api.Platform.PlatformSettingsService.EnsureAsync(db, c, ct);
    return Results.Ok(new
    {
        SupportPhone = Arte.Api.Platform.PlatformSettingsService.ShownPhone(row, c),
        BankCardNumber = string.IsNullOrWhiteSpace(row.BankCardNumber) ? null : row.BankCardNumber,
        BankCardHolderName = string.IsNullOrWhiteSpace(row.BankCardHolderName) ? null : row.BankCardHolderName,
    });
}).AllowAnonymous();
Arte.Api.Licensing.FestivalEndpoints.MapFestival(app);
Arte.Api.Licensing.PublicPricingEndpoints.MapPublicPricing(app);
Arte.Api.Usage.SiteEventsEndpoints.MapSiteEvents(app);
Arte.Api.Licensing.LicenseEndpoints.MapLicensing(app);
Arte.Api.Licensing.LicenseOrderEndpoints.MapLicenseOrders(app);
Arte.Api.Licensing.LicenseCatalogEndpoints.MapLicenseCatalog(app);
Arte.Api.Sms.SmsEndpoints.MapSms(app);
Arte.Api.Sms.SmsChargeEndpoints.MapSmsCharges(app);
Arte.Api.Sms.SmsOrderEndpoints.MapSmsOrders(app);
Arte.Api.Sms.SmsQueueEndpoints.MapSmsQueue(app);
Arte.Api.Sms.SmsBranchQueueEndpoints.MapSmsBranchQueue(app);
Arte.Api.Sms.SmsSendLogEndpoints.MapSmsSendLogs(app);
app.MapReports();
app.MapReportV2();
app.MapStaffPay();

if (config.GetValue("Database:MigrateOnStartup", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
    await db.Database.MigrateAsync();
    // OTP spends central SMS credit. Testing and local Development use the log-only provider,
    // so a fresh database must start with a pool or nobody can sign in.
    if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
    {
        var sms = await db.SmsSettings.SingleAsync(x => x.Id == 1);
        if (sms.CentralBalanceParts < 100_000)
        {
            sms.CentralBalanceParts = 100_000;
            sms.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
    }
}

// One-time data fixes (each runs once; a marker row remembers it so later manual changes are never undone).
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
    await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS \"DataFixes\" (\"Key\" text PRIMARY KEY, \"AppliedAt\" timestamptz NOT NULL DEFAULT now())");
    // Roles v2: existing senior mechanics get the reports permission; existing mechanics may take cars in (cases.intake).
    if (await db.Database.ExecuteSqlRawAsync("INSERT INTO \"DataFixes\" (\"Key\") VALUES ('roles-v2') ON CONFLICT DO NOTHING") > 0)
    {
        await db.Database.ExecuteSqlRawAsync("UPDATE \"Memberships\" SET \"Permissions\" = array_append(\"Permissions\", 'reports.view') WHERE \"Role\" = 'supervisor' AND NOT ('reports.view' = ANY(\"Permissions\"))");
        await db.Database.ExecuteSqlRawAsync("UPDATE \"Memberships\" SET \"Permissions\" = array_append(\"Permissions\", 'cases.intake') WHERE \"Role\" = 'technician' AND NOT ('cases.intake' = ANY(\"Permissions\")) AND NOT ('cases.create' = ANY(\"Permissions\"))");
        app.Logger.LogInformation("Applied data fix roles-v2");
    }
    // Cooler system SMS defaults: clear every branch's custom texts so all shops send the new templates (with WorkshopName).
    if (await db.Database.ExecuteSqlRawAsync("INSERT INTO \"DataFixes\" (\"Key\") VALUES ('sms-templates-v2-reset') ON CONFLICT DO NOTHING") > 0)
    {
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "SmsTemplates"
            SET "DraftText" = NULL, "ApprovedText" = NULL, "ApprovedAt" = NULL, "ApprovedBy" = NULL, "UpdatedAt" = now()
            """);
        app.Logger.LogInformation("Applied data fix sms-templates-v2-reset");
    }
}

// Service prices saved before invoice sync: create/claim primary labor CaseItems (CASE-38 / ARTE-22).
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
    if (await db.Database.ExecuteSqlRawAsync("INSERT INTO \"DataFixes\" (\"Key\") VALUES ('service-invoice-sync-v1') ON CONFLICT DO NOTHING") > 0)
    {
        var clock = scope.ServiceProvider.GetRequiredService<Arte.Core.Common.IClock>();
        var now = clock.UtcNow;
        var tenantIds = await db.Tenants.Select(t => t.Id).ToListAsync();
        var synced = 0;
        foreach (var tenantId in tenantIds)
        {
            await using var tenantScope = app.Services.CreateAsyncScope();
            tenantScope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var tdb = tenantScope.ServiceProvider.GetRequiredService<ArteDbContext>();
            synced += await Arte.Api.Cases.CaseServiceInvoiceSync.BackfillMissingPrimaryLaborAsync(tdb, now, CancellationToken.None);
            await tdb.SaveChangesAsync();
        }
        app.Logger.LogInformation("Applied data fix service-invoice-sync-v1 for {Count} service prices", synced);
    }
}

// Keep every business on the current workflow template (idempotent).
{
    await using var scope = app.Services.CreateAsyncScope();
    var tenantIds = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Tenants.Select(t => t.Id).ToListAsync();
    foreach (var tenantId in tenantIds)
    {
        await using var tenantScope = app.Services.CreateAsyncScope();
        tenantScope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
        var db = tenantScope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId);
        if (await Arte.Core.Workflows.WorkflowUpgrader.UpgradeTenantAsync(db, tenant, CancellationToken.None) > 0)
        {
            await db.SaveChangesAsync();
            app.Logger.LogInformation("Workflow upgraded for tenant {TenantId}", tenantId);
        }
    }
}

// Price list once, and a one-time trial for businesses created before licences existed.
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
    var now = scope.ServiceProvider.GetRequiredService<Arte.Core.Common.IClock>().UtcNow;
    await Arte.Api.Licensing.LicenseService.SeedPlansAsync(db, now, CancellationToken.None);
    await Arte.Api.Licensing.LicenseService.SeedLicenseCatalogAsync(db, now, CancellationToken.None);
    var backfilled = await Arte.Api.Licensing.LicenseService.BackfillAsync(db, now, CancellationToken.None);
    if (backfilled > 0) app.Logger.LogInformation("Granted a starting trial to {Count} existing businesses", backfilled);
    await Arte.Api.Platform.PlatformSettingsService.EnsureAsync(db, config, CancellationToken.None);
    await Arte.Api.Licensing.FestivalService.EnsureAsync(db, now, CancellationToken.None);
}

// Existing survey customers keep media + survey for 12 months. Once only; new sign-ups stay on the free case quota.
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
    if (await db.Database.ExecuteSqlRawAsync("INSERT INTO \"DataFixes\" (\"Key\") VALUES ('license-survey-gift-12m') ON CONFLICT DO NOTHING") > 0)
    {
        var now = scope.ServiceProvider.GetRequiredService<Arte.Core.Common.IClock>().UtcNow;
        var gifted = await Arte.Api.Licensing.LicenseService.BackfillSurveyGiftsAsync(db, now, CancellationToken.None);
        app.Logger.LogInformation("Granted a 12-month survey gift to {Count} branches", gifted);
    }
    // Doc 62 §4.4: shops whose offered services fall outside their type move to multi.
    if (await db.Database.ExecuteSqlRawAsync("INSERT INTO \"DataFixes\" (\"Key\") VALUES ('business-type-multi-mismatch-v1') ON CONFLICT DO NOTHING") > 0)
    {
        var tenants = await db.Tenants.IgnoreQueryFilters([ArteDbContext.TenantFilter]).ToListAsync();
        var n = 0;
        foreach (var t in tenants)
        {
            if (t.OfferedServiceKeys is null || t.OfferedServiceKeys.Length == 0) continue;
            if (!ServiceCatalog.OfferedOutsideBusinessType(t.BusinessType, t.OfferedServiceKeys)) continue;
            t.BusinessType = BusinessTypes.Multi;
            t.OtherActivityText = null;
            n++;
        }
        if (n > 0) await db.SaveChangesAsync();
        app.Logger.LogInformation("Applied data fix business-type-multi-mismatch-v1 for {Count} branches", n);
    }
}

if (!config.GetValue("Auth:OpenMode", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    var revoked = await scope.ServiceProvider.GetRequiredService<TokenService>().RevokeOpenModeSessionsAsync(CancellationToken.None);
    if (revoked > 0) app.Logger.LogWarning("Open mode is off: revoked {Count} open-mode sessions", revoked);
}
else
{
    app.Logger.LogWarning("OPEN MODE IS ON: anyone who opens the site acts as the business owner.");
}

if (args.Length > 0 && args[0] == "set-password")
    return await SetPasswordCommand.RunAsync(app.Services, args);
if (args.Length > 0 && args[0] == "set-admin")
    return await SetAdminCommand.RunAsync(app.Services, args);
if (args.Length > 0 && args[0] == "smartx-test")
    return await SmartXTestCommand.RunAsync(app.Services, args);
if (args.Length > 0 && args[0] == "sms-wallet")
    return await SmsWalletCommand.RunAsync(app.Services, args);

app.Run();
return 0;

static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

public partial class Program;

static class StartupChecks
{
    /// <summary>The key committed in appsettings.Development.json (public). Refused outside development.</summary>
    private const string DevelopmentJwtKey = "6oDXpROXQyEUV7GG0Oy4H2i4ea3uJ5XaP7jYroDSqI4=";

    /// <summary>Refuses to start with missing or weak secrets.</summary>
    public static void Validate(IHostEnvironment env, JwtOptions jwt, OtpOptions otp, SmsOptions sms, string? connectionString, SmartXSmsOptions smartx)
    {
        var problems = new List<string>();
        byte[] key = [];
        try { key = Convert.FromBase64String(jwt.Key); } catch (FormatException) { }
        if (key.Length < 32) problems.Add("Jwt:Key must be base64 of at least 32 random bytes.");
        if (otp.Pepper.Length < 32) problems.Add("Otp:Pepper must be at least 32 characters.");
        // appsettings.Development.json is public (the repository is public): its keys must never sign or hash anything outside development.
        if (!env.IsDevelopment())
        {
            if (jwt.Key == DevelopmentJwtKey) problems.Add("Jwt:Key is the published development key. Generate a new one (deploy/init-env.sh).");
            if (otp.Pepper.StartsWith("development-only", StringComparison.Ordinal)) problems.Add("Otp:Pepper is the published development value. Generate a new one (deploy/init-env.sh).");
        }
        if (string.IsNullOrEmpty(connectionString)) problems.Add("ConnectionStrings:Default is missing.");
        if (env.IsProduction() && sms.Provider == "fake" && !sms.AllowFakeInProduction)
            problems.Add("Sms:Provider is 'fake' in production. Set Sms:AllowFakeInProduction with Sms:FakeAllowedMobiles, or configure a real provider.");
        if (sms.Provider is not ("fake" or "iranpayamak"))
            problems.Add($"Sms:Provider '{sms.Provider}' is unknown (use iranpayamak / Faraz; SmartX is chosen per message with SMARTX_ALL or SMARTX_KEYS).");
        if (sms.SmartXAll || sms.SmartXKeyList().Length > 0)
        {
            // Only when SmartX is actually in use: a missing key must stop the start, not the first customer's SMS.
            try { smartx.Validate(); }
            catch (InvalidOperationException ex) { problems.Add(ex.Message); }
            if (sms.SmartXAll && sms.SmartXKeyList().Length > 0)
                problems.Add("SMARTX_ALL and SMARTX_KEYS are not used together: choose one.");
            foreach (var k in sms.SmartXKeyList().Where(k => SmsTemplates.Find(k) is null))
                problems.Add($"Sms:SmartXKeys has an unknown message key '{k}'.");
            if (sms.SmartXKeyList().Contains(MessageKeys.AuthOtp))
                problems.Add("The login code never goes through SmartX; remove auth.otp from SMARTX_KEYS.");
        }
        if (sms.Provider == "iranpayamak")
        {
            var ip = sms.IranPayamak;
            if (ip.ApiKey.Length < 10) problems.Add("Sms:IranPayamak:ApiKey is missing.");
            if (ip.LineNumber.Length == 0 || !ip.LineNumber.All(char.IsAsciiDigit)) problems.Add("Sms:IranPayamak:LineNumber (digits) is missing.");
            if (!ip.Templates.TryGetValue("auth_otp", out var otpPattern) || string.IsNullOrWhiteSpace(otpPattern))
                problems.Add("Sms:IranPayamak:Templates:auth_otp (pattern code) is missing.");
        }

        if (problems.Count > 0)
            throw new InvalidOperationException("Configuration is not safe to start:\n- " + string.Join("\n- ", problems));
    }
}
