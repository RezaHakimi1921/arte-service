using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Arte.Tests;

/// <summary>Car intake checklist (doc 59 §8) — off by default; full intake only.</summary>
[Collection(ApiCollection.Name)]
public sealed class CarChecklistTests(ArteApiFactory api)
{
    [Fact]
    public async Task Disabled_by_default_and_create_skips_car_rows()
    {
        var (client, _) = await api.NewBusinessAsync(businessType: "car_repair", serviceKeys: ["car.engine", "oil.engine"]);
        var settings = await client.GetFromJsonAsync<JsonElement>("/api/v1/settings/business");
        Assert.False(settings.GetProperty("carChecklistEnabled").GetBoolean());

        var created = await client.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            requestTypes = new[] { "repair" },
            newAsset = new { title = "پژو ۲۰۶", kind = "car" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>())!.GetProperty("id").GetGuid();
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{id}");
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("motorType").ValueKind);
        Assert.Equal(0, detail.GetProperty("checklist").GetArrayLength());
    }

    [Fact]
    public async Task Enabling_seeds_defaults_and_create_snapshots_car_checklist()
    {
        var (client, _) = await api.NewBusinessAsync(businessType: "car_repair", serviceKeys: ["car.engine", "oil.engine"]);
        var put = await client.PutAsJsonAsync("/api/v1/settings/business", new { carChecklistEnabled = true });
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());

        var template = await client.GetFromJsonAsync<JsonElement>("/api/v1/checklist-templates/car");
        Assert.True(template.GetArrayLength() >= 10);
        Assert.False(template[0].GetProperty("isRequired").GetBoolean());

        var created = await client.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            requestTypes = new[] { "wrenching" },
            newAsset = new { title = "تیبا", kind = "car" },
            motorType = "car",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>())!.GetProperty("id").GetGuid();
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{id}");
        Assert.Equal("car", detail.GetProperty("motorType").GetString());
        Assert.True(detail.GetProperty("checklist").GetArrayLength() >= 10);
    }

    [Fact]
    public async Task Motorcycle_keeps_geared_template_when_car_checklist_on()
    {
        var (client, _) = await api.NewBusinessAsync();
        Assert.True((await client.PutAsJsonAsync("/api/v1/settings/business", new { carChecklistEnabled = true })).IsSuccessStatusCode);
        var seed = await client.PostAsJsonAsync("/api/v1/checklist-templates/geared/defaults", new { });
        Assert.True(seed.IsSuccessStatusCode || seed.StatusCode == HttpStatusCode.Conflict, await seed.Content.ReadAsStringAsync());

        var created = await client.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(),
            requestTypes = new[] { "repair" },
            motorType = "geared",
            newAsset = new { title = "هوندا", kind = "motorcycle" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>())!.GetProperty("id").GetGuid();
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{id}");
        Assert.Equal("geared", detail.GetProperty("motorType").GetString());
        Assert.NotEqual("car", detail.GetProperty("motorType").GetString());
    }

    [Fact]
    public async Task Other_tenant_cannot_see_car_template_rows()
    {
        var (a, _) = await api.NewBusinessAsync(businessType: "car_repair", serviceKeys: ["car.engine"]);
        Assert.True((await a.PutAsJsonAsync("/api/v1/settings/business", new { carChecklistEnabled = true })).IsSuccessStatusCode);
        var rows = await a.GetFromJsonAsync<JsonElement>("/api/v1/checklist-templates/car?includeInactive=true");
        var rowId = rows[0].GetProperty("id").GetGuid();

        var (b, _) = await api.NewBusinessAsync(businessType: "car_repair", serviceKeys: ["car.engine"]);
        var denied = await b.PatchAsJsonAsync($"/api/v1/checklist-templates/items/{rowId}", new { title = "هک" });
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }
}
