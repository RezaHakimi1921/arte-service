using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 58 §7 / §8.1 — acquisition channel at sign-up and ExcludeFromStats.</summary>
[Collection(ApiCollection.Name)]
public sealed class SignupChannelTests(ArteApiFactory api)
{
    [Fact]
    public async Task Signup_stores_channel_and_is_included_in_stats()
    {
        var (client, _) = await api.LoginAsync(ArteApiFactory.NewMobile());
        var res = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "مریم کانالی",
            businessType = "motorcycle_repair", serviceKeys = new[] { "moto.periodic" },
            acquisitionSource = "other",
            acquisitionOther = "نمایشگاه موتور",
            utmSource = "instagram",
            utmMedium = "social",
            utmCampaign = "festival100",
            referrerHost = "https://l.instagram.com/?u=x",
        });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var tenantId = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        var t = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == tenantId);
        Assert.False(t.ExcludeFromStats);
        Assert.Equal(AcquisitionSources.Other, t.AcquisitionSource);
        Assert.Equal("نمایشگاه موتور", t.AcquisitionOther);
        Assert.Equal("instagram", t.UtmSource);
        Assert.Equal("social", t.UtmMedium);
        Assert.Equal("festival100", t.UtmCampaign);
        Assert.Equal("l.instagram.com", t.ReferrerHost);
    }

    [Fact]
    public async Task Admin_created_branch_is_excluded_from_stats_by_default()
    {
        var ownerMobile = ArteApiFactory.NewMobile();
        var (_, first) = await api.NewBusinessAsync(ownerMobile);

        var adminMobile = ArteApiFactory.NewMobile();
        var (admin, _) = await api.LoginAsync(adminMobile);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Users.Where(u => u.Mobile == adminMobile)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        }

        var branchRes = await admin.PostAsJsonAsync("/api/v1/admin/branches", new
        {
            name = "شعبه ادمین آمار",
            newBrandName = "برند آمار",
            ownerMobile,
            businessType = "motorcycle_repair",
            copyFromId = first,
        });
        Assert.True(branchRes.IsSuccessStatusCode, await branchRes.Content.ReadAsStringAsync());
        var secondId = (await branchRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var t = await db.Tenants.AsNoTracking().SingleAsync(x => x.Id == secondId);
            Assert.True(t.ExcludeFromStats);
        }
    }

    [Fact]
    public async Task Admin_can_toggle_exclude_from_stats_and_filter_by_acquisition()
    {
        var (client, tenantId) = await api.NewBusinessAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Tenants.Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.AcquisitionSource, AcquisitionSources.Instagram)
                    .SetProperty(t => t.ExcludeFromStats, false));
        }

        var adminMobile = ArteApiFactory.NewMobile();
        var (admin, _) = await api.LoginAsync(adminMobile);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            await db.Users.Where(u => u.Mobile == adminMobile)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsPlatformAdmin, true));
        }

        var patch = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/admin/businesses/{tenantId}")
        {
            Content = JsonContent.Create(new { excludeFromStats = true }),
        });
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/businesses?acquisitionSource=instagram&excludeFromStats=true");
        Assert.Contains(list.EnumerateArray(), r => r.GetProperty("id").GetGuid() == tenantId
            && r.GetProperty("excludeFromStats").GetBoolean()
            && r.GetProperty("acquisitionSource").GetString() == AcquisitionSources.Instagram);

        var detail = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/businesses/{tenantId}");
        Assert.True(detail.GetProperty("excludeFromStats").GetBoolean());
        Assert.Equal(AcquisitionSources.Instagram, detail.GetProperty("acquisitionSource").GetString());
    }

    [Fact]
    public async Task Signup_without_acquisition_is_rejected()
    {
        var (client, _) = await api.LoginAsync(ArteApiFactory.NewMobile());
        var res = await client.PostAsJsonAsync("/api/v1/tenants", new
        {
            ownerName = "بدون کانال",
            businessType = "motorcycle_repair", serviceKeys = new[] { "moto.periodic" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("acquisitionSource", body);
    }

    [Fact]
    public void SignupChannel_clips_referrer_to_host()
    {
        Assert.Equal("www.google.com", SignupChannel.ReferrerHost("https://www.google.com/search?q=arte"));
        Assert.Equal("instagram.com", SignupChannel.ReferrerHost("instagram.com/p/x"));
        Assert.Null(SignupChannel.ReferrerHost("  "));
    }
}
