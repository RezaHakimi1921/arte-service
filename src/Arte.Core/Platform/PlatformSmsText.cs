namespace Arte.Core.Platform;

/// <summary>
/// Editable platform-wide SMS body (doc 62 §3.3). Key is the message key, e.g. <c>signup.welcome</c>.
/// Missing row means the code default is used.
/// </summary>
public sealed class PlatformSmsText
{
    public required string Key { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}
