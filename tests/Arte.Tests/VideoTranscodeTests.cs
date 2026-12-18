using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Arte.Api.Cases;
using Arte.Core.Cases;
using Arte.Core.Data;
using Arte.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Arte.Tests;

/// <summary>Doc 63 PR ب: queue raw video under incoming/, CopyTranscoder promotes it to ready.</summary>
[Collection(ApiCollection.Name)]
public sealed class VideoTranscodeTests(ArteApiFactory api)
{
    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static MultipartFormDataContent Mp4Form(byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        form.Add(file, "file", "v.mp4");
        form.Add(new StringContent("false"), "visibleToCustomer");
        return form;
    }

    private static byte[] TinyMp4()
    {
        var bytes = new byte[64];
        "ftypisom"u8.CopyTo(bytes.AsSpan(4));
        return bytes;
    }

    [Fact]
    public async Task Job_promotes_processing_video_and_other_tenant_is_404()
    {
        var (owner, tenantId) = await api.NewBusinessAsync();
        var (stranger, _) = await api.NewBusinessAsync();
        var caseId = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "م", reportedProblems = new[] { "روشن نمی‌شود" },
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();

        // Simulate queued upload: write incoming + processing row (flag is off in the shared factory).
        var attachmentId = Guid.CreateVersion7();
        var root = api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Storage:Root"]!;
        var rel = VideoStorage.IncomingRelative(tenantId, caseId, attachmentId, "mp4");
        var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, TinyMp4());

        await using (var scope = api.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var stageKey = await db.Cases.Where(c => c.Id == caseId).Join(db.Stages, c => c.StageId, s => s.Id, (c, s) => s.Key).SingleAsync();
            var userId = await db.Memberships.Where(m => m.TenantId == tenantId).Select(m => m.UserId).FirstAsync();
            db.CaseAttachments.Add(new CaseAttachment
            {
                Id = attachmentId, TenantId = tenantId, CaseId = caseId, StageKey = stageKey,
                ContentType = "video/mp4", SizeBytes = 64, StoragePath = rel,
                Purpose = AttachmentPurposes.Photo, ProcessingStatus = MediaProcessingStatus.Processing,
                ProcessingUpdatedAt = DateTimeOffset.UtcNow, CreatedBy = userId,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Conflict, (await owner.GetAsync($"/api/v1/attachments/{attachmentId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/attachments/{attachmentId}")).StatusCode);

        var job = api.Services.GetRequiredService<VideoTranscodeJob>();
        Assert.Equal(1, await job.RunOnceAsync(CancellationToken.None));

        var ready = await owner.GetAsync($"/api/v1/attachments/{attachmentId}");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("video/mp4", ready.Content.Headers.ContentType?.MediaType);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ArteDbContext>();
            var a = await db.CaseAttachments.IgnoreQueryFilters().SingleAsync(x => x.Id == attachmentId);
            Assert.Equal(MediaProcessingStatus.Ready, a.ProcessingStatus);
            Assert.DoesNotContain("incoming", a.StoragePath, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(full));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/attachments/{attachmentId}")).StatusCode);
        Assert.Equal(0, await job.RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Default_factory_still_serves_video_immediately()
    {
        var (owner, _) = await api.NewBusinessAsync();
        var id = (await Json(await owner.PostAsJsonAsync("/api/v1/cases", new
        {
            mobile = ArteApiFactory.NewMobile(), customerName = "م", reportedProblems = new[] { "روشن نمی‌شود" },
            newAsset = new { title = "هوندا CG 125", kind = "motorcycle" },
        }))).GetProperty("id").GetGuid();

        var created = await Json(await owner.PostAsync($"/api/v1/cases/{id}/attachments", Mp4Form(TinyMp4())));
        var fileId = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/attachments/{fileId}")).StatusCode);
    }
}
