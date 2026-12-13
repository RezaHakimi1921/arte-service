using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsBranchQueueTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task QueueOneAsync(Guid tenantId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var wallet = scope.ServiceProvider.GetRequiredService<SmsWalletService>();
        var st = await wallet.StatusAsync(default);
        await wallet.SyncCentralAsync(st.CommittedParts + 100, "test", null, default);
        await wallet.CreditBranchAsync(tenantId, 0, null, "test", null, default);
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        await queue.EnqueueAsync(
            new SmsRequest(ArteApiFactory.NewMobile(), MessageKeys.CaseReady,
                new Dictionary<string, string> { ["name"] = "م", ["shop"] = "ش", ["vehicle"] = "م", ["code"] = "x" },
                tenantId, null, CaseId: Guid.CreateVersion7(), IdempotencyKey: Guid.CreateVersion7().ToString("N")),
            default);
    }

    private async Task<long> SalePriceAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<SmsWalletService>().StatusAsync(default)).SalePricePerPartRial;
    }

    private async Task SetBranchPartsAsync(Guid tenantId, long parts)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var wallet = scope.ServiceProvider.GetRequiredService<SmsWalletService>();
        var current = await wallet.BranchBalanceAsync(tenantId, default);
        if (current != parts)
            await wallet.CreditBranchAsync(tenantId, parts - current, null, "test", null, default);
    }

    [Fact]
    public async Task Owner_sees_summary_queue_and_supervisor_too_technician_forbidden()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await QueueOneAsync(tenantId);

        var summary = await Json(await owner.GetAsync("/api/v1/sms/queue/summary"));
        Assert.True(summary.GetProperty("queued").GetInt32() >= 1);
        Assert.Equal("empty", summary.GetProperty("alert").GetString());

        var list = await Json(await owner.GetAsync("/api/v1/sms/queue"));
        Assert.True(list.GetArrayLength() >= 1);
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("mobileMasked").GetString()!.Contains("***"));

        var supMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = supMobile, role = "supervisor", displayName = "ارشد" }));
        var (supervisor, _) = await api.LoginAsync(supMobile);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync("/api/v1/sms/queue/summary")).StatusCode);

        var techMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }));
        var (tech, _) = await api.LoginAsync(techMobile);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/sms/queue")).StatusCode);
    }

    [Fact]
    public async Task Wallet_readable_for_owner_supervisor_and_settings_manage()
    {
        var (owner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/sms/wallet")).StatusCode);

        var supMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = supMobile, role = "supervisor" }));
        var (supervisor, _) = await api.LoginAsync(supMobile);
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync("/api/v1/sms/wallet")).StatusCode);

        var techMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }));
        var (tech, _) = await api.LoginAsync(techMobile);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/sms/wallet")).StatusCode);
    }

    [Fact]
    public async Task Summary_alert_follows_wallet_thresholds()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var sale = await SalePriceAsync();
        Assert.True(sale > 0);

        await SetBranchPartsAsync(tenantId, 0);
        Assert.Equal("empty", (await Json(await owner.GetAsync("/api/v1/sms/queue/summary"))).GetProperty("alert").GetString());

        await SetBranchPartsAsync(tenantId, 1);
        Assert.Equal("low", (await Json(await owner.GetAsync("/api/v1/sms/queue/summary"))).GetProperty("alert").GetString());

        var rich = (SmsBranchQueueEndpoints.LowBalanceRial + sale - 1) / sale;
        await SetBranchPartsAsync(tenantId, rich);
        Assert.Equal("none", (await Json(await owner.GetAsync("/api/v1/sms/queue/summary"))).GetProperty("alert").GetString());
    }

    [Fact]
    public async Task Cancel_keeps_row_visible_then_purge_hard_deletes()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await QueueOneAsync(tenantId);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var id = await db.SmsOutboundMessages.Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();

        var cancel = await Json(await owner.PostAsJsonAsync("/api/v1/sms/queue/cancel", new { ids = new[] { id } }));
        Assert.Equal(1, cancel.GetProperty("cancelled").GetInt32());

        var row = await db.SmsOutboundMessages.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(SmsOutboundStatuses.Cancelled, row.Status);
        Assert.Null(row.DeletedAt);
        Assert.NotNull(row.CancelledBy);

        var cancelled = await Json(await owner.GetAsync("/api/v1/sms/queue/cancelled"));
        Assert.Contains(cancelled.EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);

        var purgeAt = DateTimeOffset.UtcNow.AddDays(-8);
        await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.CancelledAt, purgeAt));

        var purger = api.Services.GetRequiredService<SmsOutboundCancelledPurge>();
        var removed = await purger.RunOnceAsync(default, DateTimeOffset.UtcNow);
        Assert.True(removed >= 1);
        Assert.False(await db.SmsOutboundMessages.IgnoreQueryFilters().AnyAsync(x => x.Id == id));
    }

    [Fact]
    public async Task Other_tenant_cannot_cancel_foreign_ids()
    {
        var (ownerA, tenantA) = await api.NewBusinessAsync();
        var (ownerB, _) = await api.NewBusinessAsync();
        await QueueOneAsync(tenantA);
        await using var scope = api.Services.CreateAsyncScope();
        var id = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsOutboundMessages
            .Where(x => x.TenantId == tenantA).Select(x => x.Id).SingleAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.PostAsJsonAsync("/api/v1/sms/queue/cancel", new { ids = new[] { id } })).StatusCode);
        Assert.Equal(SmsOutboundStatuses.Queued,
            await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsOutboundMessages.IgnoreQueryFilters()
                .Where(x => x.Id == id).Select(x => x.Status).SingleAsync());
    }
}