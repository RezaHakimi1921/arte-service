using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class CustomerDirectoryTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Customer_list_shows_vehicle_visits_and_payments()
    {
        var (owner, tenant) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile,
            customerName = "علی رضایی",
            newAsset = new { title = "هوندا CG", identifier = "123-45678" },
            request = "روغن",
        }));
        var caseId = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments", new { amountRials = 250_000, method = "cash" })).StatusCode);

        var list = await Json(await owner.GetAsync($"/api/v1/customers?q={mobile}"));
        var row = list.EnumerateArray().Single();
        Assert.Equal("هوندا CG", row.GetProperty("vehicleTitle").GetString());
        Assert.Equal(1, row.GetProperty("visitCount").GetInt32());
        Assert.Equal(250_000, row.GetProperty("valueRials").GetInt64());

        var id = row.GetProperty("id").GetGuid();
        var view = await Json(await owner.GetAsync($"/api/v1/customers/{id}"));
        Assert.Equal(1, view.GetProperty("visitCount").GetInt32());
        Assert.Equal(250_000, view.GetProperty("valueRials").GetInt64());
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("lastVisitAt").ValueKind);

        var (other, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/customers/{id}")).StatusCode);

        var techMobile = ArteApiFactory.NewMobile();
        (await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" })).EnsureSuccessStatusCode();
        var (tech, _) = await api.LoginAsync(techMobile);
        await ArteApiFactory.SelectAsync(tech, tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync($"/api/v1/customers/{id}")).StatusCode);
    }

    [Fact]
    public async Task Customer_mobile_must_be_09_and_eleven_digits_and_cannot_change()
    {
        var (owner, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/v1/customers", new { mobile = "02123456789", fullName = "علی" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/v1/customers", new { mobile = "9123456789", fullName = "علی" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/v1/customers", new { mobile = "0912123456", fullName = "علی" })).StatusCode);

        var mobile = ArteApiFactory.NewMobile();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/customers", new { mobile, fullName = "علی رضایی" }));
        var id = created.GetProperty("id").GetGuid();

        var changed = await owner.PatchAsJsonAsync($"/api/v1/customers/{id}", new { mobile = ArteApiFactory.NewMobile(), fullName = "حسن رضایی" });
        Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);

        var renamed = await Json(await owner.PatchAsJsonAsync($"/api/v1/customers/{id}", new { fullName = "حسن رضایی", notes = "یادداشت" }));
        Assert.Equal(mobile, renamed.GetProperty("mobile").GetString());
        Assert.Equal("حسن رضایی", renamed.GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task Case_list_filters_by_customer_and_asset_and_credit()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var first = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "رضا", request = "زنجیر",
            newAsset = new { title = "هوندا", identifier = "123-45678" },
        }));
        var case1 = first.GetProperty("id").GetGuid();
        var detail1 = await Json(await owner.GetAsync($"/api/v1/cases/{case1}"));
        var customerId = detail1.GetProperty("customer").GetProperty("id").GetGuid();
        var asset1 = detail1.GetProperty("asset").GetProperty("id").GetGuid();

        var second = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "رضا", request = "روغن",
            newAsset = new { title = "ویو", identifier = "987-65432" },
        }));
        var case2 = second.GetProperty("id").GetGuid();
        var detail2 = await Json(await owner.GetAsync($"/api/v1/cases/{case2}"));
        var asset2 = detail2.GetProperty("asset").GetProperty("id").GetGuid();
        Assert.NotEqual(asset1, asset2);

        var byCustomer = await Json(await owner.GetAsync($"/api/v1/cases?all=true&customerId={customerId}"));
        Assert.Equal(2, byCustomer.GetArrayLength());

        var byAsset = await Json(await owner.GetAsync($"/api/v1/cases?all=true&customerId={customerId}&assetId={asset1}"));
        Assert.Equal(case1, byAsset.EnumerateArray().Single().GetProperty("id").GetGuid());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{case1}/items",
            new { kind = "labor", title = "اجرت", unitPriceRials = 5_000_000 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{case1}/payments",
            new { amountRials = 1_000_000, method = "cash" }));
        await DeliverOnCredit(owner, case1);

        // Open case with a remaining balance also counts as بدهکار (not only delivered نسیه).
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{case2}/items",
            new { kind = "labor", title = "اجرت باز", unitPriceRials = 2_000_000 }));

        var credit = await Json(await owner.GetAsync($"/api/v1/cases?all=true&customerId={customerId}&credit=true"));
        var creditIds = credit.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Contains(case1, creditIds);
        Assert.Contains(case2, creditIds);
        Assert.True(credit.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == case1).GetProperty("isCredit").GetBoolean());
        Assert.False(credit.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == case2).GetProperty("isCredit").GetBoolean());

        var (other, _) = await api.NewBusinessAsync();
        var foreign = await Json(await other.GetAsync($"/api/v1/cases?all=true&customerId={customerId}"));
        Assert.Equal(0, foreign.GetArrayLength());
    }

    [Fact]
    public async Task Debt_sums_open_and_delivered_balances_and_ignores_voided_payments()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "بدهکار", request = "تعمیر",
            newAsset = new { title = "سی جی", identifier = "111-22222" },
        }));
        var caseId = created.GetProperty("id").GetGuid();
        var customerId = (await Json(await owner.GetAsync($"/api/v1/cases/{caseId}")))
            .GetProperty("customer").GetProperty("id").GetGuid();

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "labor", title = "اجرت", unitPriceRials = 10_000_000 }));
        var pay = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments",
            new { amountRials = 4_000_000, method = "cash" }));
        var payId = pay.GetProperty("payments").EnumerateArray().Last().GetProperty("id").GetGuid();
        await Json(await owner.DeleteAsync($"/api/v1/cases/{caseId}/payments/{payId}"));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/payments",
            new { amountRials = 2_000_000, method = "cash" }));

        // Still open: مانده باید در بدهی مشتری بیاید (مثل CASE-39 حکیمی).
        var openView = await Json(await owner.GetAsync($"/api/v1/customers/{customerId}"));
        Assert.Equal(8_000_000, openView.GetProperty("debtRials").GetInt64());

        await DeliverOnCredit(owner, caseId);

        var view = await Json(await owner.GetAsync($"/api/v1/customers/{customerId}"));
        Assert.Equal(8_000_000, view.GetProperty("debtRials").GetInt64());

        var list = await Json(await owner.GetAsync($"/api/v1/customers?q={mobile}"));
        Assert.Equal(8_000_000, list.EnumerateArray().Single().GetProperty("debtRials").GetInt64());
    }

    [Fact]
    public async Task Delete_blocked_for_open_cases_and_debt_needs_force()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var created = await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "حذف", request = "سرویس",
            newAsset = new { title = "ویو", identifier = "333-44444" },
        }));
        var caseId = created.GetProperty("id").GetGuid();
        var customerId = (await Json(await owner.GetAsync($"/api/v1/cases/{caseId}")))
            .GetProperty("customer").GetProperty("id").GetGuid();

        var openBlock = await owner.DeleteAsync($"/api/v1/customers/{customerId}");
        Assert.Equal(HttpStatusCode.Conflict, openBlock.StatusCode);
        Assert.Contains("has_open_cases", await openBlock.Content.ReadAsStringAsync());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/items",
            new { kind = "labor", title = "اجرت", unitPriceRials = 3_000_000 }));
        await DeliverOnCredit(owner, caseId);

        var debtBlock = await owner.DeleteAsync($"/api/v1/customers/{customerId}");
        Assert.Equal(HttpStatusCode.Conflict, debtBlock.StatusCode);
        var debtBody = await debtBlock.Content.ReadAsStringAsync();
        Assert.Contains("has_debt", debtBody);
        Assert.Contains("3000000", debtBody.Replace(",", ""));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/customers/{customerId}?force=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/customers/{customerId}")).StatusCode);
    }

    [Fact]
    public async Task Customer_list_paginates_by_last_visit_without_duplicates()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 35; i++)
        {
            var created = await Json(await owner.PostAsJsonAsync("/api/v1/customers", new
            {
                mobile = ArteApiFactory.NewMobile(),
                fullName = $"مشتری {i:D2}",
            }));
            ids.Add(created.GetProperty("id").GetGuid());
        }

        // Newest visit: intake on the oldest-created customer so they rise to the top.
        var bump = ids[0];
        var cust = await Json(await owner.GetAsync($"/api/v1/customers/{bump}"));
        var mobile = cust.GetProperty("mobile").GetString();
        await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "مشتری ۰۰", request = "بازدید",
            newAsset = new { title = "تست", identifier = "555-66666" },
        }));

        var page1 = await Json(await owner.GetAsync("/api/v1/customers?page=1"));
        var page2 = await Json(await owner.GetAsync("/api/v1/customers?page=2"));
        Assert.Equal(30, page1.GetArrayLength());
        Assert.Equal(5, page2.GetArrayLength());

        var all = page1.EnumerateArray().Concat(page2.EnumerateArray()).Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(bump, page1[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Customer_search_finds_moto_plate_and_mobile()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "پلاک‌جو", request = "روغن",
            newAsset = new { title = "هوندا", identifier = "777-88888" },
        }));

        var byPlate = await Json(await owner.GetAsync("/api/v1/customers?q=777-88888"));
        Assert.Equal(1, byPlate.GetArrayLength());
        Assert.Equal("پلاک‌جو", byPlate[0].GetProperty("fullName").GetString());

        var byMobile = await Json(await owner.GetAsync($"/api/v1/customers?q={mobile}"));
        Assert.Equal(1, byMobile.GetArrayLength());
    }

    private static async Task DeliverOnCredit(HttpClient owner, Guid caseId)
    {
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "ready")
        {
            var primary = detail.GetProperty("transitions").EnumerateArray()
                .First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{primary}", new { }));
        }
        var deliver = detail.GetProperty("transitions").EnumerateArray()
            .First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
        detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{deliver}",
            new { allowCredit = true, creditDueAt = DateTimeOffset.UtcNow.AddDays(7) }));
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());
    }
}
