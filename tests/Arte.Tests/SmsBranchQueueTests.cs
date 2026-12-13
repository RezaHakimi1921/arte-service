using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Arte.Core.Tenancy;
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
        var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
        await queue.EnqueueAsync(
            new SmsRequest(ArteApiFactory.NewMobile(), MessageKeys.CaseReady,
                new Dictionary<string, string> { ["name"] = "م", ["shop"] = "ش", ["vehicle"] = "م", ["code"] = "x" },
                tenantId, null, CaseId: null, IdempotencyKey: Guid.CreateVersion7().ToString("N")),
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
        await SetBranchPartsAsync(tenantId, 0);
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
        var id = await db.SmsOutboundMessages.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.Status == SmsOutboundStatuses.Queued)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x.Id).FirstAsync();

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
    public async Task Cancel_sets_timeline_queue_cancelled_and_cancelled_by_name()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await SetBranchPartsAsync(tenantId, 0);
        var caseMobile = ArteApiFactory.NewMobile();
        var created = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = caseMobile, request = "تست صف" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var messageKey = MessageKeys.CaseReady;
        var idem = $"{caseId:N}:{messageKey}";

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
            await queue.EnqueueAsync(
                new SmsRequest(caseMobile, messageKey,
                    new Dictionary<string, string> { ["name"] = "م", ["shop"] = "ش", ["vehicle"] = "م", ["code"] = "x" },
                    tenantId, null, caseId, idem),
                default);
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = tenantId,
                CaseId = caseId,
                Type = "customer.sms",
                OccurredAt = DateTimeOffset.UtcNow,
                Data = JsonSerializer.SerializeToDocument(new { Kind = messageKey, Sent = false, Error = SmsSendErrors.QueuedNoCredit }, JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync(default);
        }

        Guid outboundId;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            outboundId = await db.SmsOutboundMessages.IgnoreQueryFilters()
                .Where(x => x.TenantId == tenantId && x.IdempotencyKey == idem)
                .Select(x => x.Id).SingleAsync();
        }

        await Json(await owner.PostAsJsonAsync("/api/v1/sms/queue/cancel", new { ids = new[] { outboundId } }));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var ev = await db.CaseEvents.AsNoTracking()
                .Where(e => e.CaseId == caseId && e.Type == "customer.sms")
                .OrderByDescending(e => e.OccurredAt)
                .FirstAsync();
            Assert.Equal(SmsSendErrors.QueueCancelled, ev.Data!.RootElement.GetProperty("error").GetString());
            Assert.False(ev.Data.RootElement.GetProperty("sent").GetBoolean());
        }

        var cancelled = await Json(await owner.GetAsync("/api/v1/sms/queue/cancelled"));
        var row = Assert.Single(cancelled.EnumerateArray(), r => r.GetProperty("id").GetGuid() == outboundId);
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("cancelledByName").GetString()));
    }

    [Fact]
    public async Task Resend_cancelled_with_credit_marks_timeline_sent()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await SetBranchPartsAsync(tenantId, 0);
        var caseMobile = ArteApiFactory.NewMobile();
        var created = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = caseMobile, request = "تست ارسال مجدد" });
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var messageKey = MessageKeys.CaseReady;
        var idem = $"{caseId:N}:{messageKey}";

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
            await queue.EnqueueAsync(
                new SmsRequest(caseMobile, messageKey,
                    new Dictionary<string, string> { ["name"] = "م", ["shop"] = "ش", ["vehicle"] = "م", ["code"] = "x" },
                    tenantId, null, caseId, idem),
                default);
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = tenantId,
                CaseId = caseId,
                Type = "customer.sms",
                OccurredAt = DateTimeOffset.UtcNow,
                Data = JsonSerializer.SerializeToDocument(new { Kind = messageKey, Sent = false, Error = SmsSendErrors.QueueCancelled }, JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync(default);
            var outboundId = await db.SmsOutboundMessages.IgnoreQueryFilters().Where(x => x.IdempotencyKey == idem).Select(x => x.Id).SingleAsync();
            await queue.CancelAsync([outboundId], Guid.CreateVersion7(), default);
            await queue.PatchCaseSmsTimelineAfterCancelAsync([outboundId], default);
        }

        await SetBranchPartsAsync(tenantId, 50);
        var resend = await Json(await owner.PostAsJsonAsync("/api/v1/sms/queue/resend", new { caseId, messageKey }));
        Assert.True(resend.GetProperty("accepted").GetBoolean(), resend.ToString());

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var ev = await db.CaseEvents.AsNoTracking()
                .Where(e => e.CaseId == caseId && e.Type == "customer.sms")
                .OrderByDescending(e => e.OccurredAt)
                .FirstAsync();
            Assert.True(ev.Data!.RootElement.GetProperty("sent").GetBoolean());
            Assert.Equal(JsonValueKind.Null, ev.Data.RootElement.GetProperty("error").ValueKind);
        }
    }

    [Fact]
    public async Task Case_detail_repairs_timeline_when_queue_row_already_cancelled()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await SetBranchPartsAsync(tenantId, 0);
        var caseMobile = ArteApiFactory.NewMobile();
        var created = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = caseMobile, request = "تست ترمیم" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var messageKey = MessageKeys.CaseReady;
        var idem = $"{caseId:N}:{messageKey}:repair";

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var queue = scope.ServiceProvider.GetRequiredService<SmsOutboundQueueService>();
            await queue.EnqueueAsync(
                new SmsRequest(caseMobile, messageKey,
                    new Dictionary<string, string> { ["name"] = "م", ["shop"] = "ش", ["vehicle"] = "م", ["code"] = "x" },
                    tenantId, null, caseId, idem),
                default);
            db.CaseEvents.Add(new CaseEvent
            {
                TenantId = tenantId,
                CaseId = caseId,
                Type = "customer.sms",
                OccurredAt = DateTimeOffset.UtcNow,
                Data = JsonSerializer.SerializeToDocument(new { Kind = messageKey, Sent = false, Error = SmsSendErrors.QueuedNoCredit }, JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync(default);
            var outboundId = await db.SmsOutboundMessages.IgnoreQueryFilters()
                .Where(x => x.IdempotencyKey == idem).Select(x => x.Id).SingleAsync();
            // Cancel without timeline patch — simulates older / raced cancel.
            await queue.CancelAsync([outboundId], Guid.CreateVersion7(), default);
        }

        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        var sms = detail.GetProperty("timeline").EnumerateArray()
            .First(e => e.GetProperty("type").GetString() == "customer.sms"
                        && e.GetProperty("data").GetProperty("kind").GetString() == messageKey);
        Assert.Equal(SmsSendErrors.QueueCancelled, sms.GetProperty("data").GetProperty("error").GetString());
        Assert.False(sms.GetProperty("data").GetProperty("sent").GetBoolean());
    }

    [Fact]
    public async Task Other_tenant_cannot_cancel_foreign_ids()
    {
        var (ownerA, tenantA) = await api.NewBusinessAsync();
        var (ownerB, _) = await api.NewBusinessAsync();
        await QueueOneAsync(tenantA);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var id = await db.SmsOutboundMessages.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantA && x.Status == SmsOutboundStatuses.Queued)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => x.Id).FirstAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.PostAsJsonAsync("/api/v1/sms/queue/cancel", new { ids = new[] { id } })).StatusCode);
        Assert.Equal(SmsOutboundStatuses.Queued,
            await db.SmsOutboundMessages.IgnoreQueryFilters()
                .Where(x => x.Id == id).Select(x => x.Status).SingleAsync());
    }
}