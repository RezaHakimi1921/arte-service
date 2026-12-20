using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Licensing;
using Arte.Api.Tenants;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 60 festival: slot, six-month gift, snapshot discount, public counter.</summary>
[Collection(ApiCollection.Name)]
public sealed class FestivalTests(ArteApiFactory api)
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static byte[] UniquePng()
    {
        var extra = new byte[4];
        Random.Shared.NextBytes(extra);
        return Png.Concat(extra).ToArray();
    }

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

    private async Task<int> SlotsUsedAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        return await db.Tenants.CountAsync(t => t.FoundingAt != null && !t.ExcludeFromStats);
    }

    private static object Settings(bool enabled, int capacity, int percent = 50, int? discountMonths = 12, bool unlimited = false, string[]? excluded = null) => new
    {
        enabled,
        capacity,
        freeMonths = 6,
        discountPercent = percent,
        discountMonths,
        discountUnlimited = unlimited,
        excludedProductCodes = excluded ?? Array.Empty<string>(),
        cardTitle = (string?)null,
        cardBody = (string?)null,
    };

    private async Task EnableAsync(HttpClient admin, int capacity, int percent = 50, int? discountMonths = 12, bool unlimited = false, string[]? excluded = null)
    {
        var res = await admin.PatchAsJsonAsync("/api/v1/admin/festival", Settings(true, capacity, percent, discountMonths, unlimited, excluded));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    private async Task DisableAsync(HttpClient admin)
    {
        var res = await admin.PatchAsJsonAsync("/api/v1/admin/festival", Settings(false, 100));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    private async Task<JsonElement> SignUpAsync()
    {
        var (client, _) = await api.LoginAsync(ArteApiFactory.NewMobile());
        var res = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "برنده جشنواره",
            businessType = "motorcycle_repair", serviceKeys = new[] { "moto.periodic" },
            acquisitionSource = "instagram",
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<JsonElement>())!;
    }

    [Fact]
    public async Task Patch_is_partial_and_keeps_fields_that_are_not_sent()
    {
        var admin = await AdminAsync();
        try
        {
            await EnableAsync(admin, capacity: 77, percent: 30, discountMonths: 9);
            // Only the switch: everything else must stay as stored (doc 65 bug 4).
            var off = await admin.PatchAsJsonAsync("/api/v1/admin/festival", new { enabled = false });
            Assert.True(off.IsSuccessStatusCode, await off.Content.ReadAsStringAsync());
            var after = (await off.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.False(after.GetProperty("enabled").GetBoolean());
            Assert.Equal(77, after.GetProperty("capacity").GetInt32());
            Assert.Equal(30, after.GetProperty("discountPercent").GetInt32());
            Assert.Equal(9, after.GetProperty("discountMonths").GetInt32());

            // Leaving `enabled` out must not switch it off.
            var on = await admin.PatchAsJsonAsync("/api/v1/admin/festival", new { enabled = true });
            Assert.True((await on.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());
            var capOnly = await admin.PatchAsJsonAsync("/api/v1/admin/festival", new { capacity = 80 });
            var kept = (await capOnly.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.True(kept.GetProperty("enabled").GetBoolean());
            Assert.Equal(80, kept.GetProperty("capacity").GetInt32());

            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync("/api/v1/admin/festival", new { capacity = 0 })).StatusCode);
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Public_festival_is_anonymous_and_off_by_default()
    {
        var anon = api.CreateClient();
        var res = await anon.GetAsync("/api/v1/public/festival");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<JsonElement>())!;
        Assert.False(body.GetProperty("active").GetBoolean());
        Assert.Equal(100, body.GetProperty("capacity").GetInt32());
        Assert.Equal(6, body.GetProperty("freeMonths").GetInt32());
        Assert.Equal(50, body.GetProperty("discountPercent").GetInt32());
    }

    [Fact]
    public async Task Shop_cannot_edit_festival_and_anonymous_admin_is_rejected()
    {
        var (shop, _) = await api.NewBusinessAsync();
        var denied = await shop.PatchAsJsonAsync("/api/v1/admin/festival", Settings(true, 100));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var anon = await api.CreateClient().GetAsync("/api/v1/admin/festival");
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    [Fact]
    public async Task Only_signups_after_enable_take_a_slot_and_the_next_one_does_not()
    {
        var admin = await AdminAsync();
        try
        {
            var before = await SignUpAsync();
            Assert.False(before.GetProperty("founding").GetBoolean());

            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 1);

            var winner = await SignUpAsync();
            Assert.True(winner.GetProperty("founding").GetBoolean());
            Assert.Equal(6, winner.GetProperty("festivalFreeMonths").GetInt32());
            Assert.Equal(50, winner.GetProperty("festivalDiscountPercent").GetInt32());

            var loser = await SignUpAsync();
            Assert.False(loser.GetProperty("founding").GetBoolean());

            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var id = winner.GetProperty("id").GetGuid();
            var gift = await db.Licenses.SingleAsync(l => l.TenantId == id && l.Note == FestivalNotes.Gift);
            Assert.Equal(LicenseKinds.Gift, gift.Kind);
            Assert.True(gift.GrantAllCurrentAndFutureFeatures);
            Assert.Equal(gift.StartsAt.AddMonths(6), gift.EndsAt);
            Assert.False(await db.Licenses.AnyAsync(l => l.TenantId == id && l.Kind == LicenseKinds.Trial));

            var loserId = loser.GetProperty("id").GetGuid();
            Assert.Null(await db.Tenants.Where(t => t.Id == loserId).Select(t => t.FoundingAt).SingleAsync());
            Assert.True(await db.Licenses.AnyAsync(l => l.TenantId == loserId && l.Kind == LicenseKinds.Trial));
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Two_simultaneous_signups_cannot_both_take_the_last_slot()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 1);
            var both = await Task.WhenAll(SignUpAsync(), SignUpAsync());
            Assert.Equal(1, both.Count(b => b.GetProperty("founding").GetBoolean()));
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task One_mobile_one_slot_until_it_is_released()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 5);
            var (client, tenantId) = await api.NewBusinessAsync();
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var owner = await db.Memberships.IgnoreQueryFilters([ArteDbContext.TenantFilter]).Where(m => m.TenantId == tenantId && m.Role == "owner")
                .Select(m => new { m.UserId, m.User!.Mobile }).SingleAsync();
            Assert.NotNull(await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.FoundingAt).SingleAsync());

            var scopes = api.Services.GetRequiredService<IServiceScopeFactory>();
            var second = await TenantEndpoints.ProvisionAsync(scopes, owner.UserId, "شعبه دوم همان موبایل", null, "مالک",
                CancellationToken.None, excludeFromStats: false, acquisitionSource: "friend");
            Assert.Null(second.FoundingAt);

            var release = await admin.PostAsJsonAsync("/api/v1/admin/festival/release", new { mobile = owner.Mobile });
            Assert.Equal(HttpStatusCode.OK, release.StatusCode);
            Assert.True(await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.ExcludeFromStats).SingleAsync());
            Assert.NotNull(await db.Licenses.SingleOrDefaultAsync(l => l.TenantId == tenantId && l.Note == FestivalNotes.Gift));

            var third = await TenantEndpoints.ProvisionAsync(scopes, owner.UserId, "شعبه بعد از آزادسازی", null, "مالک",
                CancellationToken.None, excludeFromStats: false, acquisitionSource: "friend");
            Assert.NotNull(third.FoundingAt);
            _ = client;
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Admin_branch_does_not_take_a_slot()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 3);
            var ownerMobile = ArteApiFactory.NewMobile();
            var (_, first) = await api.NewBusinessAsync(ownerMobile);
            var branch = await admin.PostAsJsonAsync("/api/v1/admin/branches", new
            {
                name = "شعبه ادمین جشنواره",
                newBrandName = "برند جشنواره",
                ownerMobile,
                businessType = "motorcycle_repair",
                copyFromId = first,
            });
            Assert.True(branch.IsSuccessStatusCode, await branch.Content.ReadAsStringAsync());
            var id = (await branch.Content.ReadFromJsonAsync<JsonElement>())!.GetProperty("id").GetGuid();
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var row = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == id);
            Assert.Null(row.FoundingAt);
            Assert.True(row.ExcludeFromStats);
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Grant_all_includes_a_product_added_later_and_drops_it_when_inactive()
    {
        var admin = await AdminAsync();
        var code = "booking_" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await DisableAsync(admin);
            var (plain, _) = await api.NewBusinessAsync();
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 1);
            var (owner, tenantId) = await api.NewBusinessAsync();
            await DisableAsync(admin);

            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                var now = DateTimeOffset.UtcNow;
                db.LicenseProducts.Add(new LicenseProduct
                {
                    Code = code, NameFa = "نوبت‌دهی", MonthlyPriceRials = 10_000, IsActive = true,
                    SortOrder = 90, CreatedAt = now, UpdatedAt = now,
                });
                await db.SaveChangesAsync();
            }

            var mine = await owner.GetFromJsonAsync<JsonElement>("/api/v1/license");
            Assert.Contains(code, mine.GetProperty("status").GetProperty("features").EnumerateArray().Select(x => x.GetString()));
            Assert.True(mine.GetProperty("status").GetProperty("founding").GetBoolean());

            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                await db.LicenseProducts.Where(p => p.Code == code).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false));
            }
            var after = await owner.GetFromJsonAsync<JsonElement>("/api/v1/license");
            Assert.DoesNotContain(code, after.GetProperty("status").GetProperty("features").EnumerateArray().Select(x => x.GetString()));

            var other = await plain.GetFromJsonAsync<JsonElement>("/api/v1/license");
            Assert.False(other.GetProperty("status").GetProperty("founding").GetBoolean());
            Assert.DoesNotContain(code, other.GetProperty("status").GetProperty("features").EnumerateArray().Select(x => x.GetString()));
            _ = tenantId;
        }
        finally
        {
            await DisableAsync(admin);
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.LicenseProducts.Where(p => p.Code == code).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Expired_gift_does_not_fall_back_to_fifteen_cases()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 1);
            var (_, tenantId) = await api.NewBusinessAsync();
            await using var scope = api.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ArteDbContext>();
            var now = DateTimeOffset.UtcNow.AddMinutes(-5);
            await db.Licenses.Where(l => l.TenantId == tenantId && l.Note == FestivalNotes.Gift)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.EndsAt, now));
            var access = await LicenseService.AccessAsync(db, tenantId, DateTimeOffset.UtcNow, CancellationToken.None);
            Assert.False(access.CanGrow);
            Assert.False(access.OnCaseTrial);
            Assert.Equal(LicenseService.LicenseExpired, access.LockCode);
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Discount_uses_the_signup_snapshot_on_package_and_addon_not_sms()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 2, percent: 50);
            var (owner, tenantId) = await api.NewBusinessAsync();
            await admin.PatchAsJsonAsync("/api/v1/admin/festival", Settings(true, used + 2, percent: 10));

            var packages = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/license-packages");
            var package = packages.EnumerateArray().First(p => p.GetProperty("months").GetInt32() == 1 && p.GetProperty("productKey").GetString() == "core");
            var packageId = package.GetProperty("id").GetGuid();
            var catalogFinal = package.GetProperty("finalPriceRials").GetInt64();

            using var form = OrderForm(packageId);
            var created = await owner.PostAsync("/api/v1/license/orders", form);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var order = (await created.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.Equal(catalogFinal, order.GetProperty("preFestivalPriceRials").GetInt64());
            Assert.Equal(50, order.GetProperty("festivalDiscountPercent").GetInt32());
            Assert.Equal(catalogFinal - FestivalDiscount.CutRials(catalogFinal, 50), order.GetProperty("finalPriceRials").GetInt64());

            var approved = await admin.PostAsync($"/api/v1/admin/license-orders/{order.GetProperty("id").GetGuid()}/approve", null);
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
                var giftEnd = await db.Licenses.Where(l => l.TenantId == tenantId && l.Note == FestivalNotes.Gift).Select(l => l.EndsAt).SingleAsync();
                var paidStart = await db.Licenses.Where(l => l.TenantId == tenantId && l.Kind == LicenseKinds.Paid).Select(l => l.StartsAt).SingleAsync();
                Assert.Equal(giftEnd, paidStart);
            }

            var quote = await owner.GetFromJsonAsync<JsonElement>("/api/v1/license/addon-quote");
            Assert.True(quote.GetProperty("available").GetBoolean());
            var pre = quote.GetProperty("preFestivalPriceRials").GetInt64();
            Assert.True(pre > 0);
            Assert.Equal(pre - FestivalDiscount.CutRials(pre, 50), quote.GetProperty("finalPriceRials").GetInt64());

            using var sms = SmsForm();
            var smsRes = await owner.PostAsync("/api/v1/sms/orders", sms);
            Assert.Equal(HttpStatusCode.Created, smsRes.StatusCode);
            var smsBody = (await smsRes.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.Equal(1_000_000, smsBody.GetProperty("baseAmountRial").GetInt64());
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Excluded_product_and_closed_window_skip_the_discount()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 1, excluded: ["core"]);
            var (owner, tenantId) = await api.NewBusinessAsync();
            var packages = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/license-packages");
            var package = packages.EnumerateArray().First(p => p.GetProperty("months").GetInt32() == 1 && p.GetProperty("productKey").GetString() == "core");
            var catalogFinal = package.GetProperty("finalPriceRials").GetInt64();
            using var form = OrderForm(package.GetProperty("id").GetGuid());
            var created = await owner.PostAsync("/api/v1/license/orders", form);
            var order = (await created.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.Equal(catalogFinal, order.GetProperty("finalPriceRials").GetInt64());
            Assert.Equal(JsonValueKind.Null, order.GetProperty("festivalDiscountPercent").ValueKind);

            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(s => s
                .SetProperty(t => t.FestivalExcludedProductCodes, Array.Empty<string>())
                .SetProperty(t => t.FestivalDiscountUntil, DateTimeOffset.UtcNow.AddDays(-1))
                .SetProperty(t => t.FestivalDiscountUnlimited, false));
            await db.LicenseOrders.IgnoreQueryFilters([ArteDbContext.TenantFilter]).Where(o => o.TenantId == tenantId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, LicenseOrderStatuses.Cancelled));
            using var again = OrderForm(package.GetProperty("id").GetGuid());
            var second = await owner.PostAsync("/api/v1/license/orders", again);
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            var body = (await second.Content.ReadFromJsonAsync<JsonElement>())!;
            Assert.Equal(catalogFinal, body.GetProperty("finalPriceRials").GetInt64());
        }
        finally { await DisableAsync(admin); }
    }

    [Fact]
    public async Task Public_counter_matches_in_stats_winners()
    {
        var admin = await AdminAsync();
        try
        {
            var used = await SlotsUsedAsync();
            await EnableAsync(admin, used + 4, percent: 50);
            await admin.PatchAsJsonAsync("/api/v1/admin/festival", new
            {
                enabled = true, capacity = used + 4, freeMonths = 6, discountPercent = 50,
                discountMonths = 12, discountUnlimited = false, excludedProductCodes = Array.Empty<string>(),
                cardTitle = "صد نفر", cardBody = "شش ماه",
            });
            await SignUpAsync();
            var pub = (await api.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/public/festival"))!;
            Assert.True(pub.GetProperty("active").GetBoolean());
            Assert.Equal(used + 4, pub.GetProperty("capacity").GetInt32());
            Assert.Equal(used + 4 - await SlotsUsedAsync(), pub.GetProperty("remaining").GetInt32());
            Assert.Equal("صد نفر", pub.GetProperty("cardTitle").GetString());
            Assert.Equal(6, pub.GetProperty("freeMonths").GetInt32());
            Assert.Equal(50, pub.GetProperty("discountPercent").GetInt32());
            Assert.Equal(12, pub.GetProperty("discountMonths").GetInt32());
        }
        finally { await DisableAsync(admin); }
    }

    private static MultipartFormDataContent OrderForm(Guid packageId)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(UniquePng());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "r.png");
        form.Add(new StringContent("purchase"), "kind");
        form.Add(new StringContent(packageId.ToString()), "packageId");
        return form;
    }

    private static MultipartFormDataContent SmsForm()
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(UniqueJpeg());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "r.jpg");
        form.Add(new StringContent("pkg_100k"), "packageCode");
        form.Add(new StringContent("1"), "quantity");
        return form;
    }
}
