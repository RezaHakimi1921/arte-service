using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace Arte.Tests;

[Collection(OtpGlobalCapCollection.Name)]
public sealed class OtpGlobalCapTests(OtpGlobalCapApiFactory api)
{
    /// <summary>
    /// One test on purpose: the cap is shared by everything in this factory, so order matters.
    /// Unknown numbers are blocked at the cap; an existing business owner can still sign in.
    /// </summary>
    [Fact]
    public async Task Global_daily_cap_blocks_unknown_numbers_but_never_existing_staff()
    {
        var owner = ArteApiFactory.NewMobile();
        await api.NewBusinessAsync(owner); // 1 of 3

        var client = api.Client();
        for (var i = 0; i < 2; i++) // 2 and 3 of 3
        {
            var res = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile = ArteApiFactory.NewMobile() });
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        }

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile = ArteApiFactory.NewMobile() });
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);

        var staff = await client.PostAsJsonAsync("/api/v1/auth/otp/request", new { mobile = owner });
        Assert.Equal(HttpStatusCode.Accepted, staff.StatusCode);
    }
}

public sealed class OtpGlobalCapApiFactory : ArteApiFactory
{
    protected override void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("Otp:MaxPerDayGlobal", "3");
        builder.UseSetting("Otp:WarnGlobalDailyAt", "2");
        builder.UseSetting("Otp:MaxPerMobilePerHour", "100");
        builder.UseSetting("Otp:ResendCooldownSeconds", "0");
    }
}

[CollectionDefinition(Name)]
public sealed class OtpGlobalCapCollection : ICollectionFixture<OtpGlobalCapApiFactory>
{
    public const string Name = "otp-global-cap";
}