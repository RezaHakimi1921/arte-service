using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace Arte.Tests;

[Collection(OtpGlobalCapCollection.Name)]
public sealed class OtpGlobalCapTests(OtpGlobalCapApiFactory api)
{
    [Fact]
    public async Task Global_daily_cap_blocks_after_limit_with_different_mobiles()
    {
        var client = api.Client();
        for (var i = 0; i < 3; i++)
        {
            var res = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile = ArteApiFactory.NewMobile() });
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        }

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile = ArteApiFactory.NewMobile() });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }
}

public sealed class OtpGlobalCapApiFactory : ArteApiFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Otp:MaxPerDayGlobal", "3");
        builder.UseSetting("Otp:WarnGlobalDailyAt", "2");
        builder.UseSetting("Otp:MaxPerMobilePerHour", "100");
    }
}

[CollectionDefinition(Name)]
public sealed class OtpGlobalCapCollection : ICollectionFixture<OtpGlobalCapApiFactory>
{
    public const string Name = "otp-global-cap";
}