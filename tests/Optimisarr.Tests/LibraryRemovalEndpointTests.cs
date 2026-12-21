using System.Collections;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// Deleting a library takes its unfinished work and scratch files with it, and never an original
/// that can still be put back.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class LibraryRemovalEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    [Theory]
    [InlineData(JobStatus.ReadyToReplace)]
    [InlineData(JobStatus.AwaitingVerification)]
    [InlineData(JobStatus.Failed)]
    [InlineData(JobStatus.Cancelled)]
    public async Task Deleting_a_library_discards_the_work_outputs_of_its_jobs(JobStatus status)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var output = await fixture.WriteOutputAsync("candidate.mkv");
        var jobId = await fixture.AddJobAsync(status, output);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        await fixture.AssertRemovedAsync(jobId);
        await fixture.AssertOriginalUntouchedAsync();
    }

    [Fact]
    public async Task Jobs_that_share_one_output_do_not_keep_the_library_from_being_deleted()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var output = await fixture.WriteOutputAsync("shared.mkv");
        await fixture.AddJobAsync(JobStatus.Failed, output);
        await fixture.AddJobAsync(JobStatus.Failed, output);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task A_disposable_preview_is_removed_with_its_library()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var jobId = await fixture.AddJobAsync(JobStatus.Completed, null, JobType.Preview);
        var preview = Path.Combine(WorkOutputRoot.ForPreview(fixture.WorkRoot, jobId), "preview.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(preview)!);
        await File.WriteAllTextAsync(preview, "preview evidence");

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(File.Exists(preview));
    }

    [Fact]
    public async Task A_finished_file_moved_to_a_chosen_folder_is_kept()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var moved = Path.Combine(fixture.Root, "optimised.mkv");
        await File.WriteAllTextAsync(moved, "finished file");
        await fixture.AddJobAsync(JobStatus.Completed, moved);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("finished file", await File.ReadAllTextAsync(moved));
    }

    [Theory]
    [InlineData(ReplacementStatus.Replaced)]
    [InlineData(ReplacementStatus.Pending)]
    [InlineData(ReplacementStatus.RollbackPending)]
    public async Task A_library_with_an_original_that_can_still_be_restored_is_kept_whole(ReplacementStatus status)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var replaced = await fixture.AddJobAsync(JobStatus.Completed, null);
        await fixture.AddReplacementAsync(replaced, status);
        var output = await fixture.WriteOutputAsync("waiting.mkv");
        var waiting = await fixture.AddJobAsync(JobStatus.ReadyToReplace, output);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("library.delete.originalsInQuarantine", error.GetProperty("code").GetString());
        Assert.Equal(1, error.GetProperty("args").GetProperty("count").GetInt32());
        Assert.True(File.Exists(output));
        Assert.Equal(JobStatus.ReadyToReplace, (await fixture.JobAsync(waiting))!.Status);
        Assert.True(await fixture.LibraryExistsAsync());
    }

    [Theory]
    [InlineData(ReplacementStatus.Purged)]
    [InlineData(ReplacementStatus.RolledBack)]
    public async Task Replacement_history_with_nothing_left_to_restore_does_not_block_deletion(ReplacementStatus status)
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var jobId = await fixture.AddJobAsync(JobStatus.Completed, null);
        await fixture.AddReplacementAsync(jobId, status);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await fixture.AssertRemovedAsync(jobId);
    }

    [Fact]
    public async Task Work_held_by_a_worker_is_released_and_its_library_deleted()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var jobId = await fixture.AddJobAsync(JobStatus.Leased, null);
        await fixture.LeaseAsync(jobId);

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await fixture.AssertRemovedAsync(jobId);
    }

    [Fact]
    public async Task A_running_job_is_stopped_before_its_output_is_discarded()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var output = await fixture.WriteOutputAsync("partial.mkv");
        var jobId = await fixture.AddJobAsync(JobStatus.Transcoding, output);
        var outputExistedWhenStopped = false;
        using var running = RunningJob.Start(api.Services.GetRequiredService<QueueDispatcher>(), jobId,
            onStopped: () => outputExistedWhenStopped = File.Exists(output));

        using var response = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(outputExistedWhenStopped);
        Assert.False(File.Exists(output));
        await fixture.AssertRemovedAsync(jobId);
    }

    [Fact]
    public async Task An_output_still_in_use_keeps_the_library_until_it_is_released()
    {
        await using var fixture = await Fixture.CreateAsync(api);
        var output = await fixture.WriteOutputAsync("busy.mkv");
        var jobId = await fixture.AddJobAsync(JobStatus.ReadyToReplace, output);
        using (api.Services.GetRequiredService<FileOperationClaims>()
            .TryAcquire(FileOperationClaims.Keys(fixture.MediaId, output)))
        {
            using var blocked = await fixture.DeleteLibraryAsync();

            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            var error = await blocked.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("library.delete.workInUse", error.GetProperty("code").GetString());
            Assert.True(File.Exists(output));
            Assert.Equal(output, (await fixture.JobAsync(jobId))!.WorkOutputPath);
            Assert.True(await fixture.LibraryExistsAsync());
        }

        using var retry = await fixture.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Deleting_one_library_leaves_the_work_of_another_alone()
    {
        await using var kept = await Fixture.CreateAsync(api);
        await using var deleted = await Fixture.CreateAsync(api);
        var output = await kept.WriteOutputAsync("other.mkv");
        var jobId = await kept.AddJobAsync(JobStatus.ReadyToReplace, output);

        using var response = await deleted.DeleteLibraryAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(File.Exists(output));
        Assert.Equal(JobStatus.ReadyToReplace, (await kept.JobAsync(jobId))!.Status);
    }

    /// <summary>
    /// Stands in for an encode the dispatcher owns: like a real one, it stays registered for a moment
    /// after it is cancelled. Only the dispatcher can register work, hence the reflection.
    /// </summary>
    private sealed class RunningJob : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();

        public static RunningJob Start(QueueDispatcher dispatcher, int jobId, Action onStopped)
        {
            var job = new RunningJob();
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var running = (IDictionary)typeof(QueueDispatcher).GetField("_running", hidden)!.GetValue(dispatcher)!;
            var work = typeof(QueueDispatcher).GetNestedType("ActiveWork", BindingFlags.NonPublic)!;
            running[jobId] = Activator.CreateInstance(work, job._cancellation, WorkloadLane.Video);
            job._cancellation.Token.Register(() => _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                onStopped();
                running.Remove(jobId);
            }));
            return job;
        }

        public void Dispose() => _cancellation.Dispose();
    }

    private sealed class Fixture(AdminTokenAuthEndpointTests.TokenedApi api, string root, int libraryId, int mediaId) : IAsyncDisposable
    {
        private readonly HttpClient _client = api.CreateClient();
        private int? _workerId;

        public string Root => root;
        public int MediaId => mediaId;
        public string WorkRoot => WorkPaths.Resolve(api.Services.GetRequiredService<IHostEnvironment>());
        private string MediaWorkRoot => WorkOutputRoot.ForMediaFile(WorkRoot, mediaId);

        public static async Task<Fixture> CreateAsync(AdminTokenAuthEndpointTests.TokenedApi api)
        {
            var root = Path.Combine(api.LibraryDirectory, "removal-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            using var scope = api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library { Name = "Removal fixtures", Path = root };
            var media = new MediaFile { Library = library, Path = Path.Combine(root, "source.mkv"), RelativePath = "source.mkv" };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();
            await File.WriteAllTextAsync(media.Path, "unchanged original");
            return new(api, root, library.Id, media.Id);
        }

        public Task<HttpResponseMessage> DeleteLibraryAsync()
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
            return _client.DeleteAsync($"/api/libraries/{libraryId}");
        }

        public async Task<string> WriteOutputAsync(string name)
        {
            var output = Path.Combine(MediaWorkRoot, name);
            Directory.CreateDirectory(MediaWorkRoot);
            await File.WriteAllTextAsync(output, "candidate evidence");
            return output;
        }

        public Task<int> AddJobAsync(JobStatus status, string? output, JobType type = JobType.Normal) => WithDbAsync(async db =>
        {
            var job = new Job { MediaFileId = mediaId, LibraryId = libraryId, Type = type, Status = status, WorkOutputPath = output };
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            return job.Id;
        });

        public Task AddReplacementAsync(int jobId, ReplacementStatus status) => WithDbAsync(db =>
        {
            db.Replacements.Add(new() { JobId = jobId, MediaFileId = mediaId, Status = status,
                OriginalPath = Path.Combine(root, "source.mkv"), QuarantinePath = Path.Combine(root, "trash", "source.mkv"),
                FinalPath = Path.Combine(root, "source.mkv") });
            return db.SaveChangesAsync();
        });

        public Task LeaseAsync(int jobId) => WithDbAsync(async db =>
        {
            var worker = new Worker { Name = "Removal fixture " + Guid.NewGuid() };
            db.Workers.Add(worker);
            await db.SaveChangesAsync();
            _workerId = worker.Id;
            db.JobLeases.Add(new() { Id = Guid.NewGuid(), JobId = jobId, WorkerId = worker.Id, State = LeaseState.Held });
            return await db.SaveChangesAsync();
        });

        public Task<Job?> JobAsync(int jobId) => WithDbAsync(db => db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId));
        public Task<bool> LibraryExistsAsync() => WithDbAsync(db => db.Libraries.AnyAsync(l => l.Id == libraryId));

        public async Task AssertRemovedAsync(int jobId)
        {
            Assert.False(await LibraryExistsAsync());
            Assert.Null(await JobAsync(jobId));
            Assert.False(await WithDbAsync(db => db.Replacements.AnyAsync(r => r.JobId == jobId)));
            Assert.False(await WithDbAsync(db => db.JobLeases.AnyAsync(l => l.JobId == jobId)));
        }

        public async Task AssertOriginalUntouchedAsync() =>
            Assert.Equal("unchanged original", await File.ReadAllTextAsync(Path.Combine(root, "source.mkv")));

        private async Task<T> WithDbAsync<T>(Func<OptimisarrDbContext, Task<T>> action)
        {
            using var scope = api.Services.CreateScope();
            return await action(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>());
        }

        public async ValueTask DisposeAsync()
        {
            await WithDbAsync(async db =>
            {
                await db.Replacements.Where(r => r.MediaFileId == mediaId).ExecuteDeleteAsync();
                await db.Libraries.Where(l => l.Id == libraryId).ExecuteDeleteAsync();
                return await db.Workers.Where(w => w.Id == _workerId).ExecuteDeleteAsync();
            });
            _client.Dispose();
            if (Directory.Exists(MediaWorkRoot)) Directory.Delete(MediaWorkRoot, true);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
