using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Api.Sms.SmartX;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsOutboundQueueTests(ArteApiFactory api)
{
    private sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset UtcNow => now; }
    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://staging-api.smartx.ir") };
    }
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.RequestUri!.AbsolutePath == "/connect/token")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"access_token\":\"t\",\"expires_in\":3600}", Encoding.UTF8, "application/json"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static readonly DateTimeOffset Daytime = new(2026, 11, 7, 6, 30, 0, TimeSpan.Zero);

    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private static SmsRequest ShopMsg(Guid tenantId, string? idem = null, string? mobile = null) =>
        new(mobile ?? ArteApiFactory.NewMobile(), MessageKeys.CaseReady,
            new Dictionary<string, string> { ["name"] = "رضا", ["shop"] = "مکانیک موتور", ["vehicle"] = "موتور هوندا", ["code"] = "abc234" },
            tenantId, new Dictionary<string, string> { ["CaseCode"] = "CASE-5" },
            CaseId: Guid.CreateVersion7(), IdempotencyKey: idem ?? Guid.CreateVersion7().ToString("N"));

    private async Task FundAsync(Guid tenantId, long branchParts, long free = 1_000)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var wallet = scope.ServiceProvider.GetRequiredService<SmsWalletService>();
        var st = await wallet.StatusAsync(default);
        var current = await wallet.BranchBalanceAsync(tenantId, default);
        await wallet.SyncCentralAsync(st.CommittedParts + branchParts - current + free, "test", null, default);
        if (branchParts != current) await wallet.CreditBranchAsync(tenantId, branchParts - current, null, "test", null, default);
    }

    private SmartXSmsProvider NewSmartX(AsyncServiceScope scope)
    {
        var wallet = scope.ServiceProvider.GetRequiredService<SmsWalletService>();
        var templates = scope.ServiceProvider.GetRequiredService<SmsTemplateService>();
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var http = new Handler();
        var o = new SmartXSmsOptions { ClientId = "id", ClientSecret = "secret", TenantId = "1", SenderNumber = "989982008609", MaxAttempts = 1, RetryBaseDelaySeconds = 1 };
        var opts = Options.Create(o);
        var factory = new Factory(http);
        var client = new SmartXSmsClient(factory, new SmartXTokenProvider(factory, opts), new InMemorySmsBatchLog(), opts, NullLogger<SmartXSmsClient>.Instance);
        return new SmartXSmsProvider(client, wallet, templates, queue, db, new FixedClock(Daytime), opts, NullLogger<SmartXSmsProvider>.Instance);
    }

    [Fact]
    public async Task Shop_message_without_credit_is_queued_otp_is_not()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);

        await using var scope = api.Services.CreateAsyncScope();
        var provider = NewSmartX(scope);

        var shop = await provider.SendAsync(ShopMsg(tenantId), default);
        Assert.Equal(SmsSendErrors.QueuedNoCredit, shop.Error);

        var otp = await provider.SendAsync(
            new SmsRequest("09121234567", MessageKeys.AuthOtp, new Dictionary<string, string> { ["code"] = "111111" }, tenantId),
            default);
        Assert.Equal(SmartXSmsProvider.OtpNotViaSmartX, otp.Error);

        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.SmsOutboundMessages.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId));
        Assert.Equal(0, await db.SmsOutboundMessages.IgnoreQueryFilters().CountAsync(x => x.MessageKey == MessageKeys.AuthOtp));
    }

    [Fact]
    public async Task After_credit_dispatcher_sends_queued_message_without_duplicate()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        var idem = $"once-{Guid.CreateVersion7():N}";

        var mobile = ArteApiFactory.NewMobile();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var res = await NewSmartX(scope).SendAsync(ShopMsg(tenantId, idem, mobile), default);
            Assert.Equal(SmsSendErrors.QueuedNoCredit, res.Error);
        }

        await FundAsync(tenantId, 50);

        await using var run = api.Services.CreateAsyncScope();
        var db = run.ServiceProvider.GetRequiredService<ArteDbContext>();
        var msgId = await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();

        var dispatcher = run.ServiceProvider.GetRequiredService<SmsOutboundDispatcher>();
        await dispatcher.RunOnceAsync(default);
        var after = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == msgId);
        Assert.Equal(SmsOutboundStatuses.Sent, after.Status);
        Assert.Equal(1, api.Sms.Keys.GetValueOrDefault(mobile)?.Count(k => k == MessageKeys.CaseReady) ?? 0);

        await dispatcher.RunOnceAsync(default);
        var again = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == msgId);
        Assert.Equal(SmsOutboundStatuses.Sent, again.Status);
        Assert.Equal(1, api.Sms.Keys.GetValueOrDefault(mobile)?.Count(k => k == MessageKeys.CaseReady) ?? 0);
    }

    [Fact]
    public async Task Admin_can_cancel_queued_only_and_non_admin_is_forbidden()
    {
        var (shop, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        await using (var scope = api.Services.CreateAsyncScope())
            await NewSmartX(scope).SendAsync(ShopMsg(tenantId), default);

        await using var s = api.Services.CreateAsyncScope();
        var id = await s.ServiceProvider.GetRequiredService<ArteDbContext>().SmsOutboundMessages
            .IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await shop.GetAsync("/api/v1/admin/sms/queue")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await shop.GetAsync("/api/v1/admin/sms/queue/summary")).StatusCode);

        using var admin = await AdminAsync();
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/sms/queue");
        Assert.True(list.GetArrayLength() >= 1);

        var cancel = await admin.PostAsJsonAsync("/api/v1/admin/sms/queue/cancel", new { ids = new[] { id } });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var body = await cancel.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("cancelled").GetInt32());

        var again = await admin.PostAsJsonAsync("/api/v1/admin/sms/queue/cancel", new { ids = new[] { id } });
        var againBody = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, againBody.GetProperty("cancelled").GetInt32());
        Assert.Equal(1, againBody.GetProperty("skipped").GetInt32());
    }

    [Fact]
    public async Task Cancel_vs_claim_race_leaves_cancelled_unsent()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        await using var scope = api.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        await NewSmartX(scope).SendAsync(ShopMsg(tenantId), default);

        var id = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsOutboundMessages
            .IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();

        var (cancelled, _) = await queue.CancelAsync([id], Guid.CreateVersion7(), default);
        Assert.Equal(1, cancelled);

        var claimed = await queue.ClaimDueAsync(10, default);
        Assert.DoesNotContain(id, claimed);
    }

    [Fact]
    public async Task Other_tenant_rows_are_isolated_in_admin_filter()
    {
        var (_, a) = await api.NewBusinessAsync();
        var (_, b) = await api.NewBusinessAsync();
        await FundAsync(a, 0);
        await FundAsync(b, 0);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var provider = NewSmartX(scope);
            await provider.SendAsync(ShopMsg(a), default);
            await provider.SendAsync(ShopMsg(b), default);
        }

        using var admin = await AdminAsync();
        var onlyA = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/queue?tenantId={a}");
        Assert.All(onlyA.EnumerateArray(), row => Assert.Equal(a, row.GetProperty("tenantId").GetGuid()));
    }
}
