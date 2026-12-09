using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsOrderTests(ArteApiFactory api)
{
    private static byte[] UniqueJpeg() =>
        [0xFF, 0xD8, 0xFF, 0xD9, 0x00, 0x01, 0x02, (byte)Random.Shared.Next(1, 255), (byte)Random.Shared.Next(0, 255)];

    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private static MultipartFormDataContent ReceiptForm(long amountRials, byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "r.jpg");
        form.Add(new StringContent(amountRials.ToString()), "amountRials");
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
    public void Package_tax_and_total_math_matches_spec()
    {
        var (b, tax, total, parts) = SmsOrderAmounts.ForPackage(1_000_000, 2, 1000, 2_190);
        Assert.Equal(2_000_000, b);
        Assert.Equal(200_000, tax);
        Assert.Equal(2_200_000, total);
        Assert.Equal(913, parts);
    }

    [Fact]
    public void Legacy_free_amount_stores_tax_snapshot_without_changing_parts_base()
    {
        var (b, tax, total) = SmsOrderAmounts.ForLegacyFreeAmount(21_900, 1000);
        Assert.Equal(21_900, b);
        Assert.Equal(2_190, tax);
        Assert.Equal(24_090, total);
        Assert.Equal(10, Arte.Api.Sms.SmsWalletService.PartsFor(b, 2_190));
    }

    [Fact]
    public void Charge_status_maps_to_order_and_payment_for_migration()
    {
        Assert.Equal(SmsOrderStatuses.Pending, SmsOrderAmounts.MapChargeStatusToOrder(SmsChargeRequestStates.Pending));
        Assert.Equal(SmsOrderStatuses.Pending, SmsOrderAmounts.MapChargeStatusToOrder(SmsChargeRequestStates.Approving));
        Assert.Equal(SmsOrderPaymentStatuses.Succeeded, SmsOrderAmounts.MapChargeStatusToPayment(SmsChargeRequestStates.Approved));
        Assert.Equal(SmsOrderPaymentStatuses.Failed, SmsOrderAmounts.MapChargeStatusToPayment(SmsChargeRequestStates.Rejected));
    }

    [Fact]
    public async Task Charge_create_dual_writes_order_and_payment()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using var form = ReceiptForm(21_900, UniqueJpeg());
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var charge = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        var order = await db.SmsOrders.IgnoreQueryFilters().SingleAsync(x => x.ChargeRequestId == charge.Id);
        var payment = await db.SmsOrderPayments.IgnoreQueryFilters().SingleAsync(x => x.OrderId == order.Id);
        Assert.Equal("legacy_amount", order.PackageCode);
        Assert.Equal(charge.Parts, order.Parts);
        Assert.Equal(charge.AmountRial, payment.AmountRial);
        Assert.Equal(SmsOrderPaymentStatuses.Pending, payment.Status);
        Assert.NotNull(payment.ReceiptSha256);
    }

    [Fact]
    public async Task Duplicate_receipt_is_rejected_on_second_charge()
    {
        var jpeg = UniqueJpeg();
        var (client, tenantId) = await api.NewBusinessAsync();
        using var form = ReceiptForm(21_900, jpeg);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        using var admin = await AdminAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var charge = await db.SmsChargeRequests.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantId);
        await EnsureCentralHeadroomAsync(scope.ServiceProvider, charge.TenantId, charge.Parts);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{charge.Id}/approve", new { })).StatusCode);

        var (client2, _) = await api.NewBusinessAsync();
        using var form2 = ReceiptForm(50_000, jpeg);
        var res = await client2.PostAsync("/api/v1/sms/charge-requests", form2);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task CreditOrderAsync_is_idempotent_on_concurrent_approve()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        using var form = ReceiptForm(21_900, UniqueJpeg());
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/api/v1/sms/charge-requests", form)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ArteDbContext>();
        var chargeId = await db.SmsChargeRequests.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).Select(x => x.Id).SingleAsync();
        var orderId = await db.SmsOrders.IgnoreQueryFilters().Where(x => x.ChargeRequestId == chargeId).Select(x => x.Id).SingleAsync();
        var parts = await db.SmsChargeRequests.IgnoreQueryFilters().Where(x => x.Id == chargeId).Select(x => x.Parts).SingleAsync();
        await EnsureCentralHeadroomAsync(sp, tenantId, parts);
        var before = await sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);

        using var admin = await AdminAsync();
        var t1 = admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{chargeId}/approve", new { note = "a" });
        var t2 = admin.PostAsJsonAsync($"/api/v1/admin/sms/charge-requests/{chargeId}/approve", new { note = "b" });
        await Task.WhenAll(t1, t2);
        var statuses = new[] { (await t1).StatusCode, (await t2).StatusCode };
        Assert.Contains(HttpStatusCode.OK, statuses);

        var after = await sp.GetRequiredService<Arte.Api.Sms.SmsWalletService>().BranchBalanceAsync(tenantId, default);
        Assert.Equal(before + parts, after);
        var ledgerCount = await db.SmsLedger.CountAsync(l => l.SourceType == SmsLedgerSourceTypes.SmsOrder && l.SourceId == orderId);
        Assert.Equal(1, ledgerCount);
    }

    [Fact]
    public async Task Tenant_query_filter_hides_other_tenant_orders()
    {
        var (_, tenantA) = await api.NewBusinessAsync();
        var (_, tenantB) = await api.NewBusinessAsync();

        await using (var scopeB = api.Services.CreateAsyncScope())
        {
            var db = scopeB.ServiceProvider.GetRequiredService<ArteDbContext>();
            scopeB.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantB);
            db.SmsOrders.Add(new SmsOrder
            {
                TenantId = tenantB,
                PackageCode = "legacy_amount",
                Quantity = 1,
                BaseAmountRial = 1000,
                TaxRateBp = 0,
                TaxRial = 0,
                TotalRial = 1000,
                UnitPriceRial = 2190,
                Parts = 1,
                Status = SmsOrderStatuses.Pending,
                CreatedBy = Guid.CreateVersion7(),
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        await using (var scopeA = api.Services.CreateAsyncScope())
        {
            var db = scopeA.ServiceProvider.GetRequiredService<ArteDbContext>();
            scopeA.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantA);
            Assert.Empty(await db.SmsOrders.AsNoTracking().ToListAsync());
        }
    }

    [Fact]
    public async Task Non_admin_cannot_patch_sms_catalog()
    {
        var (client, _) = await api.NewBusinessAsync();
        var res = await client.PatchAsJsonAsync("/api/v1/admin/sms/catalog", new { taxRateBp = 1000 });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task Admin_can_read_and_patch_catalog()
    {
        using var admin = await AdminAsync();
        var get = await admin.GetAsync("/api/v1/admin/sms/catalog");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var patch = await admin.PatchAsJsonAsync("/api/v1/admin/sms/catalog", new { taxRateBp = 1500 });
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
    }
}
