using System.Security.Cryptography;
using System.Text;

namespace Arte.Api.Monitoring;

public static class MonitoringAuth
{
    public const string HeaderName = "Authorization";

    /// <summary>
    /// Validates <c>Authorization: Bearer …</c> against the configured monitoring token.
    /// Empty/missing config → always reject (endpoint is off until secrets are set).
    /// </summary>
    public static bool TryAuthorize(HttpRequest request, IConfiguration config, out int statusCode)
    {
        statusCode = StatusCodes.Status401Unauthorized;
        var expected = config["Monitoring:Token"]?.Trim();
        if (string.IsNullOrEmpty(expected))
            return false;

        if (!TryReadBearer(request, out var provided) || string.IsNullOrEmpty(provided))
            return false;

        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(provided);
        if (a.Length != b.Length || !CryptographicOperations.FixedTimeEquals(a, b))
            return false;

        if (!IpAllowed(request, config))
        {
            statusCode = StatusCodes.Status403Forbidden;
            return false;
        }

        return true;
    }

    public static bool TryReadBearer(HttpRequest request, out string token)
    {
        token = "";
        if (!request.Headers.TryGetValue(HeaderName, out var values))
            return false;
        var raw = values.ToString();
        const string prefix = "Bearer ";
        if (!raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || raw.Length <= prefix.Length)
            return false;
        token = raw[prefix.Length..].Trim();
        return token.Length > 0;
    }

    public static bool IpAllowed(HttpRequest request, IConfiguration config)
    {
        var raw = config["Monitoring:AllowedIps"]?.Trim();
        if (string.IsNullOrEmpty(raw))
            return true;

        var allowed = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowed.Length == 0)
            return true;

        var ip = request.HttpContext.Connection.RemoteIpAddress?.ToString();
        if (string.IsNullOrEmpty(ip))
            return false;

        // Normalize IPv4-mapped IPv6 (:ffff:x.x.x.x).
        if (ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
            ip = ip["::ffff:".Length..];

        return allowed.Any(a => string.Equals(a, ip, StringComparison.OrdinalIgnoreCase));
    }
}
