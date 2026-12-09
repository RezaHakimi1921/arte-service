using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Sms;
using Arte.Core.Data;
using Arte.Core.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

[Collection(ApiCollection.Name)]
public sealed class SmsSendLogAdminTests(ArteApiFactory api)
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

    private async Task SeedAsync(params SmsSendLog[] rows)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
        db.SmsSendLogs.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static Guid? GuidOrNull(JsonElement el) =>
        el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : el.GetGuid();

    [Fact]
    public async Task Admin_lists_send_logs_and_non_admin_is_forbidden()
    {
        var (shop, tenantId) = await api.NewBusinessAsync();
        var mobile = ArteApiFactory.NewMobile();
        var marker = $"پذیرش-{Guid.CreateVersion7():N}";
        await SeedAsync(new SmsSendLog
        {
            TenantId = tenantId,
            MessageKey = MessageKeys.CaseOpened,
            Mobile = mobile,
            Status = SmsSendLogStatuses.Sent,
            Parts = 1,
            Provider = "smartx",
            BodyText = marker,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        Assert.Equal(HttpStatusCode.Forbidden, (await shop.GetAsync("/api/v1/admin/sms/send-logs")).StatusCode);

        using var admin = await AdminAsync();
        // Scope to this tenant so OTP rows (TenantId null) from the shared test DB never hit GetGuid().
        var page = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?tenantId={tenantId}");
        var row = Assert.Single(page.GetProperty("items").EnumerateArray(),
            r => r.GetProperty("bodyText").GetString() == marker);
        Assert.Equal(tenantId, GuidOrNull(row.GetProperty("tenantId")));
        Assert.Equal(MessageKeys.CaseOpened, row.GetProperty("messageKey").GetString());
        Assert.Equal(mobile, row.GetProperty("mobile").GetString());
    }

    [Fact]
    public async Task Filters_by_tenant_status_message_key_and_mobile()
    {
        var (_, a) = await api.NewBusinessAsync();
        var (_, b) = await api.NewBusinessAsync();
        var mobileA = ArteApiFactory.NewMobile();
        var mobileB = ArteApiFactory.NewMobile();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
        await SeedAsync(
            new SmsSendLog
            {
                TenantId = a, MessageKey = MessageKeys.CaseOpened, Mobile = mobileA,
                Status = SmsSendLogStatuses.Sent, Parts = 1, BodyText = "a-opened", CreatedAt = t0,
            },
            new SmsSendLog
            {
                TenantId = a, MessageKey = MessageKeys.CaseReady, Mobile = mobileA,
                Status = SmsSendLogStatuses.Failed, Error = SmsSendErrors.SendFailed, Parts = 0,
                BodyText = "a-ready", CreatedAt = t0.AddMinutes(1),
            },
            new SmsSendLog
            {
                TenantId = b, MessageKey = MessageKeys.CaseOpened, Mobile = mobileB,
                Status = SmsSendLogStatuses.Sent, Parts = 1, BodyText = "b-opened", CreatedAt = t0.AddMinutes(2),
            });

        using var admin = await AdminAsync();

        var onlyA = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?tenantId={a}");
        Assert.All(onlyA.GetProperty("items").EnumerateArray(), row => Assert.Equal(a, GuidOrNull(row.GetProperty("tenantId"))));

        var failed = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?tenantId={a}&status={SmsSendLogStatuses.Failed}");
        Assert.All(failed.GetProperty("items").EnumerateArray(), row =>
        {
            Assert.Equal(SmsSendLogStatuses.Failed, row.GetProperty("status").GetString());
            Assert.Equal(SmsSendErrors.SendFailed, row.GetProperty("error").GetString());
            Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("errorText").GetString()));
        });

        var opened = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?tenantId={a}&messageKey={MessageKeys.CaseOpened}");
        Assert.All(opened.GetProperty("items").EnumerateArray(),
            row => Assert.Equal(MessageKeys.CaseOpened, row.GetProperty("messageKey").GetString()));

        var byMobile = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?mobile={mobileB}");
        Assert.Contains(byMobile.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("mobile").GetString() == mobileB && GuidOrNull(row.GetProperty("tenantId")) == b);
    }

    [Fact]
    public async Task Otp_row_is_listed_without_real_code_in_body()
    {
        var realMobile = ArteApiFactory.NewMobile();
        var masked = LoggingSmsProvider.MaskMobile(realMobile);
        var marker = $"otp-marker-{Guid.CreateVersion7():N}";
        await SeedAsync(new SmsSendLog
        {
            TenantId = null,
            MessageKey = MessageKeys.AuthOtp,
            Mobile = masked,
            Status = SmsSendLogStatuses.Sent,
            Parts = 1,
            Provider = "iranpayamak",
            BodyText = $"آرته سرویس\nکد ورود: ******\n{marker}",
            CreatedAt = DateTimeOffset.UtcNow,
        });

        using var admin = await AdminAsync();
        // Search by the real number; API must also find the masked OTP row.
        var page = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/admin/sms/send-logs?messageKey={MessageKeys.AuthOtp}&mobile={realMobile}");
        var otp = Assert.Single(page.GetProperty("items").EnumerateArray(),
            row => row.GetProperty("bodyText").GetString()?.Contains(marker) == true
                && row.GetProperty("mobile").GetString() == masked);
        var body = otp.GetProperty("bodyText").GetString() ?? "";
        Assert.Contains("******", body);
        Assert.DoesNotContain("کد ورود: 1", body);
        Assert.DoesNotContain("کد ورود: 2", body);
        Assert.DoesNotContain("کد ورود: 3", body);
        Assert.DoesNotContain("کد ورود: 4", body);
        Assert.DoesNotContain("کد ورود: 5", body);
        Assert.DoesNotContain("کد ورود: 6", body);
        Assert.DoesNotContain("کد ورود: 7", body);
        Assert.DoesNotContain("کد ورود: 8", body);
        Assert.DoesNotContain("کد ورود: 9", body);
        Assert.DoesNotContain("کد ورود: 0", body);
        Assert.Equal(masked, otp.GetProperty("mobile").GetString());
        Assert.Null(GuidOrNull(otp.GetProperty("tenantId")));
    }
}
