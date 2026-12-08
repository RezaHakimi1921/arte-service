using System.Net;
using System.Text;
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
public sealed class SmsSendLogTests(ArteApiFactory api)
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
    private sealed class StubProvider(SmsSendResult result) : ISmsProvider
    {
        public string Name => "stub";
        public Task<SmsSendResult> SendTemplateAsync(string mobile, string messageKey, IReadOnlyDictionary<string, string> tokens, CancellationToken ct) =>
            Task.FromResult(result);
    }
    private sealed class BrokenScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("no scope");
    }

    private static readonly DateTimeOffset Daytime = new(2026, 11, 7, 6, 30, 0, TimeSpan.Zero);

    private SmartXSmsProvider NewSmartX(AsyncServiceScope scope)
    {
        var sp = scope.ServiceProvider;
        var o = new SmartXSmsOptions { ClientId = "id", ClientSecret = "secret", TenantId = "1", SenderNumber = "989982008609", MaxAttempts = 1, RetryBaseDelaySeconds = 1 };
        var opts = Options.Create(o);
        var factory = new Factory(new Handler());
        var client = new SmartXSmsClient(factory, new SmartXTokenProvider(factory, opts), new InMemorySmsBatchLog(), opts, NullLogger<SmartXSmsClient>.Instance);
        return new SmartXSmsProvider(client, sp.GetRequiredService<SmsWalletService>(), sp.GetRequiredService<SmsTemplateService>(),
            sp.GetRequiredService<SmsOutboundQueueService>(), sp.GetRequiredService<ArteDbContext>(), new FixedClock(Daytime), opts,
            NullLogger<SmartXSmsProvider>.Instance);
    }

    private LoggingSmsProvider Logging(ISmsProvider inner) =>
        new(inner, api.Services.GetRequiredService<IServiceScopeFactory>(), new FixedClock(Daytime), NullLogger<LoggingSmsProvider>.Instance);

    private static SmsRequest ShopMsg(Guid tenantId, string mobile, Guid? outbound = null) =>
        new(mobile, MessageKeys.CaseReady,
            new Dictionary<string, string> { ["name"] = "رضا", ["shop"] = "مکانیک موتور", ["vehicle"] = "موتور هوندا", ["code"] = "abc234" },
            tenantId, new Dictionary<string, string> { ["CaseCode"] = "CASE-5" },
            CaseId: Guid.CreateVersion7(), IdempotencyKey: Guid.CreateVersion7().ToString("N"), OutboundMessageId: outbound);

    private async Task FundAsync(Guid tenantId, long branchParts)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var wallet = scope.ServiceProvider.GetRequiredService<SmsWalletService>();
        var st = await wallet.StatusAsync(default);
        var current = await wallet.BranchBalanceAsync(tenantId, default);
        await wallet.SyncCentralAsync(st.CommittedParts + branchParts - current + 1_000, "test", null, default);
        if (branchParts != current) await wallet.CreditBranchAsync(tenantId, branchParts - current, null, "test", null, default);
    }

    private async Task<List<SmsSendLog>> RowsAsync(Func<SmsSendLog, bool> where)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var all = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsSendLogs.AsNoTracking().ToListAsync();
        return all.Where(where).ToList();
    }

    [Fact]
    public async Task Accepted_shop_message_leaves_one_sent_row_with_text_parts_and_ledger_link()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 50);
        var mobile = ArteApiFactory.NewMobile();

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var res = await Logging(NewSmartX(scope)).SendAsync(ShopMsg(tenantId, mobile), default);
            Assert.True(res.Accepted);
        }

        var row = Assert.Single(await RowsAsync(x => x.TenantId == tenantId));
        Assert.Equal(SmsSendLogStatuses.Sent, row.Status);
        Assert.Equal("smartx", row.Provider);
        Assert.Equal(mobile, row.Mobile);
        Assert.True(row.Parts >= 1);
        Assert.False(string.IsNullOrWhiteSpace(row.BodyText));
        Assert.True(row.BodyText!.Length <= SmsSendLog.MaxBody);
        Assert.NotNull(row.LedgerEntryId);
        Assert.NotNull(row.CaseId);

        await using var check = api.Services.CreateAsyncScope();
        var ledger = await check.ServiceProvider.GetRequiredService<ArteDbContext>().SmsLedger.AsNoTracking()
            .SingleAsync(x => x.Id == row.LedgerEntryId);
        Assert.Equal(-row.Parts, ledger.Parts);
        Assert.Equal(tenantId, ledger.TenantId);
    }

    [Fact]
    public async Task Message_without_credit_is_logged_as_queued_with_no_parts()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var res = await Logging(NewSmartX(scope)).SendAsync(ShopMsg(tenantId, ArteApiFactory.NewMobile()), default);
            Assert.Equal(SmsSendErrors.QueuedNoCredit, res.Error);
        }

        var row = Assert.Single(await RowsAsync(x => x.TenantId == tenantId));
        Assert.Equal(SmsSendLogStatuses.Queued, row.Status);
        Assert.Equal(0, row.Parts);
        Assert.Equal(SmsSendErrors.QueuedNoCredit, row.Error);
    }

    [Fact]
    public async Task Login_code_is_logged_with_masked_mobile_and_no_code_in_the_text()
    {
        var mobile = "09121234567";
        var code = "482913";
        var inner = new StubProvider(new SmsSendResult(true, "id-1", null));

        await Logging(inner).SendTemplateAsync(mobile, MessageKeys.AuthOtp, new Dictionary<string, string> { ["code"] = code }, default);

        var row = Assert.Single(await RowsAsync(x => x.MessageKey == MessageKeys.AuthOtp && x.Mobile == "0912***4567"));
        Assert.Null(row.TenantId);
        Assert.Equal(SmsSendLogStatuses.Sent, row.Status);
        Assert.True(row.Parts >= 1);
        Assert.DoesNotContain(code, row.BodyText);
        Assert.DoesNotContain(mobile, row.Mobile);
    }

    [Fact]
    public async Task Text_longer_than_2000_characters_is_cut()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        var inner = new StubProvider(new SmsSendResult(true, "id-2", null, 3, "stub", new string('ا', 3000)));

        await Logging(inner).SendAsync(ShopMsg(tenantId, ArteApiFactory.NewMobile()), default);

        var row = Assert.Single(await RowsAsync(x => x.TenantId == tenantId));
        Assert.Equal(SmsSendLog.MaxBody, row.BodyText!.Length);
    }

    [Fact]
    public async Task Failed_retry_from_the_queue_adds_no_row_but_a_sent_one_does()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        var queueRow = Guid.CreateVersion7();

        await Logging(new StubProvider(new SmsSendResult(false, null, SmsSendErrors.OutsideHours)))
            .SendAsync(ShopMsg(tenantId, ArteApiFactory.NewMobile(), queueRow), default);
        Assert.Empty(await RowsAsync(x => x.TenantId == tenantId));

        await Logging(new StubProvider(new SmsSendResult(true, "id-3", null, 1, "stub", "متن")))
            .SendAsync(ShopMsg(tenantId, ArteApiFactory.NewMobile(), queueRow), default);
        var row = Assert.Single(await RowsAsync(x => x.TenantId == tenantId));
        Assert.Equal(queueRow, row.OutboundMessageId);
        Assert.Equal(SmsSendLogStatuses.Sent, row.Status);
    }

    [Theory]
    [InlineData(SmsSendErrors.OutsideHours, SmsSendLogStatuses.Skipped)]
    [InlineData(SmsSendErrors.SkippedNoCredit, SmsSendLogStatuses.Skipped)]
    [InlineData(SmsSendErrors.NotApproved, SmsSendLogStatuses.Skipped)]
    [InlineData("smartx_not_accepted", SmsSendLogStatuses.Failed)]
    [InlineData("unreachable", SmsSendLogStatuses.Failed)]
    public void Errors_map_to_log_statuses(string error, string expected) =>
        Assert.Equal(expected, LoggingSmsProvider.StatusOf(new SmsSendResult(false, null, error)));

    [Fact]
    public async Task A_log_write_failure_does_not_change_the_send_result()
    {
        var inner = new StubProvider(new SmsSendResult(true, "id-4", null));
        var provider = new LoggingSmsProvider(inner, new BrokenScopes(), new FixedClock(Daytime), NullLogger<LoggingSmsProvider>.Instance);

        var res = await provider.SendAsync(ShopMsg(Guid.CreateVersion7(), ArteApiFactory.NewMobile()), default);

        Assert.True(res.Accepted);
        Assert.Equal("id-4", res.ProviderMessageId);
    }
}
