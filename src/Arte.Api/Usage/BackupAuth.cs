using System.Security.Cryptography;
using System.Text;
using Arte.Api.Monitoring;

namespace Arte.Api.Usage;

public static class BackupAuth
{
    public const string HeaderName = "X-Backup-Token";

    /// <summary>
    /// Bearer or <see cref="HeaderName"/>. Empty config means the routes are off (404).
    /// A configured token that is missing or wrong is 401.
    /// </summary>
    public static bool TryAuthorize(HttpRequest request, IConfiguration config, out int statusCode)
    {
        var expected = config["Backup:Token"]?.Trim();
        if (string.IsNullOrEmpty(expected))
        {
            statusCode = StatusCodes.Status404NotFound;
            return false;
        }

        statusCode = StatusCodes.Status401Unauthorized;
        string? provided = null;
        if (MonitoringAuth.TryReadBearer(request, out var bearer))
            provided = bearer;
        else if (request.Headers.TryGetValue(HeaderName, out var header))
            provided = header.ToString().Trim();

        if (string.IsNullOrEmpty(provided))
            return false;

        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(provided);
        if (a.Length != b.Length || !CryptographicOperations.FixedTimeEquals(a, b))
            return false;

        return true;
    }
}

public static partial class BackupFiles
{
    public const int MaxNameLength = 180;

    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return false;
        if (name.Contains('/') || name.Contains('\\') || name.Contains("..")) return false;
        return SafeName().IsMatch(name);
    }

    /// <summary>
    /// Files the download API may list or stream. Excludes markers, stamps, lists, and anything under mirror/.
    /// </summary>
    public static bool IsDownloadableName(string? name)
    {
        if (!IsSafeName(name)) return false;
        if (name!.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Equals(BackupFreshnessJob.MarkerFileName, StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Equals("last-success.stamp", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Equals("inc-list.txt", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static bool TryResolve(string root, string name, out string fullPath)
    {
        fullPath = "";
        if (!IsSafeName(name)) return false;
        var dir = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(dir, name));
        var prefix = dir.EndsWith(Path.DirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        fullPath = full;
        return true;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,179}$")]
    private static partial System.Text.RegularExpressions.Regex SafeName();
}
