using System.Diagnostics;
using Arte.Core.Cases;
using Arte.Core.Common;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Arte.Api.Cases;

public sealed record VideoTranscodeRequest(string InputPath, string OutputPath);
public sealed record VideoTranscodeResult(bool Ok, bool CopiedAsIs, string? Error);

/// <summary>Converts a phone clip to H.264/AAC MP4 (doc 58 §4.2). Implementations must never pass user strings to a shell.</summary>
public interface IVideoTranscoder
{
    Task<VideoTranscodeResult> TranscodeAsync(VideoTranscodeRequest req, CancellationToken ct);
}

/// <summary>No ffmpeg: copies the input bytes to the output path (tests / when transcoding is off).</summary>
public sealed class CopyVideoTranscoder : IVideoTranscoder
{
    public async Task<VideoTranscodeResult> TranscodeAsync(VideoTranscodeRequest req, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(req.OutputPath)!);
        await using (var src = File.OpenRead(req.InputPath))
        await using (var dst = File.Create(req.OutputPath))
            await src.CopyToAsync(dst, ct);
        return new VideoTranscodeResult(true, CopiedAsIs: true, null);
    }
}

/// <summary>Runs ffmpeg with ArgumentList only (no shell). Paths are server-built absolute paths under Storage:Root.</summary>
public sealed class FfmpegVideoTranscoder(IConfiguration config, ILogger<FfmpegVideoTranscoder> log) : IVideoTranscoder
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(8);

    public async Task<VideoTranscodeResult> TranscodeAsync(VideoTranscodeRequest req, CancellationToken ct)
    {
        var ffmpeg = config["Storage:FfmpegPath"] ?? "ffmpeg";
        Directory.CreateDirectory(Path.GetDirectoryName(req.OutputPath)!);
        var tmpOut = req.OutputPath + ".partial.mp4";
        try
        {
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            // Doc 58 command: scale≤720, H.264, AAC mono, strip metadata, single thread.
            var args = proc.StartInfo.ArgumentList;
            args.Add("-y");
            args.Add("-i"); args.Add(req.InputPath);
            args.Add("-map"); args.Add("0:v:0");
            args.Add("-map"); args.Add("0:a:0?");
            args.Add("-vf"); args.Add("scale=w='if(gte(iw,ih),-2,min(720,iw))':h='if(gte(iw,ih),min(720,ih),-2)',fps=30");
            args.Add("-c:v"); args.Add("libx264");
            args.Add("-preset"); args.Add("veryfast");
            args.Add("-crf"); args.Add("28");
            args.Add("-maxrate"); args.Add("1500k");
            args.Add("-bufsize"); args.Add("3000k");
            args.Add("-pix_fmt"); args.Add("yuv420p");
            args.Add("-c:a"); args.Add("aac");
            args.Add("-b:a"); args.Add("64k");
            args.Add("-ac"); args.Add("1");
            args.Add("-map_metadata"); args.Add("-1");
            args.Add("-movflags"); args.Add("+faststart");
            args.Add("-threads"); args.Add("1");
            args.Add(tmpOut);

            if (!proc.Start()) return new VideoTranscodeResult(false, false, "ffmpeg start failed");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DefaultTimeout);
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return new VideoTranscodeResult(false, false, "ffmpeg timeout");
            }
            var err = await proc.StandardError.ReadToEndAsync(ct);
            if (proc.ExitCode != 0 || !File.Exists(tmpOut) || new FileInfo(tmpOut).Length == 0)
            {
                log.LogWarning("ffmpeg exit {Code}: {Err}", proc.ExitCode, err.Length > 400 ? err[^400..] : err);
                return new VideoTranscodeResult(false, false, $"ffmpeg exit {proc.ExitCode}");
            }
            if (File.Exists(req.OutputPath)) File.Delete(req.OutputPath);
            File.Move(tmpOut, req.OutputPath);
            return new VideoTranscodeResult(true, CopiedAsIs: false, null);
        }
        finally
        {
            try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { /* ignore */ }
        }
    }
}

/// <summary>One-at-a-time queue: raw file under uploads/incoming/ → H.264 under the case folder (doc 63 PR ب).</summary>
public sealed class VideoTranscodeJob(
    IServiceScopeFactory scopes, IClock clock, IConfiguration config, IHostEnvironment env,
    IVideoTranscoder transcoder, ILogger<VideoTranscodeJob> logger) : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);
    public const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Poll);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Video transcode tick failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Owner decision (doc 65): after the final failure the raw clip is removed so it cannot leak storage.</summary>
    private void DeleteRaw(string input, string rootSep, Guid id)
    {
        try
        {
            if (input.StartsWith(rootSep, StringComparison.Ordinal) && File.Exists(input)) File.Delete(input);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not delete failed incoming file for {Id}", id);
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct, DateTimeOffset? at = null)
    {
        var now = at ?? clock.UtcNow;
        Guid? id = null;
        Guid tenantId = default;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            // Retry failed after a short backoff; ignore soft-deleted.
            var row = await db.CaseAttachments.IgnoreQueryFilters([ArteDbContext.TenantFilter, ArteDbContext.SoftDeleteFilter])
                .Where(a => a.DeletedAt == null && a.ContentType.StartsWith("video/")
                    && (a.ProcessingStatus == MediaProcessingStatus.Processing
                        || (a.ProcessingStatus == MediaProcessingStatus.Failed && a.ProcessingAttempts < MaxAttempts
                            && (a.ProcessingUpdatedAt == null || a.ProcessingUpdatedAt < now.AddMinutes(-2)))))
                .OrderBy(a => a.CreatedAt)
                .Select(a => new { a.Id, a.TenantId })
                .FirstOrDefaultAsync(ct);
            if (row is null) return 0;
            id = row.Id;
            tenantId = row.TenantId;
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var a = await db.CaseAttachments.IgnoreQueryFilters([ArteDbContext.SoftDeleteFilter])
                .SingleAsync(x => x.Id == id, ct);
            if (a.DeletedAt is not null) return 0;

            var root = AttachmentEndpoints.Root(config, env);
            var rootSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            var input = Path.GetFullPath(Path.Combine(root, a.StoragePath));
            if (!input.StartsWith(rootSep, StringComparison.Ordinal) || !File.Exists(input))
            {
                a.ProcessingStatus = MediaProcessingStatus.Failed;
                a.ProcessingAttempts++;
                a.ProcessingUpdatedAt = now;
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Missing incoming file for attachment {Id}", a.Id);
                return 1;
            }

            // Final path always .mp4 under the case folder (never under incoming/).
            var finalRel = Path.Combine(a.TenantId.ToString("N"), a.CaseId.ToString("N"), $"{a.Id:N}.mp4").Replace('\\', '/');
            var output = Path.GetFullPath(Path.Combine(root, finalRel));
            if (!output.StartsWith(rootSep, StringComparison.Ordinal))
            {
                a.ProcessingStatus = MediaProcessingStatus.Failed;
                a.ProcessingAttempts++;
                a.ProcessingUpdatedAt = now;
                await db.SaveChangesAsync(ct);
                return 1;
            }

            a.ProcessingStatus = MediaProcessingStatus.Processing;
            a.ProcessingAttempts++;
            a.ProcessingUpdatedAt = now;
            await db.SaveChangesAsync(ct);

            var result = await transcoder.TranscodeAsync(new VideoTranscodeRequest(input, output), ct);
            if (!result.Ok || !File.Exists(output))
            {
                // Always Failed: the query above retries Failed rows after a 2-minute backoff until MaxAttempts.
                // (Setting Processing here made every retry immediate, so 5 attempts ended within seconds.)
                a.ProcessingStatus = MediaProcessingStatus.Failed;
                a.ProcessingUpdatedAt = clock.UtcNow;
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Transcode failed for {Id}: {Err}", a.Id, result.Error);
                if (a.ProcessingAttempts >= MaxAttempts) DeleteRaw(input, rootSep, a.Id);
                return 1;
            }

            var oldPath = input;
            a.StoragePath = finalRel;
            a.ContentType = "video/mp4";
            a.SizeBytes = new FileInfo(output).Length;
            a.ProcessingStatus = MediaProcessingStatus.Ready;
            a.ProcessingUpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);

            // Delete raw only after a successful write to the final path.
            try
            {
                if (!string.Equals(oldPath, output, StringComparison.Ordinal) && File.Exists(oldPath)
                    && oldPath.StartsWith(rootSep, StringComparison.Ordinal))
                    File.Delete(oldPath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not delete incoming file for {Id}", a.Id);
            }
            return 1;
        }
    }
}

/// <summary>Helpers shared by attachment and damage uploads.</summary>
public static class VideoStorage
{
    public static bool TranscodeEnabled(IConfiguration config) =>
        config.GetValue("Storage:VideoTranscodeEnabled", true);

    /// <summary>Relative path under uploads for the raw clip awaiting ffmpeg.</summary>
    public static string IncomingRelative(Guid tenantId, Guid caseId, Guid attachmentId, string ext) =>
        Path.Combine("incoming", tenantId.ToString("N"), caseId.ToString("N"), $"{attachmentId:N}.{ext}")
            .Replace('\\', '/');
}
