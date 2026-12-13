using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Arte.Api.Usage;

/// <summary>
/// Closed vocabulary for product-usage events (doc 55). Unknown names are dropped.
/// Unknown property keys are dropped. Values that could carry a name, mobile, plate or amount are dropped.
/// </summary>
public static partial class UsageCatalog
{
    public const int MaxBodyBytes = 32 * 1024;
    public const int MaxEvents = 50;
    public static readonly TimeSpan ClockSkew = TimeSpan.FromHours(48);

    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "screen_view", "flow_start", "flow_step", "flow_done", "flow_abandon",
        "action", "form_error", "api_error",
    };

    public static readonly HashSet<string> Flows = new(StringComparer.Ordinal)
    {
        "intake", "payment", "delivery", "license", "sms_charge",
    };

    public static readonly HashSet<string> Actions = new(StringComparer.Ordinal)
    {
        "intake_submit", "intake_cancel", "case_open", "payment_save", "delivery_confirm",
    };

    public static readonly HashSet<string> Devices = new(StringComparer.Ordinal)
    {
        "phone", "tablet", "desktop",
    };

    private static readonly Dictionary<string, string[]> PropKeys = new(StringComparer.Ordinal)
    {
        ["screen_view"] = [],
        ["flow_start"] = [],
        ["flow_step"] = [],
        ["flow_done"] = [],
        ["flow_abandon"] = [],
        ["action"] = ["name"],
        ["form_error"] = ["field", "code"],
        ["api_error"] = ["path", "status"],
    };

    public static bool TryAccept(
        UsageEventRequest req,
        DateTimeOffset received,
        Guid tenantId,
        Guid userId,
        string role,
        out UsageEventRow row)
    {
        row = null!;
        if (req.EventId is not { } eventId || eventId == Guid.Empty) return false;
        if (req.SessionId is not { } sessionId || sessionId == Guid.Empty) return false;
        if (req.OccurredAt is not { } occurred) return false;
        var name = req.Name?.Trim();
        if (name is null || !Names.Contains(name)) return false;

        var at = occurred.ToUniversalTime();
        if ((at - received).Duration() > ClockSkew)
            at = received;

        string? flow = null;
        if (name.StartsWith("flow_", StringComparison.Ordinal))
        {
            flow = req.Flow?.Trim();
            if (flow is null || !Flows.Contains(flow)) return false;
        }

        if (!TryProps(name, req.Props, out var propsJson)) return false;

        row = new UsageEventRow(
            eventId,
            at,
            received,
            tenantId,
            userId,
            Cut(role, 32),
            sessionId,
            name,
            Token(req.Screen, 64),
            flow,
            Token(req.Step, 32),
            Duration(req.DurationMs),
            Ok(name, req.Ok),
            Version(req.AppVersion),
            Device(req.Device),
            propsJson);
        return true;
    }

    private static bool TryProps(string name, Dictionary<string, JsonElement>? props, out string? json)
    {
        json = null;
        var allowed = PropKeys[name];
        var clean = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (props is not null)
        {
            foreach (var key in allowed)
            {
                if (!props.TryGetValue(key, out var el)) continue;
                if (!TryValue(name, key, el, out var value)) continue;
                clean[key] = value;
            }
        }

        if (name == "action")
        {
            if (clean.GetValueOrDefault("name") is not string action || !Actions.Contains(action))
                return false;
        }

        if (clean.Count == 0) return true;
        json = JsonSerializer.Serialize(clean);
        if (json.Length > 500) return false;
        return true;
    }

    private static bool TryValue(string name, string key, JsonElement el, out object? value)
    {
        value = null;
        switch (name, key)
        {
            case ("action", "name"):
                if (el.ValueKind != JsonValueKind.String) return false;
                var action = el.GetString();
                if (action is null || !Actions.Contains(action)) return false;
                value = action;
                return true;
            case ("form_error", "field") or ("form_error", "code"):
                if (el.ValueKind != JsonValueKind.String) return false;
                var token = el.GetString();
                if (token is null || !FieldToken().IsMatch(token)) return false;
                value = token;
                return true;
            case ("api_error", "path"):
                if (el.ValueKind != JsonValueKind.String) return false;
                var path = el.GetString();
                if (path is null || !ApiPath().IsMatch(path)) return false;
                value = path;
                return true;
            case ("api_error", "status"):
                if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var status)) return false;
                if (status is < 100 or > 599) return false;
                value = status;
                return true;
            default:
                return false;
        }
    }

    private static int? Duration(int? ms) => ms is >= 0 and <= 86_400_000 ? ms : null;

    private static bool? Ok(string name, bool? ok) => name is "form_error" or "api_error" ? false : ok;

    private static string? Token(string? raw, int max)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.Length > max || !ScreenToken().IsMatch(s)) return null;
        if (LongDigits().IsMatch(s)) return null;
        return s;
    }

    private static string? Version(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        return VersionToken().IsMatch(s) ? s : null;
    }

    private static string? Device(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().ToLower(CultureInfo.InvariantCulture);
        return Devices.Contains(s) ? s : null;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_:-]{0,63}$")]
    private static partial Regex ScreenToken();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,40}$")]
    private static partial Regex FieldToken();

    [GeneratedRegex("^/[A-Za-z0-9_./{}-]{1,80}$")]
    private static partial Regex ApiPath();

    [GeneratedRegex("^[0-9A-Za-z.+_-]{1,32}$")]
    private static partial Regex VersionToken();

    [GeneratedRegex(@"\d{10,}")]
    private static partial Regex LongDigits();
}

public sealed record UsageEventRow(
    Guid EventId,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    Guid TenantId,
    Guid UserId,
    string Role,
    Guid SessionId,
    string Name,
    string? Screen,
    string? Flow,
    string? Step,
    int? DurationMs,
    bool? Ok,
    string? AppVersion,
    string? Device,
    string? PropsJson);

public sealed class UsageBatchRequest
{
    public List<UsageEventRequest>? Events { get; set; }
}

public sealed class UsageEventRequest
{
    public Guid? EventId { get; set; }
    public Guid? SessionId { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }
    public string? Name { get; set; }
    public string? Screen { get; set; }
    public string? Flow { get; set; }
    public string? Step { get; set; }
    public int? DurationMs { get; set; }
    public bool? Ok { get; set; }
    public string? AppVersion { get; set; }
    public string? Device { get; set; }
    public Dictionary<string, JsonElement>? Props { get; set; }
}
