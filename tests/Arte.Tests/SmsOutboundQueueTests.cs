using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Api.Sms.SmartX;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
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

        await using var verify = api.Services.CreateAsyncScope();
        var cancelled = await verify.ServiceProvider.GetRequiredService<ArteDbContext>().SmsOutboundMessages.IgnoreQueryFilters()
            .AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(SmsOutboundStatuses.Cancelled, cancelled.Status);
        Assert.Null(cancelled.DeletedAt);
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

        var (cancelledIds, _) = await queue.CancelAsync([id], Guid.CreateVersion7(), default);
        Assert.Single(cancelledIds);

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

    [Fact]
    public async Task Partial_credit_keeps_remaining_queued_without_burning_attempts()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        await using var scope = api.Services.CreateAsyncScope();
        var provider = NewSmartX(scope);
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();

        Assert.Equal(SmsSendErrors.QueuedNoCredit, (await provider.SendAsync(ShopMsg(tenantId), default)).Error);
        Assert.Equal(SmsSendErrors.QueuedNoCredit, (await provider.SendAsync(ShopMsg(tenantId), default)).Error);

        var ids = await db.SmsOutboundMessages.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId).OrderBy(x => x.CreatedAt).Select(x => x.Id).ToListAsync();
        Assert.Equal(2, ids.Count);

        // Measure one message's part cost from a funded send of a third message, then reset.
        await FundAsync(tenantId, 100);
        var probe = await provider.SendAsync(ShopMsg(tenantId), default);
        Assert.True(probe.Accepted, probe.Error);
        var spent = 100 - await scope.ServiceProvider.GetRequiredService<SmsWalletService>().BranchBalanceAsync(tenantId, default);
        Assert.True(spent >= 1);
        await FundAsync(tenantId, spent); // exactly one message left in the wallet

        // Drain any probe leftover: wallet has `spent` parts — enough for one queued message.
        foreach (var id in ids)
        {
            await db.SmsOutboundMessages.IgnoreQueryFilters()
                .Where(x => x.Id == id)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.Status, SmsOutboundStatuses.Queued)
                    .SetProperty(x => x.NextAttemptAt, Daytime)
                    .SetProperty(x => x.Attempts, 0));
        }

        var claimed = await queue.ClaimDueAsync(10, default);
        Assert.Equal(2, claimed.Count);
        var sent = 0;
        var waiting = 0;
        foreach (var id in claimed)
        {
            var row = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
            var req = new SmsRequest(row.Mobile, row.MessageKey,
                JsonSerializer.Deserialize<Dictionary<string, string>>(row.TokensJson)!,
                row.TenantId,
                row.ExtraJson is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(row.ExtraJson),
                row.CaseId, row.IdempotencyKey, EnqueueIfNoCredit: false);
            var result = await provider.SendAsync(req, default);
            if (result.Accepted)
            {
                await queue.MarkSentAsync(id, result.ProviderMessageId, default);
                sent++;
            }
            else
            {
                await queue.MarkRetryOrFailAsync(id, result.Error, default);
                waiting++;
            }
        }
        Assert.Equal(1, sent);
        Assert.Equal(1, waiting);

        var leftover = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(x => x.TenantId == tenantId && x.Status == SmsOutboundStatuses.Queued);
        Assert.Equal(0, leftover.Attempts);
        Assert.Equal(SmsSendErrors.SkippedNoCredit, leftover.LastError); // EnqueueIfNoCredit=false → skipped, not re-queued

        await FundAsync(tenantId, spent);
        // Charge approve pulses the tenant; FundAsync only tops up the wallet — wake the queue like production.
        await queue.PulseTenantAsync(tenantId, default);
        leftover = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == leftover.Id);
        Assert.Equal(SmsOutboundStatuses.Queued, leftover.Status);
        Assert.True(leftover.NextAttemptAt <= Daytime.AddMinutes(1) || leftover.NextAttemptAt <= DateTimeOffset.UtcNow.AddMinutes(1));

        await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == leftover.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.NextAttemptAt, Daytime));
        var again = await queue.ClaimDueAsync(10, default);
        Assert.Contains(leftover.Id, again);
        var row2 = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == leftover.Id);
        var req2 = new SmsRequest(row2.Mobile, row2.MessageKey,
            JsonSerializer.Deserialize<Dictionary<string, string>>(row2.TokensJson)!,
            row2.TenantId, null, row2.CaseId, row2.IdempotencyKey, EnqueueIfNoCredit: false);
        var second = await provider.SendAsync(req2, default);
        Assert.True(second.Accepted, second.Error);
        await queue.MarkSentAsync(leftover.Id, second.ProviderMessageId, default);
        Assert.Equal(SmsOutboundStatuses.Sent,
            await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == leftover.Id).Select(x => x.Status).SingleAsync());
    }

    [Fact]
    public async Task After_dispatch_timeline_sms_event_marks_sent()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        var created = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "تست صف" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var mobile = ArteApiFactory.NewMobile();
        var idem = $"{caseId:N}:{MessageKeys.CaseReady}";

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = tenantId,
                CaseId = caseId,
                Type = "customer.sms",
                OccurredAt = Daytime,
                Data = JsonSerializer.SerializeToDocument(new { Kind = MessageKeys.CaseReady, Sent = false, Error = SmsSendErrors.QueuedNoCredit }, JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync(default);
            var res = await NewSmartX(scope).SendAsync(ShopMsg(tenantId, idem, mobile) with { CaseId = caseId }, default);
            Assert.Equal(SmsSendErrors.QueuedNoCredit, res.Error);
        }

        await FundAsync(tenantId, 50);
        await using var run = api.Services.CreateAsyncScope();
        run.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
        var db2 = run.ServiceProvider.GetRequiredService<ArteDbContext>();
        var msgId = await db2.SmsOutboundMessages.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.IdempotencyKey == idem)
            .Select(x => x.Id).SingleAsync();
        var dispatcher = run.ServiceProvider.GetRequiredService<SmsOutboundDispatcher>();
        await dispatcher.RunOnceAsync(default);

        var ev = await db2.CaseEvents.AsNoTracking()
            .Where(e => e.CaseId == caseId && e.Type == "customer.sms")
            .OrderByDescending(e => e.OccurredAt)
            .ToListAsync();
        var ready = Assert.Single(ev, e => e.Data!.RootElement.GetProperty("kind").GetString() == MessageKeys.CaseReady);
        Assert.True(ready.Data!.RootElement.GetProperty("sent").GetBoolean());
        Assert.Equal(JsonValueKind.Null, ready.Data.RootElement.GetProperty("error").ValueKind);
        Assert.Equal(SmsOutboundStatuses.Sent,
            await db2.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == msgId).Select(x => x.Status).SingleAsync());
    }

    [Fact]
    public async Task PurgeCancelledOlderThan_hard_deletes_stale_rows()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        await using var scope = api.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        await NewSmartX(scope).SendAsync(ShopMsg(tenantId), default);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var id = await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();
        var by = Guid.CreateVersion7();
        await queue.CancelAsync([id], by, default);
        var old = DateTimeOffset.UtcNow.AddDays(-10);
        await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CancelledAt, old));

        var removed = await queue.PurgeCancelledOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-7), default);
        Assert.Equal(1, removed);
        Assert.False(await db.SmsOutboundMessages.IgnoreQueryFilters().AnyAsync(x => x.Id == id));
    }

    [Fact]
    public async Task Temporary_provider_error_retries_without_immediate_fail()
    {
        var (_, tenantId) = await api.NewBusinessAsync();
        await FundAsync(tenantId, 0);
        await using var scope = api.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await NewSmartX(scope).SendAsync(ShopMsg(tenantId), default);

        var id = await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();
        await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, SmsOutboundStatuses.Sending));

        await queue.MarkRetryOrFailAsync(id, SmsSendErrors.SendFailed, default);
        var row = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(SmsOutboundStatuses.Queued, row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal(SmsSendErrors.SendFailed, row.LastError);

        for (var i = 0; i < SmsOutboundQueueService.MaxAttempts - 1; i++)
        {
            await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == id)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, SmsOutboundStatuses.Sending));
            await queue.MarkRetryOrFailAsync(id, SmsSendErrors.SendFailed, default);
        }
        row = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(SmsOutboundStatuses.Failed, row.Status);
        Assert.Equal(SmsOutboundQueueService.MaxAttempts, row.Attempts);
    }
}
