using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsChargeRequestTests(ArteApiFactory api)
{
    // Minimal JPEG (SOI + EOI) accepted by AttachmentEndpoints.Sniff; trailing bytes unique per call
    // so ReceiptSha256 does not collide across tests after a prior approve.
    private static byte[] UniqueJpeg() => [0xFF, 0xD8, 0xFF, 0xD9, 0x00, 0x01, 0x02, (byte)Random.Shared.Next(1, 255), (byte)Random.Shared.Next(0, 255)];
    private static readonly byte[] NotImage = [0x00, 0x01, 0x02, 0x03];

    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private static MultipartFormDataContent ReceiptForm(string packageCode, int quantity, byte[] bytes, string name = "r.jpg")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", name);
        form.Add(new StringContent(packageCode), "packageCode");
        form.Add(new StringContent(quantity.ToString()), "quantity");
        return form;
    }

    private static async Task EnsureCentralHeadroomAsync(IServiceProvider sp, Guid tenantId, long partsNeeded)
    {
        var wallet = sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>();
        var st = await wallet.StatusAsync(default);
        var current = await wallet.BranchBalanceAsync(tenantId, default);
        var needCentral = st.CommittedParts - current + partsNeeded + 100;
        if (st.CentralParts < needCentral)
            await wallet.SyncCentralAsync(needCentral, "test headroom", null, default);
    }

    [Fact]
    public async Task Creating_a_charge_request_does_not_credit_the_wallet()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var wallet = scope.ServiceProvider.GetRequiredService<Arte.Api.Sms.SmsWalletService>();
            await wallet.SyncCentralAsync(10_000, "seed", null, default);
        }
        var before = await client.GetFromJsonAsync<JsonElement>("/api/v1/sms/wallet");
        var beforeParts = before.GetProperty("parts").GetInt64();

        using var form = ReceiptForm("pkg_100k", 1, UniqueJpeg());
        var res = await client.PostAsync("/api/v1/sms/charge-requests", form);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var after = await client.GetFromJsonAsync<JsonElement>("/api/v1/sms/wallet");
        Assert.Equal(beforeParts, after.GetProperty("parts").GetInt64());

        await using var check = api.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<ArteDbContext>();
        var row = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        Assert.Equal(SmsChargeRequestStates.Pending, row.Status);
        Assert.True(row.Parts >= 1);
    }

    [Fact]
    public async Task Admin_can_reject_without_crediting()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using (var form = ReceiptForm("pkg_500k", 1, UniqueJpeg()))
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var id = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsChargeRequests
            .IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();
        var before = await scope.ServiceProvider.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);

        using var admin = await AdminAsync();
        var reject = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{id}/reject", new { note = "ناقص" });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        var after = await scope.ServiceProvider.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);
        Assert.Equal(before, after);
        var row = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsChargeRequests
            .IgnoreQueryFilters().SingleAsync(x => x.Id == id);
        Assert.Equal(SmsChargeRequestStates.Rejected, row.Status);
        Assert.Equal("ناقص", row.ReviewNote);
        Assert.NotNull(row.ReviewedBy);
        Assert.NotNull(row.ReviewedAt);
    }

    [Fact]
    public async Task Admin_approve_credits_once_and_second_approve_is_conflict()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using (var form = ReceiptForm("pkg_100k", 1, UniqueJpeg()))
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var row = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        await EnsureCentralHeadroomAsync(sp, tenantId, row.Parts);
        var before = await sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);

        using var admin = await AdminAsync();
        var ok = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{row.Id}/approve", new { note = "اوکی" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var mid = await sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);
        Assert.Equal(before + row.Parts, mid);

        var again = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{row.Id}/approve", new { note = "دوباره" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var end = await sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);
        Assert.Equal(mid, end);
        Assert.Equal(SmsChargeRequestStates.Approved,
            await db.SmsChargeRequests.IgnoreQueryFilters().Where(x => x.Id == row.Id).Select(x => x.Status).SingleAsync());
    }

    [Fact]
    public async Task Non_admin_cannot_list_or_approve_charge_requests()
    {
        var (client, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/sms/charge-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{Guid.CreateVersion7()}/approve", new { })).StatusCode);
    }

    [Fact]
    public async Task Other_tenant_cannot_read_receipt()
    {
        var (a, tenantA) = await api.NewBusinessAsync();
        using (var form = ReceiptForm("pkg_100k", 1, UniqueJpeg()))
            Assert.Equal(HttpStatusCode.Created, (await a.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var id = await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsChargeRequests
            .IgnoreQueryFilters().Where(x => x.TenantId == tenantA).Select(x => x.Id).SingleAsync();

        var (b, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync($"/api/v1/sms/charge-requests/{id}/receipt")).StatusCode);

        var mine = await a.GetAsync($"/api/v1/sms/charge-requests/{id}/receipt");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal("image/jpeg", mine.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Invalid_receipt_bytes_are_rejected()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using var form = ReceiptForm("pkg_100k", 1, NotImage, "x.bin");
        var res = await client.PostAsync("/api/v1/sms/charge-requests", form);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ArteDbContext>().SmsChargeRequests
            .IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId));
    }

    [Fact]
    public async Task Approve_resume_after_credit_does_not_double_credit()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using (var form = ReceiptForm("pkg_100k", 1, UniqueJpeg()))
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var wallet = sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>();
        var row = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        await EnsureCentralHeadroomAsync(sp, tenantId, row.Parts);
        var before = await wallet.BranchBalanceAsync(tenantId, default);

        // Simulate crash: credit succeeded and request left in approving with ledger linked (or only marker).
        var (_, ledgerId) = await wallet.CreditBranchForChargeRequestAsync(tenantId, row.Parts, row.AmountRial, row.Id, null, default);
        await db.SmsChargeRequests.IgnoreQueryFilters().Where(x => x.Id == row.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsChargeRequestStates.Approving)
                .SetProperty(x => x.LedgerEntryId, ledgerId));

        var mid = await wallet.BranchBalanceAsync(tenantId, default);
        Assert.Equal(before + row.Parts, mid);

        using var admin = await AdminAsync();
        var resume = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{row.Id}/approve", new { note = "ادامه" });
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);

        Assert.Equal(mid, await wallet.BranchBalanceAsync(tenantId, default));
        var final = await db.SmsChargeRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == row.Id);
        Assert.Equal(SmsChargeRequestStates.Approved, final.Status);
        Assert.Equal(ledgerId, final.LedgerEntryId);

        var credits = await db.SmsLedger.AsNoTracking()
            .CountAsync(l => l.TenantId == tenantId && l.Kind == SmsLedgerKinds.Credit
                && l.Note == Arte.Api.Sms.SmsWalletService.ChargeRequestLedgerNote(row.Id));
        Assert.Equal(1, credits);

        var again = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{row.Id}/approve", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(mid, await wallet.BranchBalanceAsync(tenantId, default));
    }

    [Fact]
    public async Task Approve_retry_after_credit_without_link_uses_ledger_marker()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using (var form = ReceiptForm("pkg_100k", 1, UniqueJpeg()))
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var wallet = sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>();
        var row = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        await EnsureCentralHeadroomAsync(sp, tenantId, row.Parts);
        var before = await wallet.BranchBalanceAsync(tenantId, default);

        // Crash after credit, before LedgerEntryId was written on the request.
        var (_, ledgerId) = await wallet.CreditBranchForChargeRequestAsync(tenantId, row.Parts, row.AmountRial, row.Id, null, default);
        await db.SmsChargeRequests.IgnoreQueryFilters().Where(x => x.Id == row.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Status, SmsChargeRequestStates.Approving)
                .SetProperty(x => x.LedgerEntryId, (Guid?)null));

        using var admin = await AdminAsync();
        var resume = await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{row.Id}/approve", new { });
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);

        Assert.Equal(before + row.Parts, await wallet.BranchBalanceAsync(tenantId, default));
        var final = await db.SmsChargeRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == row.Id);
        Assert.Equal(SmsChargeRequestStates.Approved, final.Status);
        Assert.Equal(ledgerId, final.LedgerEntryId);
    }
}
