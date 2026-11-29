using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class BillingTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> OpenCase(HttpClient client, object? extra = null)
    {
        var created = await Json(await client.PostAsJsonAsync("/api/v1/cases", extra ?? new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "مشتری", request = "سرویس",
            newAsset = new { title = "پژو ۲۰۶", identifier = "12ب345-11", kind = "car" },
        }));
        return await Json(await client.GetAsync($"/api/v1/cases/{created.GetProperty("id")}"));
    }

    private static long Money(JsonElement billing, string field) => billing.GetProperty("money").GetProperty(field).GetInt64();

    [Fact]
    public async Task Totals_count_shop_lines_only_and_owner_sees_cost_and_profit()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "part", title = "روغن موتور", quantity = 4, unitPriceRials = 2_000_000, unitCostRials = 1_500_000 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "part", title = "فیلتر (مشتری آورد)", unitPriceRials = 900_000, supplier = "customer" }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "part", title = "لنت (هنوز نرسیده)", unitPriceRials = 3_000_000, status = "needed" }));
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "labor", title = "اجرت تعویض روغن", unitPriceRials = 1_000_000, discountRials = 200_000 }));

        Assert.Equal(8_000_000 + 800_000, Money(billing, "totalRials"));
        Assert.Equal(8_000_000, Money(billing, "partsRials"));
        Assert.Equal(800_000, Money(billing, "laborRials"));
        Assert.Equal(6_000_000, Money(billing, "costRials"));
        Assert.Equal(2_800_000, Money(billing, "profitRials"));
        // Without an assignee, labor defaults to whoever recorded it.
        var labor = billing.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "labor");
        Assert.NotEqual(JsonValueKind.Null, labor.GetProperty("performedBy").ValueKind);
    }

    [Fact]
    public async Task Labor_defaults_to_case_assignee_when_set()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, displayName = "استاد تست", role = "technician" }))).GetProperty("id").GetGuid();
        var c = await OpenCase(owner, new
        {
            mobile = ArteApiFactory.NewMobile(),
            request = "اجرت",
            assigneeId = techId,
            newAsset = new { title = "پراید", kind = "car" },
        });
        var id = c.GetProperty("id");
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "labor", title = "اجرت تست", unitPriceRials = 500_000 }));
        var labor = billing.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "labor");
        Assert.Equal(techId, labor.GetProperty("performedBy").GetGuid());
    }

    [Fact]
    public async Task Technician_adds_labor_on_own_job_but_never_sees_or_sets_purchase_price()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var techId = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }))).GetProperty("id").GetGuid();
        var c = await OpenCase(owner, new
        {
            mobile = ArteApiFactory.NewMobile(), request = "x", assigneeId = techId,
            newAsset = new { title = "پراید", identifier = "45ج678-22", kind = "car" },
        });
        var id = c.GetProperty("id");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "part", title = "شمع", unitPriceRials = 500_000, unitCostRials = 300_000 }));
        var (tech, _) = await api.LoginAsync(techMobile);

        var view = await Json(await tech.GetAsync($"/api/v1/cases/{id}"));
        var billing = view.GetProperty("billing");
        Assert.False(billing.GetProperty("canSeeCost").GetBoolean());
        Assert.Equal(JsonValueKind.Null, billing.GetProperty("money").GetProperty("profitRials").ValueKind);
        Assert.All(billing.GetProperty("items").EnumerateArray(), i => Assert.Equal(JsonValueKind.Null, i.GetProperty("unitCostRials").ValueKind));

        Assert.Equal(HttpStatusCode.BadRequest, (await tech.PostAsJsonAsync($"/api/v1/cases/{id}/items",
            new { kind = "part", title = "x", unitPriceRials = 1, unitCostRials = 1 })).StatusCode);
        await Json(await tech.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "labor", title = "تعویض شمع", unitPriceRials = 300_000 }));
        // Payments are not theirs.
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 1, method = "cash" })).StatusCode);
    }

    [Fact]
    public async Task A_member_who_cannot_see_the_case_cannot_void_its_payments()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");
        var b = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 1_000_000, method = "cash" }));
        var paymentId = b.GetProperty("payments").EnumerateArray().Last().GetProperty("id").GetGuid();

        // A technician who may record payments but has no access to this unassigned case.
        var techMobile = ArteApiFactory.NewMobile();
        var added = await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, displayName = "شاگرد", role = "technician" }));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/v1/staff/{added.GetProperty("id").GetGuid()}",
            new { permissions = new[] { "cases.work", "payments.record" } })).StatusCode);
        var (tech, _) = await api.LoginAsync(techMobile);

        Assert.Equal(HttpStatusCode.NotFound, (await tech.DeleteAsync($"/api/v1/cases/{id}/payments/{paymentId}")).StatusCode);
        // The payment is still there: the owner can void it (a 404 here would mean the technician already did).
        var voided = await Json(await owner.DeleteAsync($"/api/v1/cases/{id}/payments/{paymentId}"));
        Assert.Equal(0, Money(voided, "paidRials"));
        // Manus invoice keeps voided rows visible (with voidedAt) while totals ignore them.
        var row = voided.GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == paymentId);
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("voidedAt").ValueKind);
    }

    [Fact]
    public async Task Deposit_payment_void_and_delivery_on_credit_with_warranty()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "labor", title = "تعمیر گیربکس", unitPriceRials = 10_000_000, warrantyDays = 90 }));
        var b = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 3_000_000, method = "card", note = "بیعانه" }));
        Assert.Equal(7_000_000, Money(b, "balanceRials"));

        var wrong = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 99, method = "cash" }));
        var wrongId = wrong.GetProperty("payments").EnumerateArray().Last().GetProperty("id").GetGuid();
        b = await Json(await owner.DeleteAsync($"/api/v1/cases/{id}/payments/{wrongId}"));
        Assert.Equal(7_000_000, Money(b, "balanceRials"));

        // Walk to "ready".
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "ready")
        {
            var primary = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{primary}", new { }));
        }
        var deliver = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");

        var refused = await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{deliver}", new { });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("balance_due", await refused.Content.ReadAsStringAsync());

        detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{deliver}",
            new { allowCredit = true, creditDueAt = DateTimeOffset.UtcNow.AddDays(7) }));
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("warrantyUntil").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("creditDueAt").ValueKind);

        var receivables = await Json(await owner.GetAsync("/api/v1/receivables"));
        Assert.Equal(7_000_000, receivables.GetProperty("totalRials").GetInt64());
    }

    [Fact]
    public async Task Fully_paid_case_delivers_without_asking()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "service", title = "سرویس کامل", unitPriceRials = 5_000_000 }));
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 5_000_000, method = "cash" }));
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        while (detail.GetProperty("stage").GetProperty("key").GetString() != "delivered")
        {
            var primary = detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id");
            detail = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/transitions/{primary}", new { }));
        }
        Assert.Equal(0, detail.GetProperty("billing").GetProperty("money").GetProperty("balanceRials").GetInt64());
    }

    [Fact]
    public async Task Settled_invoice_rejects_new_payment_and_overpay()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "labor", title = "اجرت", unitPriceRials = 5_000_000 }));
        var afterDeposit = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 2_000_000, method = "cash" }));
        Assert.Equal(3_000_000, Money(afterDeposit, "balanceRials"));

        var over = await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 4_000_000, method = "cash" });
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Equal("over_balance", await ProblemCodeAsync(over));

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 3_000_000, method = "cash" }));
        var again = await owner.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 1, method = "cash" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invoice_settled", await ProblemCodeAsync(again));
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage res)
    {
        var doc = await res.Content.ReadFromJsonAsync<JsonElement>();
        return doc.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Item_soft_delete_and_restore_and_other_business_gets_404()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var c = await OpenCase(owner);
        var id = c.GetProperty("id");
        var b = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "part", title = "باتری", unitPriceRials = 4_000_000 }));
        var itemId = b.GetProperty("items")[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/cases/{id}/items", new { kind = "part", title = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/v1/cases/{id}/items/{itemId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/cases/{id}/payments", new { amountRials = 1, method = "cash" })).StatusCode);

        b = await Json(await owner.DeleteAsync($"/api/v1/cases/{id}/items/{itemId}"));
        Assert.Equal(0, Money(b, "totalRials"));
        b = await Json(await owner.PostAsync($"/api/v1/cases/{id}/items/{itemId}/restore", null));
        Assert.Equal(4_000_000, Money(b, "totalRials"));
    }

    [Fact]
    public async Task Catalog_prefills_lines_and_can_be_deactivated()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var cat = await Json(await owner.PostAsJsonAsync("/api/v1/catalog",
            new { kind = "service", title = "تعویض روغن کامل", defaultPriceRials = 1_200_000, defaultCostRials = 0, defaultWarrantyDays = 30 }));
        var c = await OpenCase(owner);
        var b = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{c.GetProperty("id")}/items", new { catalogItemId = cat.GetProperty("id").GetGuid() }));
        var line = b.GetProperty("items")[0];
        Assert.Equal("تعویض روغن کامل", line.GetProperty("title").GetString());
        Assert.Equal(1_200_000, line.GetProperty("unitPriceRials").GetInt64());
        Assert.Equal(30, line.GetProperty("warrantyDays").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/v1/catalog/{cat.GetProperty("id")}", new { isActive = false })).StatusCode);
        Assert.Equal(0, (await Json(await owner.GetAsync("/api/v1/catalog"))).GetArrayLength());
    }

    /// <summary>Docs/21 #۱۲ — several independent catalog lines in one batch (not a named package).</summary>
    [Fact]
    public async Task Batch_adds_several_catalog_items_at_once()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var pad = await Json(await owner.PostAsJsonAsync("/api/v1/catalog",
            new { kind = "part", title = "لنت ترمز", defaultPriceRials = 2_000_000, defaultCostRials = 1_200_000 }));
        var fluid = await Json(await owner.PostAsJsonAsync("/api/v1/catalog",
            new { kind = "part", title = "روغن ترمز", defaultPriceRials = 500_000, defaultCostRials = 300_000 }));
        var labor = await Json(await owner.PostAsJsonAsync("/api/v1/catalog",
            new { kind = "labor", title = "اجرت تعویض لنت", defaultPriceRials = 800_000 }));
        var c = await OpenCase(owner);
        var id = c.GetProperty("id").GetGuid();

        var body = new
        {
            lines = new object[]
            {
                new { catalogItemId = pad.GetProperty("id").GetGuid(), quantity = 2 },
                new { catalogItemId = fluid.GetProperty("id").GetGuid(), quantity = 1 },
                new { catalogItemId = labor.GetProperty("id").GetGuid() },
            },
        };
        var b = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items/batch", body));
        Assert.Equal(3, b.GetProperty("items").GetArrayLength());
        Assert.Equal(5_300_000, Money(b, "totalRials")); // 2×2M + 0.5M + 0.8M
        Assert.Contains(b.GetProperty("items").EnumerateArray(), i => i.GetProperty("title").GetString() == "لنت ترمز" && i.GetProperty("quantity").GetDecimal() == 2);

        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/v1/cases/{id}/items/batch", body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items/batch",
            new { lines = new object[] { new { catalogItemId = Guid.NewGuid() } } })).StatusCode);
    }
}
