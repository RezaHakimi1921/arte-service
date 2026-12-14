using System.Security.Cryptography;
using Arte.Api.Security;
using Arte.Core.Data;

namespace Arte.Api.Usage;

public static class BackupEndpoints
{
    public static void MapBackups(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/backups", ListAsync).AllowAnonymous().RequireRateLimiting("backup");
        app.MapGet("/api/v1/backups/{name}", DownloadAsync).AllowAnonymous().RequireRateLimiting("backup");
    }

    private static async Task<IResult> ListAsync(HttpContext http, IConfiguration config, Audit audit, ArteDbContext db, CancellationToken ct)
    {
        if (!BackupAuth.TryAuthorize(http.Request, config, out var status))
        {
            audit.Record("backup.list", null, null, $"status={status}");
            await db.SaveChangesAsync(ct);
            return Results.StatusCode(status);
        }

        var dir = config["Backup:Dir"]?.Trim();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return Results.Json(new { files = Array.Empty<object>() });

        var files = new List<object>();
        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(path);
            if (!BackupFiles.IsDownloadableName(name))
                continue;
            var info = new FileInfo(path);
            if (info.LinkTarget is not null) continue;
            files.Add(new
            {
                name,
                kind = Kind(name),
                sizeBytes = info.Length,
                modifiedAt = info.LastWriteTimeUtc,
                sha256 = await Sha256Async(path, ct),
            });
        }

        audit.Record("backup.list", null, null, $"count={files.Count}");
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { files });
    }

    private static async Task<IResult> DownloadAsync(string name, HttpContext http, IConfiguration config, Audit audit, ArteDbContext db, CancellationToken ct)
    {
        if (!BackupAuth.TryAuthorize(http.Request, config, out var status))
        {
            audit.Record("backup.download", null, null, $"status={status}");
            await db.SaveChangesAsync(ct);
            return Results.StatusCode(status);
        }

        var dir = config["Backup:Dir"]?.Trim();
        if (string.IsNullOrEmpty(dir) || !BackupFiles.IsDownloadableName(name)
            || !BackupFiles.TryResolve(dir, name, out var full) || !File.Exists(full))
            return Results.NotFound();

        var info = new FileInfo(full);
        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.Directory))
            return Results.NotFound();

        audit.Record("backup.download", null, null, name);
        await db.SaveChangesAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(full, "application/octet-stream", name, enableRangeProcessing: true, lastModified: info.LastWriteTimeUtc);
    }

    private static string Kind(string name)
    {
        if (name.StartsWith("usage-", StringComparison.Ordinal)) return "usage";
        if (name.StartsWith("uploads-inc-", StringComparison.Ordinal)
            || name.StartsWith("uploads-full-", StringComparison.Ordinal)
            || name.StartsWith("uploads-", StringComparison.Ordinal))
            return "files";
        if (name.StartsWith("arte-", StringComparison.Ordinal)) return "database";
        return "other";
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
