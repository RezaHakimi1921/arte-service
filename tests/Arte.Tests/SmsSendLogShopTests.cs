using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsSendLogShopTests(ArteApiFactory api)
{
    private async Task SeedAsync(params SmsSendLog[] rows)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        db.SmsSendLogs.AddRange(rows);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Shop_lists_own_logs_hides_otp_and_other_tenant()
    {
        var (shopA, tenantA) = await api.NewBusinessAsync();
        var (_, tenantB) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var marker = $"shop-log-{Guid.CreateVersion7():N}";
        await SeedAsync(
            new SmsSendLog
            {
                TenantId = tenantA,
                MessageKey = MessageKeys.CaseOpened,
                Mobile = mobile,
                Status = SmsSendLogStatuses.Sent,
                Parts = 1,
                BodyText = marker,
                CreatedAt = DateTimeOffset.UtcNow,
            },
            new SmsSendLog
            {
                TenantId = tenantA,
                MessageKey = MessageKeys.AuthOtp,
                Mobile = LoggingSmsProvider.MaskMobile(mobile),
                Status = SmsSendLogStatuses.Sent,
                Parts = 1,
                BodyText = "otp-must-hide",
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(1),
            },
            new SmsSendLog
            {
                TenantId = tenantB,
                MessageKey = MessageKeys.CaseOpened,
                Mobile = ArteApiFactory.NewMobile(),
                Status = SmsSendLogStatuses.Sent,
                Parts = 1,
                BodyText = "other-tenant",
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(2),
            });

        var page = await shopA.GetFromJsonAsync<JsonElement>("/api/v1/sms/send-logs");
        Assert.NotNull(page);
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, r => r.GetProperty("bodyText").GetString() == marker);
        Assert.DoesNotContain(items, r => r.GetProperty("bodyText").GetString() == "otp-must-hide");
        Assert.DoesNotContain(items, r => r.GetProperty("bodyText").GetString() == "other-tenant");
        Assert.DoesNotContain(items, r => r.GetProperty("messageKey").GetString() == MessageKeys.AuthOtp);
    }

    [Fact]
    public async Task Shop_without_reports_permission_is_forbidden()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var techMobile = ArteApiFactory.NewMobile();
        var invite = await owner.PostAsJsonAsync("/api/v1/staff", new { mobile = techMobile, role = "technician" });
        Assert.True(invite.IsSuccessStatusCode, await invite.Content.ReadAsStringAsync());
        var (tech, _) = await api.LoginAsync(techMobile);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/sms/send-logs")).StatusCode);
    }

    [Fact]
    public async Task Shop_otp_message_key_filter_returns_empty()
    {
        var (shop, tenantId) = await api.NewBusinessAsync();
        await SeedAsync(new SmsSendLog
        {
            TenantId = tenantId,
            MessageKey = MessageKeys.AuthOtp,
            Mobile = "0912***0000",
            Status = SmsSendLogStatuses.Sent,
            Parts = 1,
            BodyText = "hidden",
            CreatedAt = DateTimeOffset.UtcNow,
        });

        var page = await shop.GetFromJsonAsync<JsonElement>($"/api/v1/sms/send-logs?messageKey={MessageKeys.AuthOtp}");
        Assert.NotNull(page);
        Assert.Empty(page.GetProperty("items").EnumerateArray());
    }
}
