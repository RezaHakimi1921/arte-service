namespace Arte.Api.Options;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "arte-service";
    public string Audience { get; set; } = "arte-service";
    /// <summary>Base64, at least 32 bytes. From the environment, never from appsettings in production.</summary>
    public string Key { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
    /// <summary>A just-rotated refresh token is accepted again within this window (lost response), not treated as theft.</summary>
    public int RefreshReuseGraceSeconds { get; set; } = 30;
}

public sealed class OtpOptions
{
    public const string Section = "Otp";
    /// <summary>Server secret mixed into code hashes, so a leaked database does not reveal live codes.</summary>
    public string Pepper { get; set; } = "";
    public int Digits { get; set; } = 6;
    public int TtlSeconds { get; set; } = 120;
    public int MaxAttempts { get; set; } = 5;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxPerMobilePerHour { get; set; } = 5;
    public int MaxPerIpPerHour { get; set; } = 20;
    /// <summary>Across all mobiles: max OTP challenges started in any rolling 24h window.</summary>
    public int MaxPerDayGlobal { get; set; } = 300;
    /// <summary>Log a warning when the global 24h count reaches this (default: half of <see cref="MaxPerDayGlobal"/>).</summary>
    public int WarnGlobalDailyAt { get; set; } = 150;
}

public sealed class SignupOptions
{
    public const string Section = "Signup";
    /// <summary>Only checked when <see cref="RequireInviteCode"/> is on.</summary>
    public string InviteCode { get; set; } = "";
    /// <summary>Off: anyone who verified their mobile can register a business (self sign-up with a trial).</summary>
    public bool RequireInviteCode { get; set; }
}

public sealed class SmsOptions
{
    public const string Section = "Sms";
    /// <summary>"fake" until a provider is chosen.</summary>
    public string Provider { get; set; } = "fake";
    /// <summary>
    /// The fake provider only writes codes to the server log. In production it must be switched on explicitly,
    /// and then only the mobiles listed here can request a code.
    /// </summary>
    public bool AllowFakeInProduction { get; set; }
    public string[] FakeAllowedMobiles { get; set; } = [];
    /// <summary>Comma-separated message keys routed to SmartX (not with SmartXAll; never auth.otp).</summary>
    public string SmartXKeys { get; set; } = "";

    /// <summary>When true, every message except auth.otp goes to SmartX. Flip via Sms__SmartXAll / SMARTX_ALL.</summary>
    public bool SmartXAll { get; set; }

    public string[] SmartXKeyList() =>
        SmartXKeys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Host for {{CustomerLink}} (no scheme); e.g. service.artepersia.com.</summary>
    public string LinkBase { get; set; } = "service.artepersia.com";

    /// <summary>When true, refuse shop SMS until the branch has an approved Arte template for that key.</summary>
    public bool RequireApprovedTemplate { get; set; }

    /// <summary>Tehran hour window for non-OTP shop SMS (inclusive from, exclusive until).</summary>
    public int SendFromHour { get; set; } = 8;
    public int SendUntilHour { get; set; } = 23;

    public IranPayamakOptions IranPayamak { get; set; } = new();
}

/// <summary>Faraz SMS / Iran Payamak. The API key comes only from the server's environment (deploy/.env).</summary>
public sealed class IranPayamakOptions
{
    public string BaseUrl { get; set; } = "https://api.iranpayamak.com/";
    public string ApiKey { get; set; } = "";
    /// <summary>Sender line (digits only) that the patterns are sent from.</summary>
    public string LineNumber { get; set; } = "";
    /// <summary>Message key with '.' replaced by '_' (e.g. "auth_otp") → approved pattern code.</summary>
    public Dictionary<string, string> Templates { get; set; } = [];
    /// <summary>Our token name → the pattern's variable name (default: same name, e.g. "code").</summary>
    public Dictionary<string, string> ParamNames { get; set; } = [];
}

