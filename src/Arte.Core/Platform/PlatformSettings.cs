namespace Arte.Core.Platform;

/// <summary>
/// One row (Id = 1) of platform-wide contact and signup-alert settings.
/// <c>Platform:SupportPhone</c> in configuration is only the default when this row is first created.
/// </summary>
public sealed class PlatformSettings
{
    public int Id { get; set; } = 1;
    public string SupportPhone { get; set; } = "";
    public string BankCardNumber { get; set; } = "";
    public string BankCardHolderName { get; set; } = "";
    public bool SignupAlertEnabled { get; set; }
    /// <summary>Mobiles (09xxxxxxxxx) that receive a central-panel SMS when a branch signs up.</summary>
    public string[] SignupAlertMobiles { get; set; } = [];
    /// <summary>How often <c>SignupDigestJob</c> runs (minutes). Default 30; allowed 5–240.</summary>
    public int SignupDigestMinutes { get; set; } = 30;
    public DateTimeOffset UpdatedAt { get; set; }
}
