using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 42 S2/S3: concurrent full-balance payments and double receipt approve must not double-charge.</summary>
[Collection(ApiCollection.Name)]
public sealed class PaymentConcurrencyTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(Guid Id, string Code)> OpenBilledCase(HttpClient owner, long amountRials = 5_000_000)
    {
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "مشتری", reportedProblems = new[] { "روشن نمی‌شود" },
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "labor", title = "اجرت", unitPriceRials = amountRials }));
        var code = (await Json(await owner.GetAsync($"/api/v1/cases/{id}"))).GetProperty("trackingCode").GetString()!;
        return (id, code);
    }

    private static MultipartFormDataContent TrackReceipt(string? amount = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "r.jpg");
        if (amount is not null) form.Add(new StringContent(amount), "amountRials");
        return form;
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage res)
    {
        var doc = await res.Content.ReadFromJsonAsync<JsonElement>();
        return doc.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Concurrent_full_balance_payments_only_one_succeeds()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (id, _) = await OpenBilledCase(owner, 5_000_000);

        var results = await Task.WhenAll(
            owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 5_000_000, method = "cash" }),
            owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 5_000_000, method = "cash" }));

        Assert.Contains(results, r => r.IsSuccessStatusCode);
        Assert.Contains(results, r => !r.IsSuccessStatusCode);
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, loser.StatusCode);
        var code = await ProblemCodeAsync(loser);
        Assert.True(code is "invoice_settled" or "over_balance", $"unexpected code {code}");

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var active = await db.Payments.CountAsync(p => p.CaseId == id && p.DeletedAt == null);
        Assert.Equal(1, active);
        Assert.Equal(5_000_000, await db.Payments.Where(p => p.CaseId == id && p.DeletedAt == null).SumAsync(p => p.AmountRials));
    }

    [Fact]
    public async Task Idempotency_key_replay_returns_same_payment_without_doubling()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (id, _) = await OpenBilledCase(owner, 3_000_000);
        var key = Guid.NewGuid().ToString("N");

        var first = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments",
            new { amountRials = 3_000_000, method = "cash", idempotencyKey = key }));
        Assert.Equal(0, first.GetProperty("money").GetProperty("balanceRials").GetInt64());

        var replay = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments",
            new { amountRials = 3_000_000, method = "cash", idempotencyKey = key }));
        Assert.Equal(0, replay.GetProperty("money").GetProperty("balanceRials").GetInt64());
        Assert.Equal(first.GetProperty("payments")[0].GetProperty("id").GetGuid(),
            replay.GetProperty("payments")[0].GetProperty("id").GetGuid());

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.Payments.CountAsync(p => p.CaseId == id && p.DeletedAt == null));
    }

    [Fact]
    public async Task Concurrent_receipt_approves_create_only_one_payment()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (id, code) = await OpenBilledCase(owner, 2_000_000);
        (await api.Client().PostAsync($"/api/v1/track/{code}/receipts", TrackReceipt("2000000"))).EnsureSuccessStatusCode();
        var rid = (await Json(await owner.GetAsync($"/api/v1/cases/{id}/customer-receipts")))[0].GetProperty("id").GetGuid();

        var results = await Task.WhenAll(
            owner.PostAsJsonAsync($"/api/v1/customer-receipts/{rid}/approve", new { }),
            owner.PostAsJsonAsync($"/api/v1/customer-receipts/{rid}/approve", new { }));

        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Contains(results, r => r.StatusCode == HttpStatusCode.Conflict);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        Assert.Equal(1, await db.Payments.CountAsync(p => p.CaseId == id && p.DeletedAt == null));
        var receipt = await db.CustomerReceipts.SingleAsync(x => x.Id == rid);
        Assert.Equal("approved", receipt.Status);
        Assert.NotNull(receipt.PaymentId);
    }

    [Fact]
    public async Task Other_tenant_cannot_approve_or_pay()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var (id, code) = await OpenBilledCase(owner, 1_000_000);
        (await api.Client().PostAsync($"/api/v1/track/{code}/receipts", TrackReceipt("1000000"))).EnsureSuccessStatusCode();
        var rid = (await Json(await owner.GetAsync($"/api/v1/cases/{id}/customer-receipts")))[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 1_000_000, method = "cash" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync($"/api/v1/customer-receipts/{rid}/approve", new { })).StatusCode);
    }
}
