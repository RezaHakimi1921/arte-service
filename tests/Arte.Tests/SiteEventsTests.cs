using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Anonymous landing funnel (doc 58 §6).</summary>
[Collection(ApiCollection.Name)]
public sealed class SiteEventsTests(ArteApiFactory api)
{
    private async Task<HttpClient> AdminAsync()
    {
        var mobile = ArteApiFactory.NewMobile();
        var (client, _) = await api.LoginAsync(mobile);
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ArteDbContext>().Users.Where(u => u.Mobile == mobile)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        return client;
    }

    [Fact]
    public async Task Public_events_accepts_allowed_names_and_skips_unknown()
    {
        var anon = api.CreateClient();
        var vid = Guid.NewGuid();
        var res = await anon.PostAsJsonAsync("/api/v1/public/events", new
        {
            events = new object[]
            {
                new { name = "page_view", visitorId = vid, utmSource = "instagram", device = "mobile", placement = (string?)null },
                new { name = "cta_click", visitorId = vid, utmSource = "instagram", device = "mobile", placement = "hero" },
                new { name = "hack_me", visitorId = vid, device = "mobile" },
                new { name = "page_view", visitorId = (Guid?)null },
            },
        });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var body = (await res.Content.ReadFromJsonAsync<JsonElement>())!;
        Assert.Equal(2, body.GetProperty("inserted").GetInt32());
    }

    [Fact]
    public async Task Public_events_rejects_oversized_batch()
    {
        var anon = api.CreateClient();
        var vid = Guid.NewGuid();
        var tooMany = Enumerable.Range(0, 21).Select(_ => new { name = "page_view", visitorId = vid }).ToArray();
        var res = await anon.PostAsJsonAsync("/api/v1/public/events", new { events = tooMany });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Admin_summary_shows_funnel_and_shop_is_forbidden()
    {
        var anon = api.CreateClient();
        var vid = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await anon.PostAsJsonAsync("/api/v1/public/events", new
        {
            events = new[]
            {
                new { name = "page_view", visitorId = vid, utmSource = "instagram", device = "desktop" },
                new { name = "signup_open", visitorId = vid, utmSource = "instagram", device = "desktop" },
                new { name = "signup_completed", visitorId = vid, utmSource = "instagram", device = "desktop" },
            },
        })).StatusCode);

        var admin = await AdminAsync();
        var summary = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/site-events/summary");
        Assert.True(summary.GetProperty("funnel").GetProperty("pageView").GetProperty("count").GetInt32() >= 1);
        Assert.True(summary.GetProperty("funnel").GetProperty("signupCompleted").GetProperty("count").GetInt32() >= 1);
        Assert.True(summary.GetProperty("bySource").GetArrayLength() >= 1);

        var (shop, _) = await api.NewBusinessAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await shop.GetAsync("/api/v1/admin/site-events/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/v1/admin/site-events/summary")).StatusCode);
    }
}
