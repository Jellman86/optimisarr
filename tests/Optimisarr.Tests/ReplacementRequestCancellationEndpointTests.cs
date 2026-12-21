using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Library;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// HTTP replacement and rollback endpoints follow server shutdown (<c>ApplicationStopping</c>) rather
/// than <c>HttpContext.RequestAborted</c>, so a reverse-proxy timeout or closed browser tab cannot
/// cancel an in-flight large-file replacement or rollback (#657).
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class ReplacementRequestCancellationEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    [Fact]
    public async Task Replace_endpoint_completes_even_when_http_request_aborted_is_cancelled()
    {
        var root = Path.Combine(api.LibraryDirectory, "replace-abort-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var originalPath = Path.Combine(root, "film.mkv");
        var outputPath = Path.Combine(root, "film.optimised.mkv");
        await File.WriteAllTextAsync(originalPath, "ORIGINAL");
        await File.WriteAllTextAsync(outputPath, "VERIFIED-NEW");
        var originalHash = await FileContentIdentity.HashAsync(originalPath, CancellationToken.None);
        var outputHash = await FileContentIdentity.HashAsync(outputPath, CancellationToken.None);

        int jobId;
        int mediaId;
        int libraryId;
        bool previousDryRun;
        using (var scope = api.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
            var currentSettings = await settings.GetQueueSettingsAsync(CancellationToken.None);
            previousDryRun = currentSettings.DryRunMode;
            await settings.SetQueueSettingsAsync(currentSettings with { DryRunMode = false }, CancellationToken.None);

            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library { Name = "ReplaceAbort " + Guid.NewGuid().ToString("N"), Path = root, AutoEnqueueEnabled = false };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            libraryId = library.Id;

            var file = new MediaFile
            {
                LibraryId = library.Id,
                Path = originalPath,
                RelativePath = "film.mkv",
                SizeBytes = new FileInfo(originalPath).Length,
                ModifiedAt = DateTimeOffset.UtcNow,
                Status = MediaFileStatus.Probed,
                MediaKind = MediaKind.Video,
            };
            db.MediaFiles.Add(file);
            await db.SaveChangesAsync();
            mediaId = file.Id;

            var job = new Job
            {
                MediaFileId = file.Id,
                LibraryId = library.Id,
                Status = JobStatus.ReadyToReplace,
                Type = JobType.Normal,
                WorkOutputPath = outputPath,
                VerificationPassed = true,
                VerifiedSourceSha256 = originalHash,
                VerifiedOutputSha256 = outputHash,
            };
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            jobId = job.Id;
        }

        try
        {
            using var aborted = new CancellationTokenSource();
            aborted.Cancel();

            var context = await api.Server.SendAsync(http =>
            {
                http.Request.Method = "POST";
                http.Request.Path = $"/api/jobs/{jobId}/replace";
                http.Request.Headers.Authorization = $"Bearer {AdminTokenAuthEndpointTests.TokenedApi.Token}";
                http.RequestAborted = aborted.Token;
            });

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal("VERIFIED-NEW", await File.ReadAllTextAsync(originalPath));

            using var verifyScope = api.Services.CreateScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await verifyDb.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Completed, job.Status);
            var replacement = await verifyDb.Replacements.AsNoTracking().SingleAsync(r => r.JobId == jobId);
            Assert.Equal(ReplacementStatus.Replaced, replacement.Status);

            // Rollback must also survive an aborted HTTP request.
            var rollbackContext = await api.Server.SendAsync(http =>
            {
                http.Request.Method = "POST";
                http.Request.Path = $"/api/replacements/{replacement.Id}/rollback";
                http.Request.Headers.Authorization = $"Bearer {AdminTokenAuthEndpointTests.TokenedApi.Token}";
                http.RequestAborted = aborted.Token;
            });

            Assert.Equal(200, rollbackContext.Response.StatusCode);
            Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(originalPath));
            var rolledBack = await verifyDb.Replacements.AsNoTracking().SingleAsync(r => r.Id == replacement.Id);
            Assert.Equal(ReplacementStatus.RolledBack, rolledBack.Status);
        }
        finally
        {
            using var cleanupScope = api.Services.CreateScope();
            var settings = cleanupScope.ServiceProvider.GetRequiredService<SettingsStore>();
            var currentSettings = await settings.GetQueueSettingsAsync(CancellationToken.None);
            await settings.SetQueueSettingsAsync(currentSettings with { DryRunMode = previousDryRun }, CancellationToken.None);

            var cleanupDb = cleanupScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var replacements = await cleanupDb.Replacements.AsNoTracking().Where(r => r.JobId == jobId).ToListAsync();
            foreach (var r in replacements)
            {
                if (File.Exists(r.QuarantinePath)) File.Delete(r.QuarantinePath);
            }
            await cleanupDb.Replacements.Where(r => r.JobId == jobId).ExecuteDeleteAsync();
            await cleanupDb.Jobs.Where(j => j.MediaFileId == mediaId).ExecuteDeleteAsync();
            await cleanupDb.MediaFiles.Where(f => f.Id == mediaId).ExecuteDeleteAsync();
            await cleanupDb.Libraries.Where(l => l.Id == libraryId).ExecuteDeleteAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
