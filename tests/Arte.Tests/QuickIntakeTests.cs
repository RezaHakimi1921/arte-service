using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class QuickIntakeTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object QuickBody(string mobile, bool deliver, long? pay = null, bool? allowCredit = null, string? idempotencyKey = null) => new
    {
        mobile,
        customerName = "رضا تست",
        newAsset = new { title = "پژو ۲۰۶", kind = "car" },
        serviceKeys = new[] { "oil.engine" },
        serviceAmounts = new[] { new { key = "oil.engine", laborRials = 200_000 } },
        odometerKm = 60000,
        deliver,
        payment = pay is null ? null : new { amountRials = pay, method = "cash" },
        allowCredit,
        idempotencyKey,
    };

    private static async Task<JsonElement> Detail(HttpClient client, Guid id) =>
        await Json(await client.GetAsync($"/api/v1/cases/{id}"));

    [Fact]
    public async Task Deliver_creates_one_quick_case_approves_services_and_skips_intake_sms()
    {
        var (owner, tenantId) = await api.NewBusinessAsync(businessType: "quick_service");
        var mobile = ArteApiFactory.NewMobile();
        var key = Guid.NewGuid().ToString("N");
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(mobile, deliver: true, pay: 200_000, idempotencyKey: key)));
        var again = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(mobile, deliver: true, pay: 200_000, idempotencyKey: key)));
        Assert.Equal(created.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());
        Assert.Equal("quick", created.GetProperty("flow").GetString());
        Assert.Equal("delivered", created.GetProperty("stage").GetString());

        var detail = await Detail(owner, created.GetProperty("id").GetGuid());
        Assert.Equal("quick", detail.GetProperty("flow").GetString());
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());
        Assert.Equal("approved", detail.GetProperty("services").EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal(200_000, detail.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Equal(0, detail.GetProperty("billing").GetProperty("money").GetProperty("balanceRials").GetInt64());
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.delivered");
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "payment.recorded");

        var listed = await Json(await owner.GetAsync($"/api/v1/cases?q={mobile}&all=true"));
        Assert.Equal("quick", Assert.Single(listed.EnumerateArray()).GetProperty("flow").GetString());

        if (api.Sms.Keys.TryGetValue(mobile, out var sms))
        {
            Assert.DoesNotContain("case.opened", sms);
            Assert.DoesNotContain("case.ready", sms);
        }

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var id = created.GetProperty("id").GetGuid();
            Assert.Equal(1, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == id));
            var quick = await db.Workflows.SingleAsync(w => w.SourceTemplateKey == "quick_service");
            Assert.False(quick.IsDefault);
        }

        var reopen = detail.GetProperty("transitions").EnumerateArray().Single(t => t.GetProperty("requiresReason").GetBoolean());
        detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{detail.GetProperty("id")}/transitions/{reopen.GetProperty("id").GetGuid()}", new { reason = "برگشت برای اصلاح" }));
        Assert.Equal("in_progress", detail.GetProperty("stage").GetProperty("key").GetString());
        var deliver = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean());
        detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{detail.GetProperty("id")}/transitions/{deliver.GetProperty("id").GetGuid()}", new { }));
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            Assert.Equal(1, await db.CaseServiceWageGrants.CountAsync(g => g.CaseId == created.GetProperty("id").GetGuid()));
        }
    }

    [Fact]
    public async Task Without_deliver_stays_in_progress_and_accepts_a_partial_payment()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var mobile = ArteApiFactory.NewMobile();
        var cat = await Json(await owner.PostAsJsonAsync("/api/v1/catalog", new { kind = "part", title = "فیلتر روغن", defaultPriceRials = 100_000 }));
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", new
        {
            mobile,
            customerName = "مریم",
            serviceKeys = new[] { "oil.engine" },
            serviceAmounts = new[] { new { key = "oil.engine", laborRials = 200_000 } },
            items = new[] { new { catalogItemId = cat.GetProperty("id").GetGuid(), qty = 1 } },
            deliver = false,
            allowCredit = true,
            payment = new { amountRials = 50_000, method = "cash" },
        }));
        Assert.Equal("in_progress", created.GetProperty("stage").GetString());
        var detail = await Detail(owner, created.GetProperty("id").GetGuid());
        Assert.Equal("quick", detail.GetProperty("flow").GetString());
        Assert.Equal("in_progress", detail.GetProperty("stage").GetProperty("key").GetString());
        Assert.Equal("registered", detail.GetProperty("services").EnumerateArray().Single().GetProperty("status").GetString());
        Assert.Equal(300_000, detail.GetProperty("billing").GetProperty("money").GetProperty("totalRials").GetInt64());
        Assert.Equal(250_000, detail.GetProperty("billing").GetProperty("money").GetProperty("balanceRials").GetInt64());
        Assert.DoesNotContain(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.credit");
        if (api.Sms.Keys.TryGetValue(mobile, out var sms))
            Assert.DoesNotContain("case.opened", sms);
    }

    [Fact]
    public async Task Missing_mobile_is_rejected()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var res = await owner.PostAsJsonAsync("/api/v1/cases/quick", new { serviceKeys = new[] { "oil.engine" }, deliver = false });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("errors").TryGetProperty("mobile", out _));
    }

    [Fact]
    public async Task Other_tenant_cannot_see_or_convert()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var (other, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(ArteApiFactory.NewMobile(), deliver: false)));
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/cases/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/cases/{id}/convert-to-full", null)).StatusCode);
    }

    [Fact]
    public async Task Intake_and_convert_require_their_permissions()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var apprenticeMobile = ArteApiFactory.NewMobile();
        (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = apprenticeMobile, displayName = "کارآموز", role = "apprentice" })).EnsureSuccessStatusCode();
        var (apprentice, _) = await api.LoginAsync(apprenticeMobile);
        var denied = await apprentice.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(ArteApiFactory.NewMobile(), deliver: false));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var techMobile = ArteApiFactory.NewMobile();
        (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, displayName = "مکانیک", role = "technician" })).EnsureSuccessStatusCode();
        var (tech, _) = await api.LoginAsync(techMobile);
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(ArteApiFactory.NewMobile(), deliver: false)));
        var convert = await tech.PostAsync($"/api/v1/cases/{created.GetProperty("id").GetGuid()}/convert-to-full", null);
        Assert.Equal(HttpStatusCode.Forbidden, convert.StatusCode);
    }

    [Fact]
    public async Task Credit_without_allow_credit_is_rejected_and_saves_nothing()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var mobile = ArteApiFactory.NewMobile();
        var refused = await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(mobile, deliver: true));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("balance_due", await refused.Content.ReadAsStringAsync());
        var hits = await Json(await owner.GetAsync($"/api/v1/cases?q={mobile}&all=true"));
        Assert.Empty(hits.EnumerateArray());

        var allowed = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(mobile, deliver: true, allowCredit: true)));
        var detail = await Detail(owner, allowed.GetProperty("id").GetGuid());
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());
        Assert.True(detail.GetProperty("billing").GetProperty("money").GetProperty("balanceRials").GetInt64() > 0);
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.credit");
    }

    [Fact]
    public async Task Convert_to_full_moves_an_open_quick_case_to_received()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(ArteApiFactory.NewMobile(), deliver: false)));
        var id = created.GetProperty("id").GetGuid();
        var converted = await Json(await owner.PostAsync($"/api/v1/cases/{id}/convert-to-full", null));
        Assert.Equal("full", converted.GetProperty("flow").GetString());
        Assert.Equal("received", converted.GetProperty("stage").GetString());

        var detail = await Detail(owner, id);
        Assert.Equal("full", detail.GetProperty("flow").GetString());
        Assert.Equal("received", detail.GetProperty("stage").GetProperty("key").GetString());
        Assert.Equal("روغن موتور", detail.GetProperty("services").EnumerateArray().Single().GetProperty("title").GetString());
        Assert.Contains(detail.GetProperty("timeline").EnumerateArray(), e => e.GetProperty("type").GetString() == "case.converted_to_full");

        var delivered = await Json(await owner.PostAsJsonAsync("/api/v1/cases/quick", QuickBody(ArteApiFactory.NewMobile(), deliver: true, pay: 200_000)));
        var blocked = await owner.PostAsync($"/api/v1/cases/{delivered.GetProperty("id").GetGuid()}/convert-to-full", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);

        var full = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            customerName = "علی",
            request = "سرویس",
        }));
        var fullId = full.GetProperty("id").GetGuid();
        Assert.Equal("full", (await Detail(owner, fullId)).GetProperty("flow").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/cases/{fullId}/convert-to-full", null)).StatusCode);
    }

    [Fact]
    public async Task Primary_intake_roundtrips_on_business_settings()
    {
        var (owner, _) = await api.NewBusinessAsync(businessType: "quick_service");
        var before = await Json(await owner.GetAsync("/api/v1/settings/business"));
        Assert.Equal("auto", before.GetProperty("primaryIntake").GetString());
        var saved = await Json(await owner.PutAsJsonAsync("/api/v1/settings/business", new { primaryIntake = "quick" }));
        Assert.Equal("quick", saved.GetProperty("primaryIntake").GetString());
        var me = await Json(await owner.GetAsync("/api/v1/me"));
        Assert.Equal("quick", me.GetProperty("business").GetProperty("primaryIntake").GetString());
        var bad = await owner.PutAsJsonAsync("/api/v1/settings/business", new { primaryIntake = "later" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }
}
