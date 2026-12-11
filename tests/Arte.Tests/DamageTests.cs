using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class DamageTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Guid Primary(JsonElement detail) =>
        detail.GetProperty("transitions").EnumerateArray().First(t => t.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid();

    private static async Task<JsonElement> RunTransition(HttpClient client, Guid caseId, Guid transitionId) =>
        await Json(await client.PostAsJsonAsync($"/api/v1/cases/{caseId}/transitions/{transitionId}", new { }));

    private static async Task<(Guid Id, string Code)> OpenCase(HttpClient owner, string? bodyStatus = null)
    {
        var mobile = ArteApiFactory.NewMobile();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile, customerName = "خسارت", request = "تست",
            newAsset = new { title = "هوندا", kind = "motorcycle" },
            bodyStatus,
        }))).GetProperty("id").GetGuid();
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        var code = detail.GetProperty("trackingCode").GetString()!;
        return (id, code);
    }

    private static async Task DeliverAsync(HttpClient owner, Guid caseId)
    {
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{caseId}"));
        foreach (var _ in new[] { "diagnosing", "repairing", "review", "ready", "delivered" })
        {
            detail = await RunTransition(owner, caseId, Primary(detail));
        }
        Assert.Equal("delivered", detail.GetProperty("stage").GetProperty("key").GetString());
    }

    [Fact]
    public async Task Owner_creates_customer_damage_technician_gets_403_other_tenant_404()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (otherOwner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);

        var damage = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 5_000_000, internalNote = "خط خطی باک" }));
        Assert.Equal(5_000_000, damage.GetProperty("amountRials").GetInt64());
        Assert.Equal(5_000_000, damage.GetProperty("remainingRials").GetInt64());

        var techMobile = ArteApiFactory.NewMobile();
        await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" }));
        var (tech, _) = await api.LoginAsync(techMobile);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherOwner.GetAsync($"/api/v1/cases/{id}/customer-damages")).StatusCode);
    }

    [Fact]
    public async Task Tracking_shows_damage_summary_without_internal_note_when_flag_on()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, code) = await OpenCase(owner);
        var secret = "این یادداشت داخلی نباید برود";
        var created = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 2_000_000, internalNote = secret, showReportToCustomer = true, showMediaToCustomer = false }));

        var body = await api.Client().GetStringAsync($"/api/v1/track/{code}");
        Assert.DoesNotContain(secret, body);
        var track = JsonDocument.Parse(body).RootElement;
        var damages = track.GetProperty("customerDamages").EnumerateArray().ToList();
        Assert.Single(damages);
        Assert.Equal(2_000_000, damages[0].GetProperty("amountRials").GetInt64());
        Assert.Equal(JsonValueKind.Null, damages[0].GetProperty("media").ValueKind);
    }

    [Fact]
    public async Task Compensation_maps_discount_and_total_for_customer()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var damage = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 1_000_000 }));
        var damageId = damage.GetProperty("id").GetGuid();

        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "تنه موتور", unitPriceRials = 800_000, status = "used", customerDamageId = damageId,
        }));
        var item = billing.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(800_000, item.GetProperty("discountRials").GetInt64());
        Assert.Equal(0, item.GetProperty("lineTotalRials").GetInt64());
        Assert.Equal(0, billing.GetProperty("money").GetProperty("totalRials").GetInt64());

        var damages = await Json(await owner.GetAsync($"/api/v1/cases/{id}/customer-damages"));
        Assert.Equal(200_000, damages[0].GetProperty("remainingRials").GetInt64());
    }

    [Fact]
    public async Task Customer_link_marks_compensation_apart_from_manual_discount()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, code) = await OpenCase(owner);
        var damage = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 500_000 }));
        var damageId = damage.GetProperty("id").GetGuid();
        await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "شمع", unitPriceRials = 300_000, status = "used", customerDamageId = damageId,
        });
        await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "labor", title = "اجرت", unitPriceRials = 200_000, discountRials = 50_000,
        });

        var track = await Json(await api.Client().GetAsync($"/api/v1/track/{code}"));
        var items = track.GetProperty("items").EnumerateArray().ToList();
        var spark = items.Single(i => i.GetProperty("title").GetString() == "شمع");
        Assert.Equal(damageId, spark.GetProperty("customerDamageId").GetGuid());
        Assert.Equal(300_000, spark.GetProperty("discountRials").GetInt64());
        var money = track.GetProperty("money");
        Assert.Equal(300_000, money.GetProperty("damageCompensationRials").GetInt64());
        Assert.Equal(50_000, money.GetProperty("manualDiscountRials").GetInt64());
    }

    [Fact]
    public async Task Excess_customer_purchase_adds_difference_to_total()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var damage = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 500_000 }));
        var damageId = damage.GetProperty("id").GetGuid();

        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "رینگ", unitPriceRials = 900_000, status = "used",
            customerDamageId = damageId, compensationExcessMode = "customer_purchase",
        }));
        Assert.Equal(400_000, billing.GetProperty("money").GetProperty("totalRials").GetInt64());
    }

    [Fact]
    public async Task Void_damage_requires_reason_and_lists_removed()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var damage = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 1 }));
        var damageId = damage.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest,
            (await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages/{damageId}/void", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages/{damageId}/void", new { reason = "اشتباه" })).StatusCode);
        var list = await Json(await owner.GetAsync($"/api/v1/cases/{id}/customer-damages"));
        Assert.Empty(list.EnumerateArray());
    }

    [Fact]
    public async Task Mark_returned_on_delivered_does_not_reopen_or_change_body_status()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner, bodyStatus: "ok");
        await DeliverAsync(owner, id);

        var before = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        var stageBefore = before.GetProperty("stage").GetProperty("id").GetGuid();
        Assert.Equal("ok", before.GetProperty("bodyStatus").GetString());

        var marked = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/mark-returned",
            new { reason = "همان ایراد برگشت" }));
        Assert.NotEqual(JsonValueKind.Null, marked.GetProperty("returnMarkedAt").ValueKind);
        Assert.Equal(stageBefore, marked.GetProperty("priorStageId").GetGuid());
        Assert.Equal(stageBefore, marked.GetProperty("stageId").GetGuid());

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal("delivered", after.GetProperty("stage").GetProperty("key").GetString());
        Assert.Equal("ok", after.GetProperty("bodyStatus").GetString());
        Assert.Contains(after.GetProperty("timeline").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "case.return_marked");
    }

    [Fact]
    public async Task Damage_can_be_recorded_after_delivery_without_stage_change()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        await DeliverAsync(owner, id);
        var stageId = (await Json(await owner.GetAsync($"/api/v1/cases/{id}"))).GetProperty("stage").GetProperty("id").GetGuid();

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages", new { amountRials = 3_000_000 }));
        var after = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(stageId, after.GetProperty("stage").GetProperty("id").GetGuid());
        Assert.Equal("delivered", after.GetProperty("stage").GetProperty("key").GetString());
    }

    [Fact]
    public async Task Tracking_hides_damage_when_show_flag_off_and_never_leaks_note()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, code) = await OpenCase(owner);
        var secret = "یادداشت محرمانه پنل";
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages",
            new { amountRials = 2_500_000, internalNote = secret, showReportToCustomer = false }));

        var body = await api.Client().GetStringAsync($"/api/v1/track/{code}");
        Assert.DoesNotContain(secret, body);
        var track = JsonDocument.Parse(body).RootElement;
        Assert.Empty(track.GetProperty("customerDamages").EnumerateArray());
    }

    [Fact]
    public async Task Tracking_return_review_then_reopened_notice_without_reason_leak()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, code) = await OpenCase(owner);
        await DeliverAsync(owner, id);
        var secret = "دلیل داخلی برگشتی مخفی";
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/mark-returned", new { reason = secret }));

        var track = JsonDocument.Parse(await api.Client().GetStringAsync($"/api/v1/track/{code}")).RootElement;
        Assert.DoesNotContain(secret, track.GetRawText());
        Assert.Equal("return_review", track.GetProperty("customerNotice").GetProperty("kind").GetString());
        Assert.True(track.GetProperty("returnMarked").GetBoolean());

        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        var reopen = detail.GetProperty("transitions").EnumerateArray()
            .First(t => t.GetProperty("label").GetString()!.Contains("ضمانت"));
        await Json(await owner.PostAsJsonAsync(
            $"/api/v1/cases/{id}/transitions/{reopen.GetProperty("id").GetGuid()}",
            new { reason = "باز برای تست" }));

        var after = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        Assert.NotEqual("delivered", after.GetProperty("stage").GetProperty("key").GetString());
        Assert.False(string.IsNullOrEmpty(after.GetProperty("returnMarkedAt").GetString()));
        Assert.Contains(after.GetProperty("timeline").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "case.return_marked");

        track = JsonDocument.Parse(await api.Client().GetStringAsync($"/api/v1/track/{code}")).RootElement;
        Assert.DoesNotContain(secret, track.GetRawText());
        Assert.Equal("reopened", track.GetProperty("customerNotice").GetProperty("kind").GetString());
        Assert.False(string.IsNullOrEmpty(track.GetProperty("customerNotice").GetProperty("stageName").GetString()));
    }

    [Fact]
    public async Task Case_shop_loss_create_list_and_other_tenant_404()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var assignable = await Json(await owner.GetAsync("/api/v1/staff/assignable"));
        var membershipId = assignable.EnumerateArray().First().GetProperty("id").GetGuid();

        var created = await Json(await owner.PostAsJsonAsync("/api/v1/shop-losses", new
        {
            amountRials = 1_500_000, internalNote = "ابزار شکست", responsibleUserId = membershipId, caseId = id,
        }));
        Assert.Equal(1_500_000, created.GetProperty("amountRials").GetInt64());
        Assert.Equal(id, created.GetProperty("caseId").GetGuid());

        var list = await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"));
        Assert.Single(list.EnumerateArray());
        Assert.Equal(1_500_000, list[0].GetProperty("amountRials").GetInt64());

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/cases/{id}/shop-losses")).StatusCode);
    }

    [Fact]
    public async Task Shop_loss_case_service_fills_responsible_and_rejects_another_case()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (other, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "moto.engine", "moto.brakes" } });
        var performer = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PatchAsJsonAsync($"/api/v1/staff/{performer}", new { displayName = "مهدی" })).StatusCode);

        var (id, _) = await OpenCase(owner);
        var detail = await Json(await owner.GetAsync($"/api/v1/cases/{id}"));
        var caseNumber = detail.GetProperty("number").GetInt64();
        var engine = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services", new { catalogKey = "moto.engine" }))).GetProperty("id").GetGuid();
        var brakes = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services", new { catalogKey = "moto.brakes" }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services/{engine}/performers", new { membershipId = performer }));

        var created = await Json(await owner.PostAsJsonAsync("/api/v1/shop-losses", new
        {
            amountRials = 250_000, internalNote = "زنجیر", caseId = id, caseServiceId = engine,
        }));
        Assert.Equal(performer, created.GetProperty("responsibleUserId").GetGuid());
        Assert.Equal(engine, created.GetProperty("caseServiceId").GetGuid());

        var listed = (await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"))).EnumerateArray().Single();
        Assert.Equal("موتور موتورسیکلت", listed.GetProperty("serviceTitle").GetString());
        Assert.Equal(caseNumber, listed.GetProperty("caseNumber").GetInt64());
        Assert.Equal("مهدی", listed.GetProperty("responsibleName").GetString());

        var (otherCase, _) = await OpenCase(owner);
        var wrong = await owner.PostAsJsonAsync("/api/v1/shop-losses", new
        {
            amountRials = 100_000, responsibleUserId = performer, caseId = otherCase, caseServiceId = engine,
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("caseServiceId", await wrong.Content.ReadAsStringAsync());

        var patched = await Json(await owner.PatchAsJsonAsync($"/api/v1/shop-losses/{created.GetProperty("id").GetGuid()}", new { caseServiceId = brakes, responsibleUserId = performer }));
        Assert.Equal(brakes, patched.GetProperty("caseServiceId").GetGuid());
        Assert.Equal("ترمز موتور", (await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses")))[0].GetProperty("serviceTitle").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/cases/{id}/shop-losses")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsJsonAsync($"/api/v1/shop-losses/{created.GetProperty("id").GetGuid()}", new { amountRials = 1 })).StatusCode);
    }

    [Fact]
    public async Task Removing_compensation_item_soft_deletes_its_shop_loss_and_restore_brings_it_back()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, itemId, lossId) = await AddShopLossPart(owner, price: 900_000, credit: 500_000);

        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync($"/api/v1/cases/{id}/items/{itemId}")).StatusCode);
        Assert.Empty((await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"))).EnumerateArray());

        await Json(await owner.PostAsync($"/api/v1/cases/{id}/items/{itemId}/restore", null));
        var restored = await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"));
        Assert.Equal(lossId, restored.EnumerateArray().Single().GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Cancelling_service_soft_deletes_the_compensation_shop_loss()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "moto.engine" } });
        var (id, _) = await OpenCase(owner);
        var svcId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services", new { catalogKey = "moto.engine" }))).GetProperty("id").GetGuid();
        var (_, _, lossId) = await AddShopLossPart(owner, price: 900_000, credit: 500_000, caseId: id, caseServiceId: svcId);
        Assert.Equal(lossId, (await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses")))[0].GetProperty("id").GetGuid());

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/services/{svcId}/status",
            new { status = "cancelled", reason = "لغو تست", itemsAction = "remove" }));
        Assert.Empty((await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"))).EnumerateArray());
    }

    [Fact]
    public async Task Marking_compensation_part_needed_soft_deletes_shop_loss_until_used_again()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, itemId, lossId) = await AddShopLossPart(owner, price: 900_000, credit: 500_000);

        await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{id}/items/{itemId}", new { status = "needed" }));
        Assert.Empty((await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses"))).EnumerateArray());

        await Json(await owner.PatchAsJsonAsync($"/api/v1/cases/{id}/items/{itemId}",
            new { status = "used", compensationExcessMode = "shop_loss" }));
        Assert.Equal(lossId, (await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses")))[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Restore_rejects_when_another_item_already_spent_the_damage_credit()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var damageId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages", new { amountRials = 1_000_000 }))).GetProperty("id").GetGuid();
        var first = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه الف", unitPriceRials = 1_000_000, status = "used", customerDamageId = damageId,
        }));
        var itemA = first.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "قطعه الف").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync($"/api/v1/cases/{id}/items/{itemA}")).StatusCode);

        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه ب", unitPriceRials = 1_000_000, status = "used", customerDamageId = damageId,
        }));
        var blocked = await owner.PostAsync($"/api/v1/cases/{id}/items/{itemA}/restore", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("ماندهٔ بستانکاری", await blocked.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Restore_allows_shop_loss_excess_and_a_customer_purchase_whose_credit_still_fits()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, shopItem, _) = await AddShopLossPart(owner, price: 900_000, credit: 500_000);
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync($"/api/v1/cases/{id}/items/{shopItem}")).StatusCode);
        await Json(await owner.PostAsync($"/api/v1/cases/{id}/items/{shopItem}/restore", null));

        var (other, _) = await api.NewBusinessAsync();
        var (otherId, _) = await OpenCase(other);
        var damageId = (await Json(await other.PostAsJsonAsync($"/api/v1/cases/{otherId}/customer-damages", new { amountRials = 500_000 }))).GetProperty("id").GetGuid();
        var billing = await Json(await other.PostAsJsonAsync($"/api/v1/cases/{otherId}/items", new
        {
            kind = "part", title = "خرید مشتری", unitPriceRials = 900_000, status = "used",
            customerDamageId = damageId, compensationExcessMode = "customer_purchase",
        }));
        var itemId = billing.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "خرید مشتری").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await other.DeleteAsync($"/api/v1/cases/{otherId}/items/{itemId}")).StatusCode);
        await Json(await other.PostAsync($"/api/v1/cases/{otherId}/items/{itemId}/restore", null));
    }

    [Fact]
    public async Task Void_damage_is_blocked_while_a_compensation_item_is_linked()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var (id, _) = await OpenCase(owner);
        var damageId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages", new { amountRials = 1_000_000 }))).GetProperty("id").GetGuid();
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "جبرانی", unitPriceRials = 1_000_000, status = "used", customerDamageId = damageId,
        }));
        var itemId = billing.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "جبرانی").GetProperty("id").GetGuid();

        var blocked = await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages/{damageId}/void", new { reason = "اشتباه" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("تا قطعهٔ جبرانی وصل است ابطال خسارت ممکن نیست.", await blocked.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync($"/api/v1/cases/{id}/items/{itemId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages/{damageId}/void", new { reason = "اشتباه" })).StatusCode);
    }

    [Fact]
    public async Task Compensation_shop_loss_responsible_follows_performer_then_assignee()
    {
        var (owner, _) = await api.NewBusinessAsync();
        await owner.PutAsJsonAsync("/api/v1/settings/business", new { offeredServiceKeys = new[] { "moto.engine" } });
        var assignee = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician" }))).GetProperty("id").GetGuid();
        var performer = (await Json(await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = ArteApiFactory.NewMobile(), role = "technician" }))).GetProperty("id").GetGuid();

        var withService = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "خسارت", request = "تست", assigneeId = assignee,
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        var svcId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{withService}/services", new { catalogKey = "moto.engine" }))).GetProperty("id").GetGuid();
        await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{withService}/services/{svcId}/performers", new { membershipId = performer }));
        var (_, _, lossOnService) = await AddShopLossPart(owner, 900_000, 500_000, withService, svcId);
        var serviceLoss = (await Json(await owner.GetAsync($"/api/v1/cases/{withService}/shop-losses"))).EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == lossOnService);
        Assert.Equal(performer, serviceLoss.GetProperty("responsibleUserId").GetGuid());
        Assert.Equal(svcId, serviceLoss.GetProperty("caseServiceId").GetGuid());

        var assigned = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "خسارت", request = "تست", assigneeId = assignee,
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        await AddShopLossPart(owner, 900_000, 500_000, assigned, null);
        Assert.Equal(assignee, (await Json(await owner.GetAsync($"/api/v1/cases/{assigned}/shop-losses")))[0].GetProperty("responsibleUserId").GetGuid());
        Assert.Equal(JsonValueKind.Null, (await Json(await owner.GetAsync($"/api/v1/cases/{assigned}/shop-losses")))[0].GetProperty("caseServiceId").ValueKind);

        var plain = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "خسارت", request = "تست",
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();
        await AddShopLossPart(owner, 900_000, 500_000, plain, null);
        var ownerId = (await Json(await owner.GetAsync("/api/v1/staff"))).EnumerateArray()
            .Single(s => s.GetProperty("role").GetString() == "owner").GetProperty("id").GetGuid();
        Assert.Equal(ownerId, (await Json(await owner.GetAsync($"/api/v1/cases/{plain}/shop-losses")))[0].GetProperty("responsibleUserId").GetGuid());
    }

    private static async Task<(Guid CaseId, Guid ItemId, Guid LossId)> AddShopLossPart(
        HttpClient owner, long price, long credit, Guid? caseId = null, Guid? caseServiceId = null)
    {
        var id = caseId ?? (await OpenCase(owner)).Id;
        var damageId = (await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/customer-damages", new { amountRials = credit }))).GetProperty("id").GetGuid();
        var billing = await Json(await owner.PostAsJsonAsync($"/api/v1/cases/{id}/items", new
        {
            kind = "part", title = "قطعه جبرانی", unitPriceRials = price, status = "used",
            customerDamageId = damageId, compensationExcessMode = "shop_loss", caseServiceId,
        }));
        var itemId = billing.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "قطعه جبرانی").GetProperty("id").GetGuid();
        var lossId = (await Json(await owner.GetAsync($"/api/v1/cases/{id}/shop-losses")))[0].GetProperty("id").GetGuid();
        return (id, itemId, lossId);
    }
}