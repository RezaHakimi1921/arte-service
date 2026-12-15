namespace Arte.Core.Tenancy;

/// <summary>Normalizes UTM / referrer / acquisition fields captured at sign-up (doc 58 §7).</summary>
public static class SignupChannel
{
    public static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        if (t.Length == 0) return null;
        return t.Length <= max ? t : t[..max];
    }

    /// <summary>Host only — strips scheme, path and query. Accepts a bare host or a full URL.</summary>
    public static string? ReferrerHost(string? value)
    {
        var raw = Clip(value, 300);
        if (raw is null) return null;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var abs) && abs.Host.Length > 0)
            return Clip(abs.Host, 200);
        // Bare host or host/path without scheme.
        var host = raw.Split('/', StringSplitOptions.RemoveEmptyEntries)[0];
        host = host.Split('?', 2)[0].Split('#', 2)[0];
        if (host.Contains(':', StringComparison.Ordinal) && !host.StartsWith('['))
            host = host.Split(':', 2)[0];
        return Clip(host, 200);
    }

    public static bool TryNormalizeAcquisition(string? source, string? other, out string? normalizedSource,
        out string? normalizedOther, out string? error)
    {
        normalizedSource = null;
        normalizedOther = null;
        error = null;
        var key = source?.Trim();
        if (string.IsNullOrEmpty(key) || !AcquisitionSources.All.Contains(key))
        {
            error = "از کجا با آرته آشنا شدید را انتخاب کنید.";
            return false;
        }
        normalizedSource = key;
        if (key == AcquisitionSources.Other)
        {
            var note = Clip(other, 80);
            if (note is null)
            {
                error = "توضیح کوتاه برای «سایر» را بنویسید.";
                return false;
            }
            normalizedOther = note;
        }
        return true;
    }
}
