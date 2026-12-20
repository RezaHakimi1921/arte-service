using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Licensing;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class LicensingTests(ArteApiFactory api)
{
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static MultipartFormDataContent Png(string? purpose = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(TinyPng);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "x.png");
        if (purpose is not null) form.Add(new StringContent(purpose), "purpose");
        return form;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>A signed-in user made platform admin the only way it can happen: directly in the database (server CLI).</summary>
    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        await db.Users.Where(u => u.Mobile == mobile).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    private static async Task<JsonElement> Me(HttpClient c) => await c.GetFromJsonAsync<JsonElement>("/api/v1/me");

    private static async Task RevokeAll(HttpClient admin, Guid tenantId)
    {
        var detail = await Json(await admin.GetAsync($"/api/v1/admin/businesses/{tenantId}"));
        foreach (var l in detail.GetProperty("licenses").EnumerateArray().Where(l => !l.GetProperty("revoked").GetBoolean()))
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/admin/licenses/{l.GetProperty("id").GetGuid()}")).StatusCode);
    }

    [Fact]
    public async Task New_business_starts_with_a_15_case_trial_and_sees_the_price_list()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var license = (await Me(owner)).GetProperty("business").GetProperty("license");
        Assert.Equal("active", license.GetProperty("state").GetString());
        Assert.Equal("trial", license.GetProperty("kind").GetString());
        Assert.True(license.GetProperty("onCaseTrial").GetBoolean());
        Assert.Equal(LicensePolicy.TrialCaseLimit, license.GetProperty("freeCasesLimit").GetInt32());
        Assert.Equal(LicensePolicy.TrialCaseLimit, license.GetProperty("freeCasesLeft").GetInt32());
        Assert.Equal(0, license.GetProperty("freeCasesUsed").GetInt32());
        Assert.True((await Me(owner)).GetProperty("business").GetProperty("surveyEnabled").GetBoolean());

        var mine = await Json(await owner.GetAsync("/api/v1/license"));
        var packages = mine.GetProperty("packages").EnumerateArray().ToList();
        Assert.Contains(packages, p => p.GetProperty("months").GetInt32() == 12
            && p.GetProperty("productKey").GetString() == "core"
            && p.GetProperty("finalPriceRials").GetInt64() == 400_000_000);
        Assert.True(mine.GetProperty("comparison").GetArrayLength() >= 1);
        Assert.Single(mine.GetProperty("history").EnumerateArray());
    }

    [Fact]
    public async Task After_15_free_cases_intake_and_attachments_are_blocked()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Arte.Core.Tenancy.TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<IClock>();
            var now = clock.UtcNow;
            var wf = await db.Workflows.IgnoreQueryFilters().FirstAsync(w => w.TenantId == tenantId);
            var stage = await db.Stages.IgnoreQueryFilters().FirstAsync(s => s.WorkflowId == wf.Id);
            var customer = new Arte.Core.Customers.Customer
            {
                TenantId = tenantId, Mobile = ArteApiFactory.NewMobile(), FullName = "آزمایش", CreatedAt = now, UpdatedAt = now,
            };
            db.Customers.Add(customer);
            for (var i = 0; i < LicensePolicy.TrialCaseLimit; i++)
            {
                db.Cases.Add(new Arte.Core.Cases.Case
                {
                    TenantId = tenantId, Number = i + 1, CustomerId = customer.Id, WorkflowId = wf.Id, StageId = stage.Id,
                    Request = $"c{i}", OpenedAt = now, StageEnteredAt = now, TrackingCode = $"t{i:0000000000}",
                });
            }
            await db.SaveChangesAsync();
        }

        var license = (await Me(owner)).GetProperty("business").GetProperty("license");
        Assert.Equal("expired", license.GetProperty("state").GetString());
        Assert.Equal(0, license.GetProperty("freeCasesLeft").GetInt32());

        var blocked = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x" });
        Assert.Equal(HttpStatusCode.PaymentRequired, blocked.StatusCode);
        Assert.Contains(LicenseService.TrialCasesExhausted, await blocked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Platform_support_can_still_read_an_inactive_branch()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/v1/admin/businesses/{tenantId}", new { isActive = false, reason = "تست" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/admin/businesses/{tenantId}/support", null)).StatusCode);
        var switched = await Json(await admin.PostAsJsonAsync("/api/v1/auth/select-tenant", new { tenantId }));
        using var support = api.Client();
        support.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", switched.GetProperty("accessToken").GetString());

        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/v1/cases")).StatusCode);
        Assert.True((await Me(support)).GetProperty("business").GetProperty("support").GetBoolean());
        Assert.False((await Me(support)).GetProperty("business").GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/cases")).StatusCode);
    }

    [Fact]
    public async Task Expired_branch_keeps_working_on_existing_cases_but_cannot_take_new_ones()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "صدا" })))
            .GetProperty("id").GetGuid();

        await RevokeAll(admin, tenantId);
        Assert.Equal("expired", (await Me(owner)).GetProperty("business").GetProperty("license").GetProperty("state").GetString());

        var blocked = await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "x" });
        Assert.Equal(HttpStatusCode.PaymentRequired, blocked.StatusCode);
        Assert.Contains("license_expired", await blocked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.PaymentRequired, (await owner.PostAsJsonAsync("/API/V1/Cases/", new { mobile = ArteApiFactory.NewMobile(), request = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician" })).StatusCode);
        // Doc 65 bug 1: quick intake is a way to open a case, so the licence lock must apply to it too.
        Assert.Equal(HttpStatusCode.PaymentRequired, (await owner.PostAsJsonAsync("/api/v1/cases/quick", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "ت", newAsset = new { title = "پژو ۲۰۶", kind = "car" },
            serviceKeys = new[] { "oil.engine" }, deliver = false,
        })).StatusCode);

        // Existing work goes on: reading, items, payments.
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/cases")).StatusCode);
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items", new { kind = "labor", title = "اجرت", unitPriceRials = 1_000_000 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 1_000_000, method = "cash" }));

        // A paid package brings intake back.
        var package = (await Json(await admin.GetAsync("/api/v1/admin/license-packages"))).EnumerateArray()
            .First(p => p.GetProperty("months").GetInt32() == 3 && p.GetProperty("productKey").GetString() == "core");
        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses",
            new { kind = "paid", packageId = package.GetProperty("id").GetGuid() }));
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync("/api/v1/cases", new { mobile = ArteApiFactory.NewMobile(), request = "y" })).StatusCode);
    }

    [Fact]
    public async Task Paid_licence_on_a_trial_shop_starts_now_not_fifty_years_out()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var before = DateTimeOffset.UtcNow;
        var trialEnd = (await Me(owner)).GetProperty("business").GetProperty("license").GetProperty("endsAt").GetDateTimeOffset();
        Assert.True(trialEnd > before.AddYears(40), "trial still uses a far EndsAt for the case quota");

        var package = (await Json(await admin.GetAsync("/api/v1/admin/license-packages"))).EnumerateArray()
            .First(p => p.GetProperty("months").GetInt32() == 1 && p.GetProperty("productKey").GetString() == "core");
        var granted = await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses",
            new { kind = "paid", packageId = package.GetProperty("id").GetGuid(), note = "کارت به کارت" }));
        var start = granted.GetProperty("startsAt").GetDateTimeOffset();
        var end = granted.GetProperty("endsAt").GetDateTimeOffset();
        Assert.InRange(start, before.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.True(end < before.AddYears(2));
        // JSON round-trip can shift sub-microsecond ticks; compare within 1 ms.
        Assert.True(Math.Abs((end - start.AddMonths(1)).TotalMilliseconds) < 1);

        var gift = await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses", new { kind = "gift", days = 7 }));
        Assert.True(Math.Abs((gift.GetProperty("endsAt").GetDateTimeOffset() - end.AddDays(7)).TotalMilliseconds) < 1);

        var bad = await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses", new { kind = "paid" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // PlanName snapshot stays even if the package is later renamed.
        var detail = await Json(await admin.GetAsync($"/api/v1/admin/businesses/{tenantId}"));
        var paid = detail.GetProperty("licenses").EnumerateArray().First(l => l.GetProperty("kind").GetString() == "paid");
        Assert.Equal(package.GetProperty("name").GetString(), paid.GetProperty("plan").GetString());
    }

    [Fact]
    public async Task Expired_branch_blocks_work_and_damage_photos_but_allows_payment_receipts()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "رضا", reportedProblems = new[] { "روشن نمی‌شود" },
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        var damageId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/customer-damages",
            new { amountRials = 1_000_000 }))).GetProperty("id").GetGuid();

        // Upload one damage photo while still licensed, then expire: view stays, new upload stops.
        var existingPhotoId = (await Json(await owner.PostAsync($"/api/v1/cases/{caseId}/customer-damages/{damageId}/photos", Png())))
            .GetProperty("id").GetGuid();

        await RevokeAll(admin, tenantId);
        Assert.Equal("expired", (await Me(owner)).GetProperty("business").GetProperty("license").GetProperty("state").GetString());

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/cases/{caseId}/customer-damages")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/attachments/{existingPhotoId}")).StatusCode);

        var photo = await owner.PostAsync($"/api/v1/cases/{caseId}/attachments", Png());
        Assert.Equal(HttpStatusCode.PaymentRequired, photo.StatusCode);
        Assert.Contains("license_expired", await photo.Content.ReadAsStringAsync());

        var damagePhoto = await owner.PostAsync($"/api/v1/cases/{caseId}/customer-damages/{damageId}/photos", Png());
        Assert.Equal(HttpStatusCode.PaymentRequired, damagePhoto.StatusCode);
        Assert.Contains("license_expired", await damagePhoto.Content.ReadAsStringAsync());

        var receipt = await owner.PostAsync($"/api/v1/cases/{caseId}/attachments", Png("receipt"));
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);

        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/cases/{caseId}/attachments", Png("receipt"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsync($"/api/v1/cases/{caseId}/customer-damages/{damageId}/photos", Png())).StatusCode);
    }

    [Fact]
    public async Task Inactive_branch_can_do_nothing_until_switched_back_on()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/v1/admin/businesses/{tenantId}", new { isActive = false, reason = "پرداخت نشده" })).StatusCode);

        var res = await owner.GetAsync("/api/v1/cases");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("branch_inactive", await res.Content.ReadAsStringAsync());
        Assert.False((await Me(owner)).GetProperty("business").GetProperty("isActive").GetBoolean());

        await admin.PatchAsJsonAsync($"/api/v1/admin/businesses/{tenantId}", new { isActive = true });
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/cases")).StatusCode);
    }

    [Fact]
    public async Task Admin_panel_is_only_for_platform_admins()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/businesses")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/v1/admin/businesses/{tenantId}/licenses", new { kind = "gift", days = 30 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PatchAsJsonAsync($"/api/v1/admin/businesses/{tenantId}", new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Client().GetAsync("/api/v1/admin/businesses")).StatusCode);
        Assert.False((await Me(owner)).GetProperty("isPlatformAdmin").GetBoolean());

        var admin = await AdminAsync();
        var list = await Json(await admin.GetAsync("/api/v1/admin/businesses"));
        var row = list.EnumerateArray().Single(b => b.GetProperty("id").GetGuid() == tenantId);
        Assert.Equal("مالک تست", row.GetProperty("owner").GetProperty("displayName").GetString());
        Assert.Equal("trial", row.GetProperty("license").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Admin_edits_plan_prices_with_validation()
    {
        var admin = await AdminAsync();
        var created = await Json(await admin.PostAsJsonAsync("/api/v1/admin/plans", new { name = "دو ماهه آزمایشی", months = 2, priceRials = 18_000_000, isActive = false }));
        var id = created.GetProperty("id").GetGuid();
        var updated = await Json(await admin.PatchAsJsonAsync($"/api/v1/admin/plans/{id}", new { priceRials = 17_000_000 }));
        Assert.Equal(17_000_000, updated.GetProperty("priceRials").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/v1/admin/plans/{id}", new { months = 0 })).StatusCode);

        // An inactive plan is not offered to businesses.
        var (owner, _) = await api.NewBusinessAsync();
        var offered = await Json(await owner.GetAsync("/api/v1/license"));
        Assert.DoesNotContain(offered.GetProperty("plans").EnumerateArray(), p => p.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Backfill_gives_old_businesses_one_trial_and_never_undoes_a_revoke()
    {
        var (_, fresh) = await api.NewBusinessAsync();
        var (_, revoked) = await api.NewBusinessAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow;

        // "fresh" looks like a business from before licences; "revoked" had its licence taken away.
        await db.Licenses.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter]).Where(l => l.TenantId == fresh).ExecuteDeleteAsync();
        await db.Licenses.Where(l => l.TenantId == revoked).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletedAt, now));

        await LicenseService.BackfillAsync(db, now, CancellationToken.None);
        await LicenseService.BackfillAsync(db, now, CancellationToken.None);

        Assert.Equal(1, await db.Licenses.CountAsync(l => l.TenantId == fresh && l.Kind == LicenseKinds.Trial));
        Assert.Equal(0, await db.Licenses.CountAsync(l => l.TenantId == revoked));
    }

    [Fact]
    public async Task Admin_who_owns_a_branch_can_still_manage_another_branch()
    {
        var adminMobile = ArteApiFactory.NewMobile();
        var (admin, _) = await api.NewBusinessAsync(adminMobile);   // signed in with their own branch selected
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Users.Where(u => u.Mobile == adminMobile).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        }
        var (_, other) = await api.NewBusinessAsync();

        await Json(await admin.PostAsJsonAsync($"/api/v1/admin/businesses/{other}/licenses", new { kind = "gift", days = 10 }));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/v1/admin/businesses/{other}", new { isActive = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/v1/admin/businesses/{other}", new { isActive = true })).StatusCode);
    }

    [Fact]
    public async Task Admin_sees_a_business_activity_and_nobody_else_does()
    {
        var admin = await AdminAsync();
        var (owner, tenantId) = await api.NewBusinessAsync();
        var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "مشتری فعالیت", request = "صدا", newAsset = new { title = "هوندا ۱۲۵", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 5_000_000, method = "cash" }));

        var a = await Json(await admin.GetAsync($"/api/v1/admin/businesses/{tenantId}/activity"));
        Assert.Equal(1, a.GetProperty("customers").GetInt32());
        Assert.Equal(1, a.GetProperty("cases").GetInt32());
        Assert.Equal(1, a.GetProperty("openCases").GetInt32());
        Assert.Equal(5_000_000, a.GetProperty("receivedLast30DaysRials").GetInt64());
        var recent = a.GetProperty("recent")[0];
        Assert.Equal("مشتری فعالیت", recent.GetProperty("customer").GetString());
        Assert.Equal("هوندا ۱۲۵", recent.GetProperty("vehicle").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync($"/api/v1/admin/businesses/{tenantId}/activity")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/admin/businesses/{Guid.NewGuid()}/activity")).StatusCode);
    }
}
