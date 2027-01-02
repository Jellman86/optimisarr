using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// Claiming work is the first point a remote machine affects the local queue, so the property that
/// matters most is not that claiming works — it is that a claimed job stops being runnable here.
/// Two encoders on one original is the failure this whole mechanism exists to prevent.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class WorkerLeaseEndpointTests : IAsyncLifetime
{
    private readonly AdminTokenAuthEndpointTests.TokenedApi _api;
    private readonly List<int> _createdLibraries = [];

    /// <summary>Small but non-trivial, so hashing and range requests have something to work on.</summary>
    private static readonly byte[] SourceBytes =
        Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();

    public WorkerLeaseEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api) => _api = api;

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>
    /// Removes the libraries these tests create. The host fixture is shared across the collection,
    /// so rows left behind here change what other tests in it see — adding this class initially
    /// broke two unrelated setup and calibration tests that count jobs. Deleting the library
    /// cascades to its media files and their jobs.
    /// </summary>
    public async Task DisposeAsync()
    {
        if (_createdLibraries.Count == 0) return;

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        // Leases restrict deletion of their worker but cascade from the job, so clear them first.
        var jobIds = await db.Jobs
            .Where(job => job.LibraryId != null && _createdLibraries.Contains(job.LibraryId.Value))
            .Select(job => job.Id)
            .ToListAsync();
        db.JobLeases.RemoveRange(db.JobLeases.Where(lease => jobIds.Contains(lease.JobId)));
        await db.SaveChangesAsync();

        db.Libraries.RemoveRange(db.Libraries.Where(library => _createdLibraries.Contains(library.Id)));
        await db.SaveChangesAsync();
    }

    private HttpClient Admin()
    {
        var client = _api.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }

    private async Task EnableRemoteWorkers(bool strict = false)
    {
        var admin = Admin();
        var current = await (await admin.GetAsync("/api/settings")).Content.ReadFromJsonAsync<JsonElement>();
        using var doc = JsonDocument.Parse(current.GetRawText());
        var payload = new Dictionary<string, object?>();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            payload[property.Name] = JsonSerializer.Deserialize<object?>(property.Value.GetRawText());
        }
        payload["remoteWorkersEnabled"] = true;
        // Explicitly disable the fresh-install strict
        // default instead of relying on another test having changed shared settings first.
        payload["workerVerificationRequired"] = strict;
        (await admin.PutAsJsonAsync("/api/settings", payload)).EnsureSuccessStatusCode();
    }

    /// <summary>Pairs a worker that can actually satisfy a job, and returns its credential.</summary>
    private Task<HttpClient> PairCapableWorker(string name, int concurrency = 1) =>
        PairWorkerWithEncoders(name, concurrency, "libx265");

    [Fact]
    public async Task A_worker_preview_records_that_it_left_out_the_per_title_video_search()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Preview search");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.FindAsync(id);
            job!.Type = JobType.Preview;
            job.RequestedVideoQuality = 24;
            job.CalibrationClipSeconds = 12;
            job.CalibrationClipStartSeconds = 24;
            await db.SaveChangesAsync();
        }

        using var claim = await ClaimWhenReady(worker);

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.FindAsync(id);
        Assert.Equal(SkippedQualitySearch.VideoQuality, saved!.SkippedQualitySearches);
    }

    [Fact]
    public async Task A_file_probed_before_field_order_was_captured_is_refused_when_it_reaches_the_queue()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Interlace check");
        var id = await QueueAJob(fileName: "interlaced tape.mkv");

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        using var again = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.Include(j => j.MediaFile).AsNoTracking().SingleAsync(j => j.Id == id);
        Assert.Equal("tt", job.MediaFile!.FieldOrder);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Contains("Interlaced", job.ErrorMessage);
        Assert.Equal(0, await db.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_job_whose_save_folder_is_refused_is_failed_before_a_worker_encodes_it()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Save folder check");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = await db.Libraries.SingleAsync(l => db.Jobs.Any(j => j.Id == id && j.LibraryId == l.Id));
            // Saved before the rule existed: a folder inside the library itself.
            library.MoveOnComplete = true;
            library.TargetFolder = Path.Combine(library.Path, "optimised");
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await checkDb.Jobs.AsNoTracking().SingleAsync(j => j.Id == id);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.StartsWith("Not encoded.", job.ErrorMessage);
        Assert.Equal(0, await checkDb.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_file_a_media_manager_replaced_before_a_worker_claims_it_is_skipped_not_offered()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Replaced source");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        var source = await SourcePathOf(id);
        File.Delete(source);
        await File.WriteAllBytesAsync(Path.Combine(Path.GetDirectoryName(source)!, "film 1080p.mkv"), SourceBytes);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal($"Skipped before encoding: {MissingSource.SkipReason}", job.ErrorMessage);
        Assert.Equal(0, await db.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_worker_job_whose_library_folder_has_gone_is_not_offered_and_is_not_skipped()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Missing library");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        Directory.Delete(Path.GetDirectoryName(await SourcePathOf(id))!, recursive: true);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Equal(JobStatus.Queued, (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id)).Status);
        Assert.Equal(0, await db.JobLeases.CountAsync(l => l.JobId == id));
    }

    private async Task<string> SourcePathOf(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs
            .Where(job => job.Id == jobId).Select(job => job.MediaFile!.Path).SingleAsync();
    }

    [Theory]
    [InlineData(MediaFileStatus.Probed)]
    [InlineData(MediaFileStatus.Discovered)]
    [InlineData(MediaFileStatus.ProbeFailed)]
    public async Task A_known_interlaced_file_never_gets_a_lease_whatever_its_inventory_says(MediaFileStatus status)
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Known interlace " + status);
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == id);
            job.MediaFile!.FieldOrder = "tt";
            job.MediaFile.Status = status;
            await db.SaveChangesAsync();
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        }

        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Equal(JobStatus.Cancelled, (await result.Jobs.AsNoTracking().SingleAsync(j => j.Id == id)).Status);
        Assert.Equal(0, await result.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_preview_of_a_file_probed_before_field_order_was_captured_still_runs_and_warns()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Interlaced preview");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, fileName: "interlaced preview.mkv");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(job => job.Id == id);
            job.Type = JobType.Preview;
            job.RequestedVideoQuality = 24;
            job.CalibrationClipSeconds = 12;
            job.CalibrationClipStartSeconds = 24;
            await db.SaveChangesAsync();
        }

        using var claim = await ClaimWhenReady(worker);

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        using var admin = Admin();
        var preview = await admin.GetFromJsonAsync<JsonElement>($"/api/preview/{id}");
        Assert.True(preview.GetProperty("sourceInterlaced").GetBoolean());
    }

    private async Task OptIntoDeinterlacing(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == jobId);
        job.MediaFile!.Library!.DeinterlaceVideo = true;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_video_whose_library_reduces_noise_stays_on_the_server_and_stays_queued()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Noise reduction");
        var id = await QueueAJob(fileName: "grainy tape.mkv");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == id);
            job.MediaFile!.Library!.NoiseReduction = Optimisarr.Core.Queue.NoiseReduction.Light;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Equal(JobStatus.Queued, (await result.Jobs.AsNoTracking().SingleAsync(j => j.Id == id)).Status);
        Assert.Equal(0, await result.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_denoised_video_in_a_worker_only_library_never_says_it_is_waiting_for_a_worker()
    {
        await EnableRemoteWorkers();
        await PairCapableWorker("Noise label");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, fileName: "grainy label.mkv");
        Assert.True((await JobRow(id)).GetProperty("waitingForWorker").GetBoolean());
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == id);
            job.MediaFile!.Library!.NoiseReduction = Optimisarr.Core.Queue.NoiseReduction.Light;
            await db.SaveChangesAsync();
        }

        Assert.False((await JobRow(id)).GetProperty("waitingForWorker").GetBoolean());
    }

    [Fact]
    public async Task A_source_that_will_be_deinterlaced_stays_on_the_server_and_stays_queued()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Deinterlace known");
        var id = await QueueAJob(fileName: "interlaced known.mkv");
        await OptIntoDeinterlacing(id);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            (await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == id)).MediaFile!.FieldOrder = "tt";
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Equal(JobStatus.Queued, (await result.Jobs.AsNoTracking().SingleAsync(j => j.Id == id)).Status);
        Assert.Equal(0, await result.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_file_probed_before_field_order_was_captured_is_kept_on_the_server_once_the_probe_answers()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Deinterlace legacy");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, fileName: "interlaced legacy.mkv");
        await OptIntoDeinterlacing(id);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await result.Jobs.Include(j => j.MediaFile).AsNoTracking().SingleAsync(j => j.Id == id);
        Assert.Equal("tt", job.MediaFile!.FieldOrder);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(0, await result.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_stale_progressive_row_is_corrected_so_a_deinterlaced_job_moves_to_the_server()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Deinterlace stale");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, fileName: "interlaced stale.mkv");
        await OptIntoDeinterlacing(id);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            (await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == id)).MediaFile!.FieldOrder = "progressive";
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await result.Jobs.Include(j => j.MediaFile).AsNoTracking().SingleAsync(j => j.Id == id);
        Assert.Equal("tt", job.MediaFile!.FieldOrder);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(0, await result.JobLeases.CountAsync(l => l.JobId == id));
    }

    [Fact]
    public async Task A_failed_field_order_probe_does_not_produce_an_assignment()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Failing probe");
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly, fileName: "probe-fails.mkv");

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Equal(0, await db.JobLeases.CountAsync(l => l.JobId == id));
        Assert.Null((await db.Jobs.Include(j => j.MediaFile).AsNoTracking().SingleAsync(j => j.Id == id)).MediaFile!.FieldOrder);
    }

    [Theory]
    [InlineData(JobType.Preview, false)]
    [InlineData(JobType.Calibration, false)]
    [InlineData(JobType.Preview, true)]
    [InlineData(JobType.Calibration, true)]
    public async Task Interactive_jobs_can_be_claimed_without_becoming_normal_jobs(JobType type, bool strict)
    {
        await EnableRemoteWorkers(strict);
        var worker = await PairCapableWorker("Interactive " + type);
        var id = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.FindAsync(id);
            job!.Type = type;
            job.CalibrationSessionId = type == JobType.Calibration ? Guid.NewGuid() : null;
            job.RequestedVideoQuality = 24;
            job.RequestedRuleProfile = type == JobType.Calibration ? RuleProfile.ConservativeHevc : null;
            job.CalibrationClipSeconds = 12;
            job.CalibrationClipStartSeconds = 24;
            await db.SaveChangesAsync();
        }
        // Preparation runs outside the request (#428); a fast fixture may already be ready
        // on the first claim. Keep that response so a successfully acquired lease is not lost.
        using var claim = await ClaimWhenReady(worker);
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        using var check = _api.Services.CreateScope();
        var saved = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.FindAsync(id);
        Assert.Equal(type, saved!.Type);
        Assert.Equal(JobStatus.Leased, saved.Status);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetGuid();
        Assert.Equal(4, assignment.GetProperty("sourceBytes").GetInt64());
        Assert.Equal(strict, assignment.GetProperty("fullVerification").ValueKind != JsonValueKind.Null);
        if (strict) Assert.True(assignment.GetProperty("fullVerification").GetProperty("countVideoFrames").GetBoolean());
        var arguments = assignment.GetProperty("arguments").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.DoesNotContain("-t", arguments);
        Assert.DoesNotContain("-ss", arguments);
        using var source = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.OK, source.StatusCode);
        Assert.Equal(new byte[] { 1, 3, 5, 7 }, await source.Content.ReadAsByteArrayAsync());
        var sourceHash = source.Headers.GetValues("X-Optimisarr-Source-Sha256").Single();
        var database = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var lease = await database.JobLeases.FindAsync(leaseId);
        var frozen = lease!.VerificationWorkJson;
        var tampered = System.Text.Json.Nodes.JsonNode.Parse(frozen!)!;
        var originalPath = await database.MediaFiles.Where(media => media.Id == saved.MediaFileId).Select(media => media.Path).SingleAsync();
        tampered["workerSample"]!["path"] = originalPath;
        tampered["original"]!["path"] = originalPath;
        lease.VerificationWorkJson = tampered.ToJsonString();
        await database.SaveChangesAsync();
        using var refused = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        lease.VerificationWorkJson = frozen;
        await database.SaveChangesAsync();
        var bytes = new byte[] { 2, 4, 6, 8 };
        using var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/workers/leases/{leaseId}/result");
        upload.Headers.Add("X-Optimisarr-Source-Sha256", sourceHash);
        upload.Headers.Add("X-Optimisarr-Candidate-Sha256", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        upload.Content = new ByteArrayContent(bytes);
        using var delivered = await worker.SendAsync(upload);
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Entry(saved).ReloadAsync();
        Assert.Equal(JobStatus.AwaitingVerification, saved.Status);
        var expectedRoot = Optimisarr.Api.Queue.WorkerJobPaths.Root(
            Optimisarr.Api.Queue.WorkPaths.Resolve(check.ServiceProvider.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>()), saved);
        Assert.Equal(Path.GetFullPath(expectedRoot), Path.GetDirectoryName(saved.WorkOutputPath!));
        Assert.Equal(type, saved.Type);
        File.Delete(saved.WorkOutputPath!);
    }

    [Theory]
    [InlineData(JobType.Preview)]
    [InlineData(JobType.Calibration)]
    public async Task Interactive_audio_keeps_its_local_path_instead_of_entering_a_worker_search(JobType type)
    {
        await EnableRemoteWorkers(strict: true);
        var worker = await PairWorker("Audio interactive", 1, [], [], ["aac"], protocolMaximum: WorkerProtocol.Current);
        var id = await QueueAJob(videoEncoder: null, placement: WorkPlacement.WorkerOnly, fileName: "track.flac");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == id);
            job.Type = type;
            job.CalibrationSessionId = type == JobType.Calibration ? Guid.NewGuid() : null;
            job.RequestedAudioBitrateKbps = 128;
            var media = job.MediaFile!;
            media.MediaKind = MediaKind.Audio; media.VideoCodec = null; media.Width = null; media.Height = null;
            media.AudioCodecs = "flac"; media.AudioTrackCount = 1; media.MaxAudioChannels = 2;
            media.Library!.AudioTargetCodec = "aac";
            await db.SaveChangesAsync();
        }
        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task A_previous_worker_cannot_claim_strict_picture_retention_work()
    {
        await EnableRemoteWorkers(strict: true);
        try
        {
            var worker = await PairWorker("Previous picture verifier", 1, ["libx265"], [], protocolMaximum: 8);
            var job = await QueueAJob(targetContainer: "mkv");
            using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
            Assert.Equal(JobStatus.Queued, await StatusOf(job));
        }
        finally { await EnableRemoteWorkers(); }
    }

    [Fact]
    public async Task A_protocol_6_worker_cannot_claim_v1_but_can_claim_ungated_work()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Previous worker", 1, ["libx265"], [], protocolMaximum: 6);
        var gated = await QueueAJob(qualityGate: true, targetContainer: "mkv");
        var ungated = await QueueAJob(qualityGate: false, targetContainer: "mkv");
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOf(gated));
        Assert.Equal(JobStatus.Leased, await StatusOf(ungated));
    }

    [Fact]
    public async Task A_high_frame_rate_Matroska_source_keeps_legacy_without_a_subtitle_probe()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("HFR policy");
        await QueueAJob(qualityGate: true, fileName: "high-fps.mkv");
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("vmaf_v0.6.1", assignment.GetProperty("quality").GetProperty("model").GetString());
    }

    private Task<HttpClient> PairWorkerWithEncoders(string name, params string[] encoders) =>
        PairWorkerWithEncoders(name, 1, encoders);

    private Task<HttpClient> PairWorkerWithEncoders(string name, int concurrency, params string[] encoders) =>
        PairWorker(name, concurrency, encoders, decoders: []);

    private async Task<HttpClient> PairWorker(
        string name, int concurrency, string[] encoders, string[] decoders, string[]? audioEncoders = null,
        string operatingSystem = "linux", string? sidecarVersion = null, int protocolMaximum = WorkerProtocol.Current)
    {
        var admin = Admin();
        var issued = await admin.PostAsync("/api/workers/pairing-code", null);
        issued.EnsureSuccessStatusCode();
        var pin = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

        var paired = await _api.CreateClient().PostAsJsonAsync("/api/workers/pair", new
        {
            code = pin,
            name,
            operatingSystem,
            sidecarVersion,
            architecture = "x64",
            protocolMinimum = 1,
            protocolMaximum,
            videoEncoders = encoders,
            audioEncoders = audioEncoders ?? ["aac"],
            hardwareDecoders = decoders,
            vmaf = "Cpu",
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = concurrency,
        });
        paired.EnsureSuccessStatusCode();
        var credential = (await paired.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("credential").GetString()!;

        var worker = _api.CreateClient();
        worker.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return worker;
    }

    /// <summary>Puts one queued job in front of the workers and returns its id.</summary>
    private async Task<int> QueueAJob(
        string? videoEncoder = "libx265",
        VideoQualityStrategy strategy = VideoQualityStrategy.Fixed,
        RuleProfile profile = RuleProfile.ConservativeHevc,
        WorkPlacement placement = WorkPlacement.Anywhere,
        bool qualityGate = false,
        string? videoAudioCodec = null,
        string fileName = "film.mkv", string? targetContainer = null)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var library = new Library
        {
            Name = "Leases",
            Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
            VideoQualityStrategy = strategy,
            RuleProfile = profile,
            WorkPlacement = placement,
            VmafQualityGateEnabled = qualityGate ? true : null,
            VideoAudioCodec = videoAudioCodec,
            TargetContainer = targetContainer,
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        _createdLibraries.Add(library.Id);

        Directory.CreateDirectory(library.Path);
        var sourcePath = Path.Combine(library.Path, fileName);
        // Real bytes on disk: the source route streams and hashes the actual file, so a row
        // pointing at nothing would only exercise the missing-file path.
        await File.WriteAllBytesAsync(sourcePath, SourceBytes);

        var file = new MediaFile
        {
            LibraryId = library.Id,
            Path = sourcePath,
            RelativePath = fileName,
            SizeBytes = SourceBytes.Length,
            // The inventory's picture facts, as a scan would have recorded them: the assignment
            // names its VMAF model from the size, and a re-encode needs a video to re-encode.
            MediaKind = MediaKind.Video,
            VideoCodec = "h264",
            PixelFormat = "yuv420p",
            Width = 1920,
            Height = 1080,
            VideoProfile = "High",
            // Known so a worker's encoded seconds can become a fraction of the whole.
            DurationSeconds = 100,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();

        var job = new Job
        {
            MediaFileId = file.Id,
            LibraryId = library.Id,
            Status = JobStatus.Queued,
            Type = JobType.Normal,
            VideoEncoder = videoEncoder,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    // An M4A's tags are written into it on this server after the encode (#593), so AAC music is never offered.
    [Theory]
    [InlineData("aac", "aac", "m4a", 6, WorkPlacement.WorkerOnly, false)]
    [InlineData("aac", "aac", "m4a", 6, WorkPlacement.Anywhere, false)]
    [InlineData("aac", "aac", "m4a", 5, WorkPlacement.WorkerOnly, false)]
    [InlineData("aac", "libopus", "m4a", 6, WorkPlacement.WorkerOnly, false)]
    [InlineData("aac", "aac", "m4a", 6, WorkPlacement.LocalOnly, false)]
    [InlineData("opus", "libopus", "opus", 6, WorkPlacement.WorkerOnly, true)]
    [InlineData("mp3", "libmp3lame", "mp3", 6, WorkPlacement.WorkerOnly, true)]
    public async Task Audio_claims_require_placement_protocol_and_the_proved_encoder(string codec, string encoder, string extension, int protocol, WorkPlacement placement, bool claim)
    {
        await EnableRemoteWorkers(strict: true);
        var worker = await PairWorker("Audio only", 1, [], [], [encoder], protocolMaximum: protocol);
        var id = await QueueAJob(videoEncoder: null, placement: placement, qualityGate: true, fileName: "track.flac");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == id);
            var media = job.MediaFile!;
            media.MediaKind = MediaKind.Audio; media.VideoCodec = null; media.Width = null; media.Height = null;
            media.AudioCodecs = "flac"; media.AudioTrackCount = 1; media.MaxAudioChannels = 2;
            media.Library!.AudioTargetCodec = codec;
            await db.SaveChangesAsync();
        }
        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        if (!claim) { Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); return; }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var assignment = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)MediaKind.Audio, assignment.GetProperty("kind").GetInt32());
        Assert.Equal(encoder, assignment.GetProperty("audioEncoder").GetString());
        Assert.Equal(extension, assignment.GetProperty("outputExtension").GetString());
        Assert.False(assignment.GetProperty("quality").GetProperty("measure").GetBoolean());
        Assert.Equal(2, assignment.GetProperty("fullVerification").GetProperty("version").GetInt32());
    }

    private async Task<int> WorkerIdNamed(string name)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        return await db.Workers.Where(w => w.Name == name && w.RevokedAt == null)
            .OrderByDescending(w => w.Id).Select(w => w.Id).FirstAsync();
    }

    [Theory]
    [InlineData(ExclusionSource.Manual)]
    [InlineData(ExclusionSource.RepeatedFailures)]
    public async Task An_exclusion_added_after_enqueue_prevents_a_worker_claim(ExclusionSource source)
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Excluded");
        var jobId = await QueueAJob();
        await ExcludeJob(jobId, source);

        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.False(await db.JobLeases.AnyAsync(l => l.JobId == jobId));
        Assert.NotEqual(JobStatus.Leased, await StatusOf(jobId));
    }

    [Theory]
    [InlineData(ExclusionSource.Manual)]
    [InlineData(ExclusionSource.RepeatedFailures)]
    public async Task Retrying_an_excluded_file_preserves_its_failure_evidence(ExclusionSource source)
    {
        var jobId = await QueueAJob();
        await ExcludeJob(jobId, source);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.Status = JobStatus.Failed;
            job.ProcessLog = "original diagnostics";
            await db.SaveChangesAsync();
        }
        using var response = await Admin().PostAsync($"/api/jobs/{jobId}/retry", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var read = _api.Services.CreateScope();
        var stored = await read.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, stored.Status);
        Assert.Equal("original diagnostics", stored.ProcessLog);
    }

    [Fact]
    public async Task Excluded_jobs_do_not_fill_the_worker_shortlist_and_starve_eligible_work()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Eligible after exclusions");
        for (var i = 0; i < 25; i++)
            await ExcludeJob(await QueueAJob(), ExclusionSource.Manual);
        var eligible = await QueueAJob();
        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(eligible));
    }

    [Theory]
    [InlineData("cleanup")]
    [InlineData("local")]
    [InlineData("encoder")]
    [InlineData("audio")]
    [InlineData("handback")]
    public async Task Unofferable_jobs_beyond_a_full_page_do_not_starve_a_worker(string reason)
    {
        await EnableRemoteWorkers();
        var name = $"Past a page of {reason}";
        var worker = await PairCapableWorker(name);
        var workerId = await WorkerIdNamed(name);
        for (var i = 0; i < 30; i++)
        {
            var id = await QueueAJob(
                profile: reason == "cleanup" ? RuleProfile.TrackCleanup : RuleProfile.ConservativeHevc,
                placement: reason == "local" ? WorkPlacement.LocalOnly : WorkPlacement.Anywhere);
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library)
                .SingleAsync(j => j.Id == id);
            if (reason == "encoder") job.MediaFile!.Library!.TargetVideoCodec = "av1";
            if (reason == "audio")
            {
                job.MediaFile!.MediaKind = MediaKind.Audio;
                job.MediaFile.Library!.AudioTargetCodec = "opus";
            }
            if (reason == "handback") db.JobLeases.Add(new JobLease
            {
                Id = Guid.NewGuid(), JobId = id, WorkerId = workerId,
                State = Optimisarr.Core.Workers.LeaseState.Released,
                AcquiredAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                EndedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1),
            });
            await db.SaveChangesAsync();
        }
        var eligible = await QueueAJob();
        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(eligible));
    }

    [Fact]
    public async Task Worker_claims_honor_highest_priority_before_age()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Priority order");
        var oldest = await QueueAJob();
        var urgent = await QueueAJob();
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            (await db.Jobs.SingleAsync(j => j.Id == urgent)).Priority = 10;
            await db.SaveChangesAsync();
        }
        using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(urgent));
        Assert.Equal(JobStatus.Queued, await StatusOf(oldest));
    }

    private async Task ExcludeJob(int jobId, ExclusionSource source)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        db.Exclusions.Add(new Exclusion { Path = job.MediaFile!.Path, RelativePath = job.MediaFile.RelativePath,
            LibraryId = job.LibraryId, Source = source });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_claim_still_preparing_when_pause_returns_cannot_acquire_a_lease()
    {
        await EnableRemoteWorkers();
        using var paired = await PairCapableWorker("Pause during source preparation");
        var waitingJob = await QueueAJob();
        var preparation = new WaitingSourcePreflight();
        using var factory = _api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISourceTimelinePreflight>();
            services.AddSingleton<ISourceTimelinePreflight>(preparation);
        }));
        using var worker = factory.CreateClient();
        worker.DefaultRequestHeaders.Authorization = paired.DefaultRequestHeaders.Authorization;
        using var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = Admin().DefaultRequestHeaders.Authorization;
        var claim = worker.PostAsJsonAsync("/api/workers/claim", new { });
        try
        {
            await preparation.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // A source probe must not keep Pause waiting. The claim commits only after preparation.
            using var paused = await admin.PostAsync("/api/queue/pause", null).WaitAsync(TimeSpan.FromSeconds(5));
            paused.EnsureSuccessStatusCode();
            preparation.Release.TrySetResult();
            using var refused = await claim.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.NoContent, refused.StatusCode);
            Assert.Equal(JobStatus.Queued, await StatusOf(waitingJob));
        }
        finally
        {
            preparation.Release.TrySetResult();
            (await admin.PostAsync("/api/queue/resume", null)).EnsureSuccessStatusCode();
            await claim.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private sealed class WaitingSourcePreflight : ISourceTimelinePreflight
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<SourceTimelineVerdict> CheckAsync(string path, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return SourceTimelineVerdict.Clear;
        }
    }

    [Theory]
    [InlineData(WorkPlacement.Anywhere)]
    [InlineData(WorkPlacement.PreferWorker)]
    [InlineData(WorkPlacement.WorkerOnly)]
    public async Task Queue_pause_blocks_new_worker_claims_but_keeps_existing_leases_renewable(WorkPlacement placement)
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Pause respects all placements", concurrency: 2);
        var runningJob = await QueueAJob(placement: placement);
        using var first = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var leaseId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        var waitingJob = await QueueAJob(placement: placement);
        var admin = Admin();

        try
        {
            (await admin.PostAsync("/api/queue/pause", null)).EnsureSuccessStatusCode();
            using var refused = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, refused.StatusCode);
            Assert.Equal(JobStatus.Queued, await StatusOf(waitingJob));
            Assert.Equal(JobStatus.Leased, await StatusOf(runningJob));
            using var renewed = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { });
            Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        }
        finally
        {
            (await admin.PostAsync("/api/queue/resume", null)).EnsureSuccessStatusCode();
        }

        using var offered = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, offered.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(waitingJob));
    }

    [Fact]
    public async Task A_draining_worker_is_offered_nothing_until_it_is_resumed()
    {
        // Drain is a claim refusal and nothing more. The queue is untouched, the worker keeps
        // checking in, and resuming hands it the same job it was refused a moment earlier.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Drainer");
        var workerId = await WorkerIdNamed("Drainer");
        var jobId = await QueueAJob();
        var admin = Admin();

        using var drained = await admin.PostAsync($"/api/workers/{workerId}/drain", null);
        Assert.Equal(HttpStatusCode.OK, drained.StatusCode);
        var drainedRow = await drained.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(JsonValueKind.Null, drainedRow.GetProperty("drainRequestedAt").ValueKind);

        using var refused = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, refused.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOf(jobId));

        using var resumed = await admin.DeleteAsync($"/api/workers/{workerId}/drain");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        var resumedRow = await resumed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, resumedRow.GetProperty("drainRequestedAt").ValueKind);

        using var offered = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, offered.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));
    }

    [Fact]
    public async Task Draining_keeps_the_lease_a_worker_already_holds()
    {
        // The whole point of drain over revoke: work in flight finishes. The lease still renews,
        // the operator can see it is what the drain is waiting on, and the sidecar hears about
        // the drain on its next check-in rather than at the end of the job.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Finisher");
        var workerId = await WorkerIdNamed("Finisher");
        await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var drained = await Admin().PostAsync($"/api/workers/{workerId}/drain", null);
        Assert.Equal(HttpStatusCode.OK, drained.StatusCode);
        Assert.Equal(1, (await drained.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("heldLeases").GetInt32());

        using var renewed = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);

        using var beat = await worker.PostAsJsonAsync("/api/workers/heartbeat", new
        {
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = 1,
        });
        Assert.Equal(HttpStatusCode.OK, beat.StatusCode);
        Assert.True((await beat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("draining").GetBoolean());
    }

    [Fact]
    public async Task Claiming_is_refused_when_the_worker_cannot_run_the_jobs_audio_encoder()
    {
        // The library form offers Opus, which the server emits as libopus. The macOS sidecar's
        // bundled FFmpeg has no libopus, so before this the job was handed over, failed with
        // "Unknown encoder", and came straight back to be offered again.
        await EnableRemoteWorkers();
        var worker = await PairWorker("NoOpus", 1, ["libx265"], [], audioEncoders: ["aac"]);
        await QueueAJob(videoAudioCodec: "opus");

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_worker_that_can_run_the_jobs_audio_encoder_is_offered_it()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("HasOpus", 1, ["libx265"], [], audioEncoders: ["aac", "libopus"]);
        await QueueAJob(videoAudioCodec: "opus");

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_protocol_13_worker_cannot_claim_a_soundtrack_gate(bool downmix)
    {
        await EnableRemoteWorkers(strict: true);
        var worker = await PairWorker("Previous soundtrack verifier", 1, ["libx265"], [], audioEncoders: ["aac"], protocolMaximum: 13);
        var jobId = await QueueAJob(videoAudioCodec: "aac");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = await db.Libraries.SingleAsync(l => l.Id == db.Jobs.Single(j => j.Id == jobId).LibraryId);
            library.SoundtrackQualityGateEnabled = true;
            library.MaximumSoundtrackQualityDistance = 0.01;
            library.DownmixToStereo = downmix;
            var media = await db.MediaFiles.SingleAsync(m => m.Id == db.Jobs.Single(j => j.Id == jobId).MediaFileId);
            media.AudioTrackCount = 1; media.AudioCodecs = "flac"; media.MaxAudioChannels = 2;
            await db.SaveChangesAsync();
        }
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOf(jobId));
        using var check = _api.Services.CreateScope();
        var workerId = await WorkerIdNamed("Previous soundtrack verifier");
        var savedWorker = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Workers.SingleAsync(w => w.Id == workerId);
        Assert.Contains("protocol 14", savedWorker.LastProblem);
    }

    [Fact]
    public async Task A_protocol_14_worker_is_not_offered_a_keyframe_interval_and_the_job_waits()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Previous GOP", 1, ["libx265"], [], protocolMaximum: 14);
        var jobId = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        await SetKeyframeInterval(jobId, 10);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOf(jobId));
        using var check = _api.Services.CreateScope();
        var workerId = await WorkerIdNamed("Previous GOP");
        var savedWorker = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Workers.SingleAsync(w => w.Id == workerId);
        Assert.Contains("protocol 15", savedWorker.LastProblem);
    }

    [Fact]
    public async Task A_mac_worker_before_protocol_15_is_told_videotoolbox_needs_an_update()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Older Mac", 1, ["libx265", "hevc_videotoolbox"], [],
            operatingSystem: "macos", protocolMaximum: 14);
        await QueueAJob(placement: WorkPlacement.WorkerOnly);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        using var check = _api.Services.CreateScope();
        var workerId = await WorkerIdNamed("Older Mac");
        var savedWorker = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Workers.SingleAsync(w => w.Id == workerId);
        Assert.Equal(Optimisarr.Api.Workers.WorkerProblems.OlderVideoToolbox, savedWorker.LastProblem);
    }

    [Fact]
    public async Task A_current_mac_worker_is_not_told_videotoolbox_needs_an_update()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Current Mac", 1, ["libx265", "hevc_videotoolbox"], [], operatingSystem: "macos");
        await QueueAJob(placement: WorkPlacement.WorkerOnly);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        using var check = _api.Services.CreateScope();
        var workerId = await WorkerIdNamed("Current Mac");
        var savedWorker = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Workers.SingleAsync(w => w.Id == workerId);
        Assert.NotEqual(Optimisarr.Api.Workers.WorkerProblems.OlderVideoToolbox, savedWorker.LastProblem);
    }

    [Fact]
    public async Task A_current_worker_receives_the_keyframe_interval_in_frames_of_the_source_rate()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Current GOP", 1, ["libx265"], []);
        var jobId = await QueueAJob();
        await SetKeyframeInterval(jobId, 10);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("arguments")
            .EnumerateArray().Select(a => a.GetString()!).ToList();
        // The fixture probe reports 24000/1001, so ten seconds is 240 frames.
        Assert.Equal("240", arguments[arguments.IndexOf("-g") + 1]);
    }

    [Fact]
    public async Task A_protocol_15_amd_worker_is_given_its_cpu_encoder_instead_of_amf()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Previous AMD", 1, ["libx265", "hevc_amf"], [], protocolMaximum: 15);
        await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("arguments")
            .EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal("libx265", arguments[arguments.IndexOf("-c:v:0") + 1]);
        Assert.DoesNotContain("-qp_i", arguments);
    }

    [Fact]
    public async Task A_current_amd_worker_receives_an_amf_constant_quality_command_with_the_keyframe_interval()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Current AMD", 1, ["libx265", "hevc_amf"], []);
        var jobId = await QueueAJob();
        await SetKeyframeInterval(jobId, 10);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("arguments")
            .EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal("hevc_amf", arguments[arguments.IndexOf("-c:v:0") + 1]);
        Assert.Equal("cqp", arguments[arguments.IndexOf("-rc") + 1]);
        Assert.Contains("-qp_i", arguments);
        Assert.Equal("240", arguments[arguments.IndexOf("-g") + 1]);
        Assert.DoesNotContain("-hwaccel", arguments);
    }

    [Fact]
    public async Task A_protocol_18_worker_is_refused_AV1_variance_boost_before_its_source_is_probed()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Previous AV1", 1, ["libsvtav1"], [], protocolMaximum: 18);
        // Preparation would refuse this source for its failed probe, so any other reason came first.
        var jobId = await QueueAJob(profile: RuleProfile.ExperimentalAv1, placement: WorkPlacement.WorkerOnly, fileName: "probe-fails.mkv");
        await UseStrongerAdaptiveQuantisation(jobId);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOf(jobId));
        using var check = _api.Services.CreateScope();
        var workerId = await WorkerIdNamed("Previous AV1");
        var savedWorker = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Workers.SingleAsync(w => w.Id == workerId);
        Assert.Contains("protocol 19", savedWorker.LastProblem);
    }

    [Theory]
    [InlineData("libsvtav1", false)]
    [InlineData("av1_nvenc", true)]
    public async Task A_protocol_18_worker_keeps_the_AV1_jobs_that_need_no_variance_boost(string encoder, bool stronger)
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Previous AV1 " + encoder, 1, [encoder], [], protocolMaximum: 18);
        var jobId = await QueueAJob(profile: RuleProfile.ExperimentalAv1, placement: WorkPlacement.WorkerOnly);
        if (stronger) await UseStrongerAdaptiveQuantisation(jobId);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.DoesNotContain("-svtav1-params", await claim.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_current_worker_receives_AV1_variance_boost()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Current AV1", 1, ["libsvtav1"], []);
        await UseStrongerAdaptiveQuantisation(await QueueAJob(profile: RuleProfile.ExperimentalAv1));

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("arguments")
            .EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal(EncoderTuningPolicy.SvtAv1VarianceBoost, arguments[arguments.IndexOf("-svtav1-params") + 1]);
    }

    private async Task UseStrongerAdaptiveQuantisation(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var libraryId = await db.Jobs.Where(j => j.Id == jobId).Select(j => j.LibraryId).SingleAsync();
        var library = await db.Libraries.SingleAsync(l => l.Id == libraryId);
        library.StrongerAdaptiveQuantisation = true;
        await db.SaveChangesAsync();
    }

    private async Task SetKeyframeInterval(int jobId, int seconds)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var libraryId = await db.Jobs.Where(j => j.Id == jobId).Select(j => j.LibraryId).SingleAsync();
        var library = await db.Libraries.SingleAsync(l => l.Id == libraryId);
        library.KeyframeIntervalSeconds = seconds;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_worker_job_keeps_the_servers_soundtrack_bitrate_evidence()
    {
        // The server chooses a worker job's soundtrack bitrates, so it must also keep why. Without
        // this a fallback left no trace, and the queue could not say what the worker was sent.
        await EnableRemoteWorkers();
        var worker = await PairWorker("Soundtracks", 1, ["libx265"], [], audioEncoders: ["aac"]);
        var jobId = await QueueAJob(videoAudioCodec: "aac");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = await db.Libraries.SingleAsync(l => l.Id == db.Jobs.Single(j => j.Id == jobId).LibraryId);
            library.VideoAudioBitrateKbps = 128;
            library.SoundtrackQualityGateEnabled = true;
            library.MaximumSoundtrackQualityDistance = 0.01;
            library.AdaptiveSoundtrackQuality = true;
            await db.SaveChangesAsync();
        }

        HttpResponseMessage claim;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((claim = await worker.PostAsJsonAsync("/api/workers/claim", new { })).StatusCode == HttpStatusCode.NoContent
            && DateTime.UtcNow < deadline)
        {
            claim.Dispose();
            await Task.Delay(100);
        }

        using (claim) Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var evidence = (await JobRow(jobId)).GetProperty("soundtrackSearchJson").GetString();
        Assert.NotNull(evidence);
        Assert.Contains("library bitrate", evidence);
    }

    [Fact]
    public async Task A_check_in_refreshes_what_the_worker_can_do()
    {
        // Capabilities used to be recorded once, at pairing. A sidecar re-probes itself on every
        // launch, so after a rebuilt FFmpeg or a broken encoder the server was scheduling against
        // what was true the day the two were introduced, and only re-pairing corrected it.
        await EnableRemoteWorkers();
        var worker = await PairWorker("Changes", 1, ["libx265"], [], audioEncoders: ["aac"]);
        var workerId = await WorkerIdNamed("Changes");

        using var beat = await worker.PostAsJsonAsync("/api/workers/heartbeat", new
        {
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = 1,
            videoEncoders = new[] { "libx265", "hevc_videotoolbox" },
            audioEncoders = new[] { "aac", "libopus" },
            hardwareDecoders = new[] { "videotoolbox" },
            vmaf = "Cpu",
        });
        Assert.Equal(HttpStatusCode.OK, beat.StatusCode);

        var row = await WorkerRow(workerId);
        Assert.Contains("hevc_videotoolbox", row.GetProperty("videoEncoders").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("videotoolbox", row.GetProperty("hardwareDecoders").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_check_in_that_omits_capabilities_leaves_them_alone()
    {
        // An older sidecar sends only free space and concurrency. Treating that as "proves
        // nothing" would drain a working worker on its first check-in after a server upgrade.
        await EnableRemoteWorkers();
        var worker = await PairWorker("Older", 1, ["libx265"], [], audioEncoders: ["aac"]);
        var workerId = await WorkerIdNamed("Older");

        using var beat = await worker.PostAsJsonAsync("/api/workers/heartbeat", new
        {
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = 1,
        });
        Assert.Equal(HttpStatusCode.OK, beat.StatusCode);

        var row = await WorkerRow(workerId);
        Assert.Contains("libx265", row.GetProperty("videoEncoders").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task A_worker_is_not_offered_a_job_it_just_handed_back()
    {
        // Releasing puts the job straight back on the queue, and the claim loop offers the
        // highest-priority queued job to whoever asks. Before this, the same worker took it again
        // on its very next check-in and downloaded the whole source afresh to fail the same way.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Fussy");
        await QueueAJob();

        using var first = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var second = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
    }

    [Fact]
    public async Task A_worker_handback_with_a_qsv_timestamp_failure_is_recorded_and_avoids_qsv_next_time()
    {
        // Boothby failed this way 20 times on 2026-11-09 and the server never knew why: a release
        // carried no reason. Now the worker says, the attempt is kept on the job, and the next
        // assignment avoids QSV instead of failing at the same frame again.
        await EnableRemoteWorkers();
        var worker = await PairWorker("Boothby", 1, ["hevc_qsv", "hevc_vaapi", "libx265"], ["qsv", "vaapi"]);
        var jobId = await QueueAJob(videoEncoder: null);

        using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var assignment = await claimed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("hevc_qsv", assignment.GetProperty("videoEncoder").GetString());
        var leaseId = assignment.GetProperty("leaseId").GetString()!;
        const string failure = "FFmpeg exited with code 234.\n[vost#0:0/hevc_qsv @ 0x5626] Non-monotonic DTS; previous: 16507520, "
            + "current: 16444160; Error submitting a packet to the muxer: Invalid argument\nConversion failed!";
        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { failure });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Queued, job.Status);
            Assert.True(job.AvoidIntelQsv);
            Assert.Equal("AvoidIntelQsv", job.RetryReason);
            var attempt = Assert.Single(JobAttemptHistory.Read(job.AttemptHistoryJson));
            Assert.Equal("Boothby", attempt.WorkerName);
            Assert.Equal("IntelQsvTimestamps", attempt.Reason);
            Assert.Contains("Non-monotonic DTS", attempt.ProcessLog);
            var lease = await db.JobLeases.AsNoTracking().SingleAsync(l => l.JobId == jobId);
            Assert.Contains("Non-monotonic DTS", lease.HandbackFailure);
        }
    }

    [Fact]
    public async Task A_second_refusal_of_the_same_job_makes_the_same_worker_wait_twice_as_long()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Repeating");
        var jobId = await QueueAJob();
        using (var scope = _api.Services.CreateScope())
        {
            // One earlier refusal by this worker, and its latest one 15 minutes ago: past the first
            // ten-minute wait, inside the twenty that a second refusal earns.
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var workerId = (await db.Workers.SingleAsync(w => w.Name == "Repeating")).Id;
            var now = DateTimeOffset.UtcNow;
            foreach (var endedAt in new[] { now.AddMinutes(-60), now.AddMinutes(-15) })
            {
                db.JobLeases.Add(new JobLease
                {
                    Id = Guid.NewGuid(), JobId = jobId, WorkerId = workerId, State = LeaseState.Released,
                    AcquiredAt = endedAt.AddMinutes(-3), ExpiresAt = endedAt, EndedAt = endedAt,
                });
            }
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_capacity_return_does_not_restart_the_long_wait_old_refusals_earned()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("CapacityReturner");
        var jobId = await QueueAJob();
        using (var scope = _api.Services.CreateScope())
        {
            // Seven refusals long enough ago that even their six-hour wait is over, then a capacity
            // return 15 minutes ago: that earns only the ordinary ten-minute pause.
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var workerId = (await db.Workers.SingleAsync(w => w.Name == "CapacityReturner")).Id;
            var now = DateTimeOffset.UtcNow;
            for (var refusal = 0; refusal < 7; refusal++)
            {
                var endedAt = now.AddHours(-20 + refusal);
                db.JobLeases.Add(new JobLease { Id = Guid.NewGuid(), JobId = jobId, WorkerId = workerId,
                    State = LeaseState.Released, AcquiredAt = endedAt.AddMinutes(-3), ExpiresAt = endedAt, EndedAt = endedAt });
            }
            db.JobLeases.Add(new JobLease { Id = Guid.NewGuid(), JobId = jobId, WorkerId = workerId,
                State = LeaseState.Released, EndReason = LeaseEndReason.CapacityUnavailable,
                AcquiredAt = now.AddMinutes(-16), ExpiresAt = now.AddMinutes(-15), EndedAt = now.AddMinutes(-15) });
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
    }

    [Fact]
    public async Task A_late_repeat_of_an_old_release_leaves_the_job_with_the_worker_that_claimed_it_since()
    {
        await EnableRemoteWorkers();
        var first = await PairCapableWorker("Earlier");
        var second = await PairCapableWorker("Later");
        var jobId = await QueueAJob();
        using var claimed = await first.PostAsJsonAsync("/api/workers/claim", new { });
        var oldLease = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using (var released = await first.PostAsJsonAsync($"/api/workers/leases/{oldLease}/release", new { }))
        {
            Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        }
        using var reclaimed = await second.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, reclaimed.StatusCode);

        using var repeated = await first.PostAsJsonAsync($"/api/workers/leases/{oldLease}/release",
            new { failure = "FFmpeg exited with code 234.\n[vost#0:0/hevc_qsv @ 0x1] Non-monotonic DTS; Error submitting a packet to the muxer" });

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Leased, job.Status);
        Assert.False(job.AvoidIntelQsv);
        Assert.Null(job.AttemptHistoryJson);
        Assert.Single(await db.JobLeases.AsNoTracking().Where(l => l.JobId == jobId && l.State == LeaseState.Held).ToListAsync());
    }

    [Theory]
    [InlineData("interrupted", null)]
    [InlineData("capacity-unavailable", null)]
    [InlineData("size-budget-exceeded", 5_000_000L)]
    [InlineData("size-budget-undershot", 1L)]
    public async Task A_late_report_about_an_ended_claim_leaves_the_job_with_the_worker_that_claimed_it_since(
        string report, long? observedBytes)
    {
        await EnableRemoteWorkers();
        var first = await PairCapableWorker("Earlier");
        var second = await PairCapableWorker("Later");
        var jobId = await QueueAJob();
        using var claimed = await first.PostAsJsonAsync("/api/workers/claim", new { });
        var oldLease = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
        using (var released = await first.PostAsJsonAsync($"/api/workers/leases/{oldLease}/release", new { }))
        {
            Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        }
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.SingleAsync(l => l.Id == oldLease);
            lease.MaxCandidateBytes = 1_000_000;
            lease.MinCandidateBytes = 1_000;
            await db.SaveChangesAsync();
        }
        using var reclaimed = await second.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, reclaimed.StatusCode);
        var newLease = (await reclaimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();

        using var late = await first.PostAsJsonAsync($"/api/workers/leases/{oldLease}/{report}", new { observedBytes });

        Assert.Equal(HttpStatusCode.NoContent, late.StatusCode);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Leased, job.Status);
            Assert.Null(job.ErrorMessage);
            var old = await db.JobLeases.AsNoTracking().SingleAsync(l => l.Id == oldLease);
            Assert.Equal(LeaseState.Released, old.State);
            Assert.Null(old.EndReason);
        }
        using var renewed = await second.PostAsJsonAsync($"/api/workers/leases/{newLease}/renew", new { });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task A_report_in_an_unreadable_charset_is_a_plain_release()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Odd");
        var jobId = await QueueAJob();
        using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using var content = new StringContent("{}");
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=bogus");

        using var released = await worker.PostAsync($"/api/workers/leases/{leaseId}/release", content);

        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        using var scope = _api.Services.CreateScope();
        var job = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Null(job.AttemptHistoryJson);
    }

    [Fact]
    public async Task A_failure_reported_for_a_job_cancelled_meanwhile_is_not_recorded()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Late");
        var jobId = await QueueAJob();
        using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.Status = JobStatus.Cancelled;
            await db.SaveChangesAsync();
        }

        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release",
            new { failure = "FFmpeg exited with code 255.\nExiting normally, received signal 15." });

        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);
        using var after = _api.Services.CreateScope();
        var stored = await after.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Cancelled, stored.Status);
        Assert.Null(stored.AttemptHistoryJson);
    }

    [Fact]
    public async Task A_worker_handback_that_names_another_failure_is_kept_without_changing_the_encoder()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Plain");
        var jobId = await QueueAJob();

        using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release",
            new { failure = "FFmpeg exited with code 1.\nNo space left on device" });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.False(job.AvoidIntelQsv);
        Assert.Null(job.RetryReason);
        var attempt = Assert.Single(JobAttemptHistory.Read(job.AttemptHistoryJson));
        Assert.Equal("WorkerHandback", attempt.Reason);
        Assert.Contains("No space left", attempt.ProcessLog);
    }

    [Fact]
    public async Task A_worker_hardware_decode_refusal_switches_the_next_claim_to_software_decode()
    {
        await EnableRemoteWorkers();
        var first = await PairWorker("CudaA", 1, ["hevc_nvenc"], ["cuda"]);
        var second = await PairWorker("CudaB", 1, ["hevc_nvenc"], ["cuda"]);
        var jobId = await QueueAJob(videoEncoder: null);

        using var firstClaim = await first.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, firstClaim.StatusCode);
        var firstBody = await firstClaim.Content.ReadFromJsonAsync<JsonElement>();
        var firstLeaseId = firstBody.GetProperty("leaseId").GetString()!;
        var firstArgs = firstBody.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Contains("-hwaccel", firstArgs);
        Assert.Contains("cuda", firstArgs);

        using var released = await first.PostAsJsonAsync($"/api/workers/leases/{firstLeaseId}/release",
            new
            {
                failure = "FFmpeg exited with code -40.\n"
                    + "[h264 @ 0x1] decoder->cvdl->cuvidCreateDecoder(&decoder->decoder, params) failed -> CUDA_ERROR_INVALID_VALUE: invalid argument\n"
                    + "[h264 @ 0x1] Failed setup for format cuda: hwaccel initialisation returned error."
            });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.True(job.PreferSoftwareDecode);
            Assert.Equal(HardwareDecodeFallback.WorkerHardwareDecodeRetryReason, job.RetryReason);
            var attempt = Assert.Single(JobAttemptHistory.Read(job.AttemptHistoryJson));
            Assert.Equal("WorkerHandback", attempt.Reason);
            Assert.Equal("cuda", attempt.HardwareDecoder);
            Assert.Contains("cuvidCreateDecoder", attempt.ProcessLog);
        }

        // The next claim uses server-built software decode with the GPU encoder and clears lease.HardwareDecoder.
        using var secondClaim = await second.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, secondClaim.StatusCode);
        var secondBody = await secondClaim.Content.ReadFromJsonAsync<JsonElement>();
        var secondLeaseId = Guid.Parse(secondBody.GetProperty("leaseId").GetString()!);
        var secondArgs = secondBody.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.DoesNotContain("-hwaccel", secondArgs);
        Assert.DoesNotContain("-hwaccel_output_format", secondArgs);
        Assert.Contains("hevc_nvenc", secondArgs);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var secondLease = await db.JobLeases.AsNoTracking().SingleAsync(l => l.Id == secondLeaseId);
            Assert.Null(secondLease.HardwareDecoder);
        }
    }

    [Fact]
    public async Task A_worker_without_hardware_decode_does_not_flip_prefer_software_decode()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("CpuOnly", 1, ["libx265"], []);
        var jobId = await QueueAJob(videoEncoder: null);

        using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var leaseId = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release",
            new { failure = "FFmpeg exited with code -40.\nImpossible to convert between the formats" });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
        Assert.False(job.PreferSoftwareDecode);
        Assert.Null(job.RetryReason);
    }

    [Fact]
    public async Task Another_worker_may_still_take_a_job_one_worker_handed_back()
    {
        // The pause is per worker. A job one machine cannot encode may be exactly what another can,
        // and holding it from everyone would strand it.
        await EnableRemoteWorkers();
        var first = await PairCapableWorker("Refuser");
        var second = await PairCapableWorker("Willing");
        await QueueAJob();

        using var claimed = await first.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claimed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using var released = await first.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var taken = await second.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
    }

    [Fact]
    public async Task A_revoked_worker_can_be_removed_entirely()
    {
        // Revoking keeps the row for the audit trail, which is right for a worker that was turned
        // off deliberately. It is wrong for an orphan: pairing the same Mac again leaves the old
        // record on the Workers tab for ever with no way to clear it.
        await EnableRemoteWorkers();
        await PairCapableWorker("Orphan");
        var workerId = await WorkerIdNamed("Orphan");

        using var revoked = await Admin().DeleteAsync($"/api/workers/{workerId}");
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);

        using var forgotten = await Admin().PostAsync($"/api/workers/{workerId}/forget", null);
        Assert.Equal(HttpStatusCode.NoContent, forgotten.StatusCode);

        using var listed = await Admin().GetAsync("/api/workers");
        var rows = (await listed.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.DoesNotContain(rows, w => w.GetProperty("id").GetInt32() == workerId);
    }

    [Fact]
    public async Task A_worker_holding_a_job_cannot_be_removed()
    {
        // Removing it would strand the job: the lease it is renewing would vanish underneath it,
        // and the candidate it is about to deliver would have nowhere to land. Revoke first, let
        // the work finish or lapse, then remove.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Busy");
        var workerId = await WorkerIdNamed("Busy");
        await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);

        using var refused = await Admin().PostAsync($"/api/workers/{workerId}/forget", null);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Fact]
    public async Task Removing_a_worker_takes_its_finished_leases_with_it()
    {
        // The lease rows point at the worker, so the row cannot simply be deleted around them.
        // A forgotten worker's history has no subject left to describe, so it goes too.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Historic");
        var workerId = await WorkerIdNamed("Historic");
        var jobId = await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        using var forgotten = await Admin().PostAsync($"/api/workers/{workerId}/forget", null);
        Assert.Equal(HttpStatusCode.NoContent, forgotten.StatusCode);

        // The job it had held is untouched and still queued for someone else.
        var row = await JobRow(jobId);
        Assert.Equal("Queued", row.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Claiming_records_the_worker_command_on_the_job()
    {
        // The queue shows a job's ffmpeg arguments. For a remote job they used to be whatever this
        // server last ran for it, which on the first real remote job meant a stale QSV command
        // from a previous local attempt while the Mac was actually encoding with VideoToolbox.
        await EnableRemoteWorkers();
        var worker = await PairWorkerWithEncoders("Recorder", "hevc_videotoolbox");
        var jobId = await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var media = assignment.GetProperty("sourceMedia");
        Assert.Equal("h264", media.GetProperty("videoCodec").GetString());
        Assert.Equal(1920, media.GetProperty("width").GetInt32());
        Assert.Equal(1080, media.GetProperty("height").GetInt32());
        Assert.Equal(100, media.GetProperty("durationSeconds").GetDouble());
        var arguments = assignment.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();

        var row = await JobRow(jobId);
        Assert.Equal("hevc_videotoolbox", row.GetProperty("videoEncoder").GetString());
        Assert.Equal(string.Join(' ', arguments), row.GetProperty("ffmpegArguments").GetString());
    }

    [Fact]
    public async Task Renewing_reports_where_the_worker_is_and_moves_the_queue_bar()
    {
        // The worker only knows ffmpeg's out_time; the server owns the duration, so the fraction
        // is computed here and shown in two places from one number: the job's own progress and
        // the worker's card.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Reporter");
        var workerId = await WorkerIdNamed("Reporter");
        var jobId = await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var renewed = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/renew", new { stage = "Encoding", encodedSeconds = 50.0 });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);

        using var listed = await Admin().GetAsync("/api/workers");
        var row = (await listed.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Single(w => w.GetProperty("id").GetInt32() == workerId);
        var active = Assert.Single(row.GetProperty("activeJobs").EnumerateArray());
        Assert.Equal(jobId, active.GetProperty("jobId").GetInt32());
        Assert.Equal("film.mkv", active.GetProperty("relativePath").GetString());
        Assert.Equal("Encoding", active.GetProperty("stage").GetString());
        Assert.Equal(0.5, active.GetProperty("progress").GetDouble(), precision: 3);
        Assert.Equal(1, row.GetProperty("heldLeases").GetInt32());
    }

    [Fact]
    public async Task The_queue_row_names_the_worker_and_its_stage()
    {
        // The same lease facts the Workers tab shows, read from the job's side: a row that says
        // "encoding on Mac Studio" rather than a bare "Encoding remotely".
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Rowmaker");
        var jobId = await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        (await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { stage = "Encoding", encodedSeconds = 25.0 }))
            .EnsureSuccessStatusCode();

        var row = await JobRow(jobId);

        Assert.Equal("Leased", row.GetProperty("status").GetString());
        Assert.Equal("Rowmaker", row.GetProperty("workerName").GetString());
        Assert.Equal("Encoding", row.GetProperty("remoteStage").GetString());
        Assert.Equal(0.25, row.GetProperty("progress").GetDouble(), precision: 3);
        Assert.False(row.GetProperty("waitingForWorker").GetBoolean());
    }

    [Fact]
    public async Task A_queued_job_kept_for_a_worker_says_it_is_waiting()
    {
        // The row is judged by the dispatcher's own rule, so "waiting for a worker" is never shown
        // for a job this server would start, and always shown for one it will not.
        await EnableRemoteWorkers();
        var held = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        var free = await QueueAJob(placement: WorkPlacement.Anywhere);

        Assert.True((await JobRow(held)).GetProperty("waitingForWorker").GetBoolean());
        Assert.False((await JobRow(free)).GetProperty("waitingForWorker").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await JobRow(free)).GetProperty("workerName").ValueKind);
    }

    [Fact]
    public async Task A_job_that_prefers_a_worker_waits_only_while_one_is_online()
    {
        // Exercises the liveness lookup against the real database: SQLite cannot compare a
        // DateTimeOffset column, so the comparison must run in memory or the whole queue feed
        // fails the moment remote workers are on.
        await EnableRemoteWorkers();
        // The host is shared across this collection, so workers other tests paired are still
        // online. Draining them is the operator's own way of saying "not you", and it is what
        // the availability rule excludes, so the first assertion starts from nothing available.
        var admin = Admin();
        foreach (var row in (await (await admin.GetAsync("/api/workers")).Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray())
        {
            if (row.GetProperty("revokedAt").ValueKind == JsonValueKind.Null)
            {
                (await admin.PostAsync($"/api/workers/{row.GetProperty("id").GetInt32()}/drain", null)).EnsureSuccessStatusCode();
            }
        }

        var jobId = await QueueAJob(placement: WorkPlacement.PreferWorker);
        Assert.False((await JobRow(jobId)).GetProperty("waitingForWorker").GetBoolean());

        // Pairing checks the worker in, so from here one is online and could take the job.
        await PairCapableWorker("Preferred");
        Assert.True((await JobRow(jobId)).GetProperty("waitingForWorker").GetBoolean());
    }

    private async Task<JsonElement> WorkerRow(int workerId)
    {
        using var listed = await Admin().GetAsync("/api/workers");
        listed.EnsureSuccessStatusCode();
        return (await listed.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Single(w => w.GetProperty("id").GetInt32() == workerId);
    }

    private async Task<JsonElement> JobRow(int jobId)
    {
        using var listed = await Admin().GetAsync("/api/jobs");
        listed.EnsureSuccessStatusCode();
        return (await listed.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Single(job => job.GetProperty("id").GetInt32() == jobId);
    }

    private const string LibvmafLog = """
        {
          "frames": [ { "frameNum": 0, "metrics": { "vmaf": 96.0 } }, { "frameNum": 1, "metrics": { "vmaf": 94.0 } } ],
          "pooled_metrics": { "vmaf": { "min": 94.0, "max": 96.0, "mean": 95.0, "harmonic_mean": 94.9 } }
        }
        """;

    [Fact]
    public async Task An_assignment_carries_the_servers_own_measurement_command()
    {
        // The worker is told what to measure the way it is told what to encode: the server's own
        // command, with placeholders where this machine's paths would be. Nothing about windows,
        // models or thresholds is left for the worker to derive.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        await QueueAJob(profile: RuleProfile.ConservativeHevc, qualityGate: true);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var quality = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("quality");

        Assert.True(quality.GetProperty("measure").GetBoolean());
        Assert.Equal("Full file", quality.GetProperty("sampling").GetString());
        var command = Assert.Single(quality.GetProperty("commands").EnumerateArray()).EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Contains("{{distorted}}", command);
        Assert.Contains("{{reference}}", command);
        Assert.Contains(command, arg => arg.Contains("log_path={{log}}") && arg.Contains("model='version=vmaf_v1.0.16_3d0h"));
        Assert.Equal("-", command[^1]);
    }

    [Theory]
    [InlineData("hevc_videotoolbox", "videotoolbox")]
    [InlineData("hevc_qsv", "qsv")]
    [InlineData("hevc_vaapi", "vaapi")]
    [InlineData("hevc_nvenc", "cuda")]
    public async Task A_worker_that_proved_its_decoder_is_told_to_decode_in_hardware(string encoder, string decoder)
    {
        // The decoder is used only where it was proved by a real decode, and only with the
        // encoder family it belongs to; the lease records it so a corrupt result can be retried
        // in software rather than failed.
        await EnableRemoteWorkers();
        var worker = await PairWorker("Proved decoder", 1, [encoder], [decoder]);
        var jobId = await QueueAJob(videoEncoder: null);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();

        var hwaccel = arguments.IndexOf("-hwaccel");
        Assert.True(hwaccel >= 0, string.Join(" ", arguments));
        Assert.Equal(decoder, arguments[hwaccel + 1]);
        Assert.Equal(encoder, arguments[arguments.IndexOf("-c:v:0") + 1]);

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var lease = await db.JobLeases.SingleAsync(l => l.JobId == jobId && l.State == Optimisarr.Core.Workers.LeaseState.Held);
        Assert.Equal(decoder, lease.HardwareDecoder);
    }

    [Fact]
    public async Task A_ten_bit_source_reaches_the_worker_as_a_ten_bit_upload_command()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Ten bit VAAPI", 1, ["hevc_vaapi"], []);
        var jobId = await QueueAJob(videoEncoder: null, fileName: "ten-bit.mkv");
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            job.MediaFile!.PixelFormat = "yuv420p10le";
            await db.SaveChangesAsync();
        }
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        claim.EnsureSuccessStatusCode();
        var args = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("arguments")
            .EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Contains("format=p010le,hwupload", args[args.IndexOf("-filter:v:0") + 1]);
    }

    [Theory]
    [InlineData("ffv1", "yuv420p")]
    [InlineData("h264", "yuv420p10le")]
    [InlineData("h264", "yuv444p")]
    public async Task GPU_surface_decode_is_not_assumed_for_an_unproved_source_format(string codec, string pixelFormat)
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Intel", 1, ["hevc_qsv"], ["qsv"]);
        var jobId = await QueueAJob(videoEncoder: null);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            job.MediaFile!.VideoCodec = codec;
            job.MediaFile.PixelFormat = pixelFormat;
            await db.SaveChangesAsync();
        }
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.DoesNotContain("-hwaccel", arguments);
    }

    [Fact]
    public async Task A_worker_without_a_proved_decoder_decodes_in_software()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Apple", 1, ["hevc_videotoolbox"], []);
        await QueueAJob(videoEncoder: null);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();

        Assert.DoesNotContain("-hwaccel", arguments);
    }

    [Theory]
    [InlineData(1, "0.2.16", false)]
    [InlineData(2, "99.0.0", false)]
    [InlineData(3, "0.2.16", true)]
    [InlineData(3, null, true)]
    public async Task Windows_GPU_commands_follow_the_negotiated_contract_not_the_release_version(int protocol, string? version, bool hardware)
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Windows", 1, ["hevc_nvenc"], ["cuda"],
            operatingSystem: "windows", sidecarVersion: version, protocolMaximum: protocol);
        await QueueAJob(videoEncoder: null, targetContainer: "mkv");
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();
        Assert.Equal(hardware, arguments.Contains("-hwaccel_output_format"));
    }

    [Fact]
    public async Task A_job_whose_hardware_decode_came_back_corrupt_is_decoded_in_software_next_time()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Apple", 1, ["hevc_videotoolbox"], ["videotoolbox"]);
        var jobId = await QueueAJob(videoEncoder: null);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.PreferSoftwareDecode = true;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var arguments = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToList();

        Assert.DoesNotContain("-hwaccel", arguments);
    }

    [Fact]
    public async Task A_job_intel_qsv_stopped_on_is_given_to_a_worker_with_another_encoder()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("Intel", 1, ["hevc_qsv", "hevc_vaapi", "libx265"], ["qsv", "vaapi"]);
        var jobId = await QueueAJob(videoEncoder: null);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.AvoidIntelQsv = true;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("hevc_vaapi", assignment.GetProperty("videoEncoder").GetString());
        Assert.DoesNotContain(assignment.GetProperty("arguments").EnumerateArray(), a => a.GetString()!.Contains("qsv", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_worker_with_only_intel_qsv_is_not_offered_a_job_qsv_stopped_on()
    {
        await EnableRemoteWorkers();
        var worker = await PairWorker("QsvOnly", 1, ["hevc_qsv"], ["qsv"]);
        var jobId = await QueueAJob(videoEncoder: null);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.AvoidIntelQsv = true;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_job_without_a_quality_gate_asks_the_worker_to_measure_nothing()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var quality = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("quality");

        Assert.False(quality.GetProperty("measure").GetBoolean());
        Assert.Empty(quality.GetProperty("commands").EnumerateArray());
    }

    [Fact]
    public async Task Returned_libvmaf_logs_are_parsed_here_and_bound_to_both_hashes()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        var jobId = await QueueAJob(qualityGate: true);
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        var sourceHash = await SourceHashOf(jobId, worker, leaseId);

        using var reported = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality", new
        {
            sourceSha256 = sourceHash,
            candidateSha256 = "cafe",
            logs = new[] { LibvmafLog },
        });

        Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
        var pooled = await reported.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(94.9, pooled.GetProperty("vmafHarmonicMean").GetDouble(), precision: 3);
        Assert.Equal(2, pooled.GetProperty("frameCount").GetInt32());

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var lease = await db.JobLeases.SingleAsync(l => l.Id == Guid.Parse(leaseId));
        Assert.Equal("cafe", lease.QualityCandidateSha256);
        Assert.Equal(sourceHash, lease.QualitySourceSha256);
        Assert.Contains("94.9", lease.QualityScoresJson);
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Null(job.ProcessLog);
    }

    [Fact]
    public async Task Evidence_with_the_wrong_number_of_logs_or_an_unreadable_log_is_refused()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        var jobId = await QueueAJob(qualityGate: true);
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        var sourceHash = await SourceHashOf(jobId, worker, leaseId);

        using var tooMany = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality", new
        {
            sourceSha256 = sourceHash, candidateSha256 = "cafe", logs = new[] { LibvmafLog, LibvmafLog },
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

        using var garbage = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality", new
        {
            sourceSha256 = sourceHash, candidateSha256 = "cafe", logs = new[] { "not json" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);
    }

    [Fact]
    public async Task Evidence_measured_against_another_source_is_refused_and_written_on_the_card()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        var workerId = await WorkerIdNamed("Measurer");
        var jobId = await QueueAJob(qualityGate: true);
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;
        await SourceHashOf(jobId, worker, leaseId);

        using var refused = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality", new
        {
            sourceSha256 = "0000", candidateSha256 = "cafe", logs = new[] { LibvmafLog },
        });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using var listed = await Admin().GetAsync("/api/workers");
        var row = (await listed.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Single(w => w.GetProperty("id").GetInt32() == workerId);
        Assert.Contains("different source", row.GetProperty("lastProblem").GetString());
    }

    [Fact]
    public async Task Evidence_cannot_be_reported_for_a_lease_that_asked_for_none()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Measurer");
        await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var refused = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality", new
        {
            sourceSha256 = "0000", candidateSha256 = "cafe", logs = new[] { LibvmafLog },
        });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    /// <summary>Fetching the source is what stamps the job's source hash; returns it.</summary>
    private async Task<string> SourceHashOf(int jobId, HttpClient worker, string leaseId)
    {
        using var source = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        source.EnsureSuccessStatusCode();
        return source.Headers.GetValues("X-Optimisarr-Source-Sha256").Single();
    }

    [Fact]
    public async Task Renewing_with_an_unknown_stage_is_refused()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var renewed = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/renew", new { stage = "Teleporting" });

        Assert.Equal(HttpStatusCode.BadRequest, renewed.StatusCode);
    }

    [Fact]
    public async Task Renewing_without_a_body_still_extends_the_claim()
    {
        // An older sidecar renews with nothing but the lease id, and must keep working.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        using var renewed = await worker.PostAsync($"/api/workers/leases/{leaseId}/renew", null);

        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task A_lapsed_lease_is_written_on_the_workers_card()
    {
        // The worker that went quiet never hears its lease lapsed; the operator does, on the
        // worker's own card, when the next claim from anyone reclaims it.
        await EnableRemoteWorkers();
        var quiet = await PairCapableWorker("Quiet");
        var quietId = await WorkerIdNamed("Quiet");
        var jobId = await QueueAJob();
        using var claim = await quiet.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.SingleAsync(l => l.JobId == jobId && l.State == Optimisarr.Core.Workers.LeaseState.Held);
            lease.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var other = await PairCapableWorker("Other");
        using var reclaim = await other.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, reclaim.StatusCode);

        using var listed = await Admin().GetAsync("/api/workers");
        var row = (await listed.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Single(w => w.GetProperty("id").GetInt32() == quietId);
        Assert.Contains("went back to the queue", row.GetProperty("lastProblem").GetString());
        Assert.Contains("film.mkv", row.GetProperty("lastProblem").GetString());
        Assert.Empty(row.GetProperty("activeJobs").EnumerateArray());
    }

    [Fact]
    public async Task A_revoked_worker_cannot_be_resumed()
    {
        await EnableRemoteWorkers();
        await PairCapableWorker("Gone");
        var workerId = await WorkerIdNamed("Gone");
        var admin = Admin();
        (await admin.DeleteAsync($"/api/workers/{workerId}")).EnsureSuccessStatusCode();

        using var resumed = await admin.DeleteAsync($"/api/workers/{workerId}/drain");

        Assert.Equal(HttpStatusCode.Conflict, resumed.StatusCode);
    }

    private async Task<JobStatus> StatusOf(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        return (await db.Jobs.FindAsync(jobId))!.Status;
    }

    [Fact]
    public async Task A_job_enqueued_the_way_the_application_enqueues_one_is_offered_with_an_executable_command()
    {
        // The application never sets VideoEncoder on a queued job; that column records what ran.
        // The encoder is resolved here, for this worker, from what it proved — and the assignment
        // carries the exact command this machine would have run, with the worker's paths as tokens.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        var jobId = await QueueAJob(videoEncoder: null);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(jobId, assignment.GetProperty("jobId").GetInt32());
        Assert.Equal("libx265", assignment.GetProperty("videoEncoder").GetString());

        var arguments = assignment.GetProperty("arguments").EnumerateArray()
            .Select(element => element.GetString()!).ToList();
        Assert.Equal("{{input}}", arguments[arguments.IndexOf("-i") + 1]);
        // ConservativeHevc targets MP4, and the extension is part of the contract: it decides the
        // muxer and the subtitle codec, so it travels with the placeholder rather than being guessed.
        Assert.Equal("{{output}}.mp4", arguments[^1]);
        Assert.Equal("mp4", assignment.GetProperty("outputExtension").GetString());
        Assert.Equal("libx265", arguments[arguments.IndexOf("-c:v:0") + 1]);
        Assert.Contains("-crf", arguments);
        // No path on this machine reaches a worker, and no thread limit either — that is ours.
        Assert.DoesNotContain(arguments, argument => argument.StartsWith('/'));
        Assert.DoesNotContain("-threads", arguments);
        Assert.False(assignment.TryGetProperty("sourcePath", out _));

        var quality = assignment.GetProperty("quality");
        Assert.Equal("vmaf_v1.0.16_3d0h", quality.GetProperty("model").GetString());
        Assert.True(quality.GetProperty("minimumHarmonicMean").GetDouble() > 0);
    }

    [Fact]
    public async Task A_job_whose_quality_search_cannot_be_planned_stays_on_this_server()
    {
        // The fallback. A search picks its quality by measuring candidates against VMAF, so a
        // library that judges nothing has no search to express: the job is not offered at all, and
        // the local search — which this replaced — still runs it here. The opposite case is the
        // test below, which differs from this one only in turning the gate on.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob(videoEncoder: null, strategy: VideoQualityStrategy.AdaptiveVmaf);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_job_from_an_adaptive_library_is_offered_with_a_search_to_run()
    {
        // This job used to stay on the server, because the search ran here and a quality proven on
        // one encoder means nothing on another. That reasoning is why the search now travels with
        // the job rather than why the job stays: the worker measures the candidates this machine
        // chooses, on the encoder that will do the real encode.
        //
        // This was skipped as needing a real source to probe. It did not: the dispatcher asked the
        // container for the concrete probe rather than the interface the fixture substitutes, so
        // the one half of the feature that could not be proven was the half that mattered.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        // With the gate on: a search measures candidates against VMAF, so a library that judges
        // nothing has no search to plan.
        await QueueAJob(
            videoEncoder: null, strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();

        var search = assignment.GetProperty("search");
        Assert.NotEqual(JsonValueKind.Null, search.ValueKind);
        // A sample encode per measurement window, and a libvmaf command for each.
        var samples = search.GetProperty("sampleCommands").EnumerateArray().ToList();
        Assert.NotEmpty(samples);
        Assert.Equal(
            samples.Count,
            search.GetProperty("measurement").GetProperty("commands").GetArrayLength());

        // Nothing in them names a path on this machine.
        foreach (var command in samples)
        {
            var arguments = command.EnumerateArray().Select(element => element.GetString()!).ToList();
            Assert.Contains("{{input}}", arguments);
            Assert.DoesNotContain(arguments, argument => argument.StartsWith('/'));
        }
    }

    [Fact]
    public async Task Worker_samples_fail_a_predicted_oversize_job_without_running_the_full_encode()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Size reviewer");
        var jobId = await QueueAJob(
            strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile)
                .SingleAsync(j => j.Id == jobId);
            job.MediaFile!.SizeBytes = 1_000_000_000;
            job.MediaFile.DurationSeconds = 300;
            var library = await db.Libraries.SingleAsync(l => l.Id == job.LibraryId);
            library.MinVmafHarmonicMean = 90;
            library.MinVmafMin = 90;
            library.MinVmafCatastrophicMin = 90;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;
        var search = assignment.GetProperty("search");
        var windows = search.GetProperty("measurement").GetProperty("commands").GetArrayLength();
        Assert.Equal(3, windows);
        var quality = search.GetProperty("quality").GetInt32();
        var logs = Enumerable.Repeat(LibvmafLog, windows).ToArray();

        HttpResponseMessage? last = null;
        for (var probe = 0; probe < 4; probe++)
        {
            last?.Dispose();
            last = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
            {
                quality,
                encodedBytes = 600_000_000L,
                logs
            });
            if (last.StatusCode == HttpStatusCode.Conflict) break;
            Assert.Equal(HttpStatusCode.OK, last.StatusCode);
            var direction = await last.Content.ReadFromJsonAsync<JsonElement>();
            quality = direction.GetProperty("nextStep").GetProperty("quality").GetInt32();
        }
        Assert.NotNull(last);
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        Assert.Contains("worker.search.predictedSize", await last.Content.ReadAsStringAsync());
        last.Dispose();

        using var check = _api.Services.CreateScope();
        var result = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var held = await result.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, held.Status);
        Assert.Equal(FailureCategory.SizeSaving, held.FailureCategory);
        Assert.NotNull(held.FinishedAt);
        Assert.Contains("prediction", held.ErrorMessage);
        Assert.Null(held.VerificationPassed);
        Assert.Null(held.WorkOutputPath);
        Assert.NotNull(held.ErrorMessage);
        Assert.Equal(Optimisarr.Core.Workers.LeaseState.Released,
            (await result.JobLeases.SingleAsync(l => l.Id == Guid.Parse(leaseId))).State);
    }

    private async Task<(HttpClient Worker, int JobId, string LeaseId, int Quality, int Windows)> ClaimASizeGatedSearch(
        string workerName, double minimumVmaf, int qualityRetryCount = 0)
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker(workerName);
        var jobId = await QueueAJob(strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            job.MediaFile!.SizeBytes = 1_000_000_000;
            job.MediaFile.DurationSeconds = 300;
            var library = await db.Libraries.SingleAsync(l => l.Id == job.LibraryId);
            library.MinVmafHarmonicMean = minimumVmaf;
            library.MinVmafMin = 90;
            library.MinVmafCatastrophicMin = 90;
            job.QualityRetryCount = qualityRetryCount;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var search = assignment.GetProperty("search");
        return (worker, jobId, assignment.GetProperty("leaseId").GetString()!,
            search.GetProperty("quality").GetInt32(),
            search.GetProperty("measurement").GetProperty("commands").GetArrayLength());
    }

    [Fact]
    public async Task Existing_size_reviews_become_failures_once_and_local_cancellation_is_preserved()
    {
        var jobId = await QueueAJob();
        var dispatcher = _api.Services.GetRequiredService<Optimisarr.Api.Queue.QueueDispatcher>();
        string path;
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            path = job.MediaFile!.Path;
            job.Status = JobStatus.AwaitingSizeReview;
            job.ErrorMessage = "Samples project a file at 130%. The full encode is held until you choose to run it.";
            await db.SaveChangesAsync();
        }
        await dispatcher.FailLegacySizeReviewsAsync(CancellationToken.None);
        await dispatcher.FailLegacySizeReviewsAsync(CancellationToken.None);
        using (var check = _api.Services.CreateScope())
        {
            var db = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var failed = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Failed, failed.Status);
            Assert.Equal(1, failed.MediaFile!.FailureCount);
            Assert.Contains("prediction", failed.ErrorMessage);
            Assert.DoesNotContain("held until", failed.ErrorMessage);
            Assert.Null(failed.WorkOutputPath);
            Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(path));
            failed.Status = JobStatus.Cancelled;
            await db.SaveChangesAsync();
        }
        await dispatcher.RejectPredictedSizeAsync(jobId, 22, "libx265", new(true, 1300, 30, 1.3, null, "predicted"), CancellationToken.None);
        using var last = _api.Services.CreateScope();
        Assert.Equal(JobStatus.Cancelled, (await last.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.SingleAsync(j => j.Id == jobId)).Status);
    }

    [Fact]
    public async Task A_stale_size_prediction_cannot_fail_a_cancelled_and_reassigned_attempt()
    {
        var (worker, jobId, leaseId, quality, _) = await ClaimASizeGatedSearch("Stale forecast", 97);
        using var staleScope = _api.Services.CreateScope();
        var stale = staleScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var lease = await stale.JobLeases.Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
        using var cancel = await Admin().PostAsync($"/api/jobs/{jobId}/cancel", null);
        cancel.EnsureSuccessStatusCode();
        using var retry = await Admin().PostAsync($"/api/jobs/{jobId}/retry", null);
        retry.EnsureSuccessStatusCode();
        var nextWorker = await PairCapableWorker("New attempt worker");
        using var claim = await nextWorker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var nextLease = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
        Assert.False(await Optimisarr.Api.Queue.SizePredictionFailure.RejectWorkerAsync(stale, lease,
            lease.WorkerId, quality, "Size saving prediction: stale estimate", "[]", CancellationToken.None));
        using var check = _api.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Leased, job.Status);
        Assert.Null(job.ErrorMessage);
        Assert.Equal(0, job.MediaFile!.FailureCount);
        Assert.Equal(LeaseState.Held, (await db.JobLeases.SingleAsync(l => l.Id == nextLease)).State);
    }

    [Fact]
    public async Task A_search_whose_file_a_media_manager_replaced_is_refused_not_an_error()
    {
        var (worker, jobId, leaseId, quality, windows) = await ClaimASizeGatedSearch("Replaced mid-search", 97);
        var source = await SourcePathOf(jobId);
        File.Delete(source);
        await File.WriteAllBytesAsync(Path.Combine(Path.GetDirectoryName(source)!, "film 1080p.mkv"), SourceBytes);

        using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
        {
            quality,
            encodedBytes = 30_000_000L,
            logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
        });

        Assert.Equal(HttpStatusCode.Conflict, report.StatusCode);
    }

    [Fact]
    public async Task A_worker_sample_that_misses_vmaf_and_cannot_fit_ends_the_search_at_once()
    {
        // The fixed source spent 100 MB per window on its picture. These samples are 100%, 110%
        // and 120% of it while missing a 97 target, so any quality that passes would be larger.
        var (worker, jobId, leaseId, quality, windows) = await ClaimASizeGatedSearch("Early stopper", 97);
        Assert.Equal(3, windows);

        using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
        {
            quality,
            encodedBytes = 330_000_000L,
            windowEncodedBytes = new[] { 100_000_000L, 110_000_000L, 120_000_000L },
            logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
        });

        Assert.Equal(HttpStatusCode.Conflict, report.StatusCode);
        Assert.Contains("worker.search.predictedSize", await report.Content.ReadAsStringAsync());
        using var check = _api.Services.CreateScope();
        var held = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
            .Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, held.Status);
        Assert.Equal(FailureCategory.SizeSaving, held.FailureCategory);
        Assert.NotNull(held.FinishedAt);
        Assert.Contains("prediction", held.ErrorMessage);
        Assert.Null(held.VerificationPassed);
        Assert.Null(held.WorkOutputPath);
        Assert.Contains("missed the VMAF target", held.ErrorMessage);
        Assert.Contains("100%, 110%, 120% across the 3 samples", held.ErrorMessage);
    }

    [Fact]
    public async Task Predicted_size_failure_is_terminal_and_an_explicit_retry_can_use_the_same_worker()
    {
        var (worker, jobId, leaseId, quality, windows) = await ClaimASizeGatedSearch("Retry worker", 97);
        using var failed = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
        {
            quality, encodedBytes = 330_000_000L, logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
        });
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        using var empty = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        using var retry = await Admin().PostAsync($"/api/jobs/{jobId}/retry", null);
        retry.EnsureSuccessStatusCode();
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal(jobId, (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt32());
    }

    [Fact]
    public async Task A_quality_selected_on_another_encoder_is_searched_again_on_this_worker()
    {
        // A recovered or higher-quality retry can be claimed by a machine with a different
        // encoder. The recorded value is on the other encoder's scale, so it must not be reused.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Different encoder");
        var jobId = await QueueAJob(strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);
        await RecordAdaptiveQuality(jobId, 20, "hevc_videotoolbox", qualityRetryCount: 1);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Object, assignment.GetProperty("search").ValueKind);
    }

    [Fact]
    public async Task A_quality_selected_on_the_same_encoder_is_reused_one_retry_step_higher()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Same encoder");
        var jobId = await QueueAJob(strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);
        await RecordAdaptiveQuality(jobId, 20, "libx265", qualityRetryCount: 1);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, assignment.GetProperty("search").ValueKind);
        var arguments = assignment.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal("17", arguments[arguments.IndexOf("-crf") + 1]);
    }

    [Fact]
    public async Task A_completed_worker_search_records_the_encoder_that_selected_the_quality()
    {
        var (worker, jobId, leaseId, quality, windows) = await ClaimASizeGatedSearch("Recorder", 90);

        for (var step = 0; step < 8; step++)
        {
            using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
            {
                quality,
                encodedBytes = 240_000_000L,
                windowEncodedBytes = new[] { 80_000_000L, 80_000_000L, 80_000_000L },
                logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
            });
            Assert.Equal(HttpStatusCode.OK, report.StatusCode);
            var direction = await report.Content.ReadFromJsonAsync<JsonElement>();
            if (direction.GetProperty("nextStep").ValueKind == JsonValueKind.Null) break;
            quality = direction.GetProperty("nextStep").GetProperty("quality").GetInt32();
        }

        using var scope = _api.Services.CreateScope();
        var job = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.SingleAsync(j => j.Id == jobId);
        Assert.NotNull(job.AdaptiveVideoQuality);
        Assert.Equal("libx265", job.AdaptiveVideoQualityEncoder);
    }

    private async Task RecordAdaptiveQuality(int jobId, int quality, string encoder, int qualityRetryCount)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        job.RecordAdaptiveVideoQuality(quality, encoder);
        job.QualityRetryCount = qualityRetryCount;
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(23)]
    [InlineData(20)]
    public void A_size_rejection_records_its_quality_with_the_encoder_and_retry_that_rejected_it(int rejected)
    {
        // Even when the number matches the stored one, a different encoder and retry produced it.
        var job = new Job();
        job.RecordAdaptiveVideoQuality(20, "hevc_videotoolbox");
        job.QualityRetryCount = 1;
        Optimisarr.Api.Queue.SizePredictionFailure.Apply(job, rejected, "Size saving prediction: too large.", DateTimeOffset.UtcNow, rejectedOn: "hevc_qsv");
        Assert.Equal((rejected, "hevc_qsv", 1), (job.AdaptiveVideoQuality!.Value, job.AdaptiveVideoQualityEncoder, job.AdaptiveVideoQualityRetry!.Value));
    }

    [Fact]
    public void Converting_an_older_held_review_keeps_its_recorded_provenance()
    {
        var job = new Job();
        job.RecordAdaptiveVideoQuality(20, "hevc_videotoolbox");
        job.QualityRetryCount = 1;
        Optimisarr.Api.Queue.SizePredictionFailure.Apply(job, job.AdaptiveVideoQuality, "held", DateTimeOffset.UtcNow);
        Assert.Equal((20, "hevc_videotoolbox", 0), (job.AdaptiveVideoQuality!.Value, job.AdaptiveVideoQualityEncoder, job.AdaptiveVideoQualityRetry!.Value));
    }

    [Fact]
    public async Task A_local_size_rejection_records_the_encoder_whose_samples_rejected_it()
    {
        var jobId = await QueueAJob();
        var dispatcher = _api.Services.GetRequiredService<Optimisarr.Api.Queue.QueueDispatcher>();
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.Status = JobStatus.Probing;
            job.VideoEncoder = null;
            await db.SaveChangesAsync();
        }

        await dispatcher.RejectPredictedSizeAsync(jobId, 22, "hevc_qsv", new(true, 1300, 30, 1.3, null, "predicted"), CancellationToken.None);

        using var check = _api.Services.CreateScope();
        var rejected = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, rejected.Status);
        Assert.Equal((22, "hevc_qsv"), (rejected.AdaptiveVideoQuality!.Value, rejected.AdaptiveVideoQualityEncoder));
    }

    [Fact]
    public async Task A_worker_search_during_a_retry_encodes_at_the_quality_it_selected()
    {
        // A retry claimed by another encoder searches again. The quality those samples selected is
        // the one size preflight checked, so the full encode must use it, not one step beyond it.
        var (worker, jobId, leaseId, quality, windows) = await ClaimASizeGatedSearch("Retry search", 90, qualityRetryCount: 1);
        JsonElement direction = default;
        for (var step = 0; step < 8; step++)
        {
            using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
            {
                quality,
                encodedBytes = 240_000_000L,
                windowEncodedBytes = new[] { 80_000_000L, 80_000_000L, 80_000_000L },
                logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
            });
            Assert.Equal(HttpStatusCode.OK, report.StatusCode);
            direction = await report.Content.ReadFromJsonAsync<JsonElement>();
            if (direction.GetProperty("nextStep").ValueKind == JsonValueKind.Null) break;
            quality = direction.GetProperty("nextStep").GetProperty("quality").GetInt32();
        }

        var selected = direction.GetProperty("selectedQuality").GetInt32();
        var arguments = direction.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Equal(selected.ToString(System.Globalization.CultureInfo.InvariantCulture), arguments[arguments.IndexOf("-crf") + 1]);
        using var scope = _api.Services.CreateScope();
        var job = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal((selected, 1), (job.AdaptiveVideoQuality!.Value, job.AdaptiveVideoQualityRetry!.Value));
    }

    [Fact]
    public async Task A_worker_sample_that_fits_keeps_the_search_going()
    {
        var (worker, _, leaseId, quality, windows) = await ClaimASizeGatedSearch("Fitter", 90);

        using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
        {
            quality,
            encodedBytes = 240_000_000L,
            windowEncodedBytes = new[] { 80_000_000L, 80_000_000L, 80_000_000L },
            logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
        });

        Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        var direction = await report.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Object, direction.GetProperty("nextStep").ValueKind);
    }

    [Fact]
    public async Task A_per_window_split_that_does_not_add_up_is_refused()
    {
        var (worker, _, leaseId, quality, windows) = await ClaimASizeGatedSearch("Miscounter", 90);

        using var report = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/quality-probe", new
        {
            quality,
            encodedBytes = 240_000_000L,
            windowEncodedBytes = new[] { 80_000_000L, 80_000_000L },
            logs = Enumerable.Repeat(LibvmafLog, windows).ToArray()
        });

        Assert.Equal(HttpStatusCode.BadRequest, report.StatusCode);
        Assert.Contains("worker.search.reportInvalid", await report.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_search_measurement_is_the_same_shape_as_the_quality_gate_it_answers_to()
    {
        // The defect this pins: the search's measurement went out as the planner's own contract,
        // which carries five fields, while the assignment's quality gate carries eight. A sidecar
        // holding one type for "how to measure quality" therefore met two shapes. The macOS
        // decoder required the three that were missing, gave up, and left `search` silently null —
        // so every searched job was encoded at the library's baseline and no probe was ever
        // reported, with green tests and a lease that recorded the search as asked for.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob(
            videoEncoder: null, strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();

        var gate = Fields(assignment.GetProperty("quality"));
        var measurement = Fields(assignment.GetProperty("search").GetProperty("measurement"));
        Assert.Equal(gate, measurement);

        // And the three the planner's contract does not carry are really there, with the values a
        // measurement needs rather than a deserialiser's defaults.
        var search = assignment.GetProperty("search").GetProperty("measurement");
        Assert.True(search.GetProperty("measure").GetBoolean());
        Assert.True(search.GetProperty("frameSubsample").GetInt32() > 0);
        Assert.Equal(JsonValueKind.False, search.GetProperty("clipVmaf").ValueKind);
    }

    [Fact]
    public async Task A_source_whose_picture_stops_short_is_failed_before_a_worker_is_sent_it()
    {
        // Verification rejects every encode of such a source, so offering it would have a worker
        // download it and spend the whole encode first. The job fails with the gate named, and the
        // worker is offered the next job instead.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Preflighted");
        var shortJob = await QueueAJob(fileName: AdminTokenAuthEndpointTests.TokenedApi.ShortPictureFileName);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        using var scope = _api.Services.CreateScope();
        var job = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
            .Jobs.SingleAsync(j => j.Id == shortJob);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("Source video timeline", job.ErrorMessage);
        Assert.Equal(Optimisarr.Core.Queue.FailureCategory.Verification,
            Optimisarr.Core.Queue.FailureClassifier.Classify(job.ErrorMessage));
    }

    [Fact]
    public async Task A_workers_samples_are_measured_on_the_sources_frame_grid()
    {
        // The job's stored frame rate is empty on this path, and the sample planner used nothing
        // else, so every worker sample went out with no cadence on either side. libvmaf then paired
        // a third of the frames with their predecessors against millisecond-timed sources: clean
        // samples on VideoToolbox, NVENC and libx265 all scored zeros on every cut.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Grid");
        await QueueAJob(videoEncoder: null, strategy: VideoQualityStrategy.AdaptiveVmaf, qualityGate: true);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var commands = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("search").GetProperty("measurement").GetProperty("commands");

        Assert.NotEqual(0, commands.GetArrayLength());
        foreach (var command in commands.EnumerateArray())
        {
            var graph = command.EnumerateArray().Select(a => a.GetString()!).Single(a => a.Contains("libvmaf"));
            foreach (var branch in graph.Split(';').Take(2))
            {
                Assert.Contains("fps=fps=23.976", branch);
            }
        }
    }

    private static IReadOnlyList<string> Fields(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task A_library_kept_on_this_server_is_never_offered_to_a_worker()
    {
        // The operator said this library's encodes stay here — perhaps this machine's encoder is
        // the one they trust for it, perhaps the files are slow to send. A capable worker asking
        // for work gets the next job that is allowed to travel, or nothing.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob(placement: WorkPlacement.LocalOnly);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_worker_only_job_is_offered_like_any_other()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        var jobId = await QueueAJob(placement: WorkPlacement.WorkerOnly);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));
    }

    [Fact]
    public async Task A_remux_only_job_is_not_offered_to_a_remote_worker()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        await QueueAJob(videoEncoder: null, profile: RuleProfile.RemuxCleanup);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }

    [Fact]
    public async Task A_worker_that_proves_a_hardware_encoder_is_handed_a_command_for_it()
    {
        // A Mac proving VideoToolbox gets VideoToolbox's own quality control, not a CRF it would
        // reject — the same builder that serves local hardware encoders resolved it for the worker.
        await EnableRemoteWorkers();
        var worker = await PairWorkerWithEncoders("MacMini", "libx265", "hevc_videotoolbox");
        await QueueAJob(videoEncoder: null);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("hevc_videotoolbox", assignment.GetProperty("videoEncoder").GetString());
        var arguments = assignment.GetProperty("arguments").EnumerateArray()
            .Select(element => element.GetString()!).ToList();
        Assert.Contains("-q:v", arguments);
        Assert.DoesNotContain("-crf", arguments);
    }

    [Fact]
    public async Task A_claimed_job_stops_being_queued_so_this_machine_cannot_run_it_too()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Claimer");
        var jobId = await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(jobId, assignment.GetProperty("jobId").GetInt32());
        // The whole point: the local dispatcher selects on Queued, so leaving that status is what
        // stops two encoders working the same original.
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));
    }

    [Fact]
    public async Task A_second_worker_is_not_offered_a_job_someone_already_holds()
    {
        await EnableRemoteWorkers();
        var first = await PairCapableWorker("First");
        var second = await PairCapableWorker("Second");
        await QueueAJob();

        using var firstClaim = await first.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, firstClaim.StatusCode);

        using var secondClaim = await second.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, secondClaim.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Temporary_capacity_returns_keep_the_pause_without_becoming_permanent_refusal_opinions(bool capacity)
    {
        await EnableRemoteWorkers();
        var jobId = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        var route = capacity ? "capacity-unavailable" : "release";
        for (var index = 0; index < 3; index++)
        {
            using var worker = await PairCapableWorker($"Return policy {capacity} {index} {Guid.NewGuid():N}");
            using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
            var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
            using var returned = await worker.PostAsync($"/api/workers/leases/{leaseId}/{route}", null);
            Assert.Equal(HttpStatusCode.NoContent, returned.StatusCode);
            using var immediate = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, immediate.StatusCode);
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.SingleAsync(l => l.Id == leaseId);
            Assert.Equal(capacity ? "CapacityUnavailable" : null, lease.EndReason?.ToString());
        }
        using var next = await PairCapableWorker($"After three returns {capacity} {Guid.NewGuid():N}");
        using var offered = await next.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(capacity ? HttpStatusCode.OK : HttpStatusCode.NoContent, offered.StatusCode);
        using var finalScope = _api.Services.CreateScope();
        var context = finalScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await context.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        Assert.Equal(0, job.MediaFile!.FailureCount);
        Assert.False(await context.Exclusions.AnyAsync(e => e.Path == job.MediaFile.Path));
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(job.MediaFile.Path));
    }

    [Fact]
    public async Task Worker_interruptions_allow_immediate_recovery_without_becoming_permanent_media_refusals()
    {
        await EnableRemoteWorkers();
        var jobId = await QueueAJob(placement: WorkPlacement.WorkerOnly);
        var route = "interrupted";
        for (var index = 0; index < 3; index++)
        {
            using var worker = await PairCapableWorker($"Return policy interrupted {index} {Guid.NewGuid():N}");
            using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
            var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
            using var returned = await worker.PostAsync($"/api/workers/leases/{leaseId}/{route}", null);
            Assert.Equal(HttpStatusCode.NoContent, returned.StatusCode);
            using var immediate = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.OK, immediate.StatusCode);
            var resumedLeaseId = (await immediate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
            using var resumedReturn = await worker.PostAsync($"/api/workers/leases/{resumedLeaseId}/{route}", null);
            Assert.Equal(HttpStatusCode.NoContent, resumedReturn.StatusCode);
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.SingleAsync(l => l.Id == leaseId);
            Assert.Equal("WorkerInterrupted", lease.EndReason?.ToString());
        }
        using var next = await PairCapableWorker($"After three returns interrupted {Guid.NewGuid():N}");
        using var offered = await next.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, offered.StatusCode);
        using var finalScope = _api.Services.CreateScope();
        var context = finalScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await context.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        Assert.Equal(0, job.MediaFile!.FailureCount);
        Assert.False(await context.Exclusions.AnyAsync(e => e.Path == job.MediaFile.Path));
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(job.MediaFile.Path));
    }

    [Theory]
    [InlineData("capacity-unavailable")]
    [InlineData("interrupted")]
    public async Task A_temporary_return_is_replay_safe_and_cannot_requeue_another_workers_new_lease(string route)
    {
        await EnableRemoteWorkers();
        var jobId = await QueueAJob();
        using var first = await PairCapableWorker($"Capacity replay {Guid.NewGuid():N}");
        using var second = await PairCapableWorker($"Capacity successor {Guid.NewGuid():N}");
        using var claim = await first.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
        var path = $"/api/workers/leases/{leaseId}/{route}";
        using var stolen = await second.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);
        using var anonymous = await _api.CreateClient().PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var returned = await first.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.NoContent, returned.StatusCode);
        using var taken = await second.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        using var repeated = await first.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        Assert.Single(await db.JobLeases.Where(l => l.JobId == jobId && l.State == LeaseState.Held).ToListAsync());
    }

    [Theory]
    [InlineData(false, "capacity-unavailable")]
    [InlineData(true, "capacity-unavailable")]
    [InlineData(false, "interrupted")]
    [InlineData(true, "interrupted")]
    public async Task Temporary_return_preserves_cancellation_and_retry_intent_and_refuses_expired_leases(bool expired, string route)
    {
        await EnableRemoteWorkers();
        var jobId = await QueueAJob();
        using var worker = await PairCapableWorker($"Capacity lifetime {expired} {Guid.NewGuid():N}");
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        var leaseId = (await claim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.Status = JobStatus.Cancelled;
            job.QualityRetryCount = 1;
            job.RetryReason = "HigherPerceptualQualityRetry";
            if (expired) (await db.JobLeases.SingleAsync(l => l.Id == leaseId)).ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }
        using var response = await worker.PostAsync($"/api/workers/leases/{leaseId}/{route}", null);
        Assert.Equal(expired ? HttpStatusCode.Conflict : HttpStatusCode.NoContent, response.StatusCode);
        using var finalScope = _api.Services.CreateScope();
        var context = finalScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var saved = await context.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Cancelled, saved.Status);
        Assert.Equal(1, saved.QualityRetryCount);
        Assert.Equal("HigherPerceptualQualityRetry", saved.RetryReason);
        Assert.Equal(0, saved.MediaFile!.FailureCount);
        Assert.Equal(expired ? LeaseState.Held : LeaseState.Released, (await context.JobLeases.SingleAsync(l => l.Id == leaseId)).State);
    }

    [Fact]
    public async Task Releasing_a_claim_puts_the_job_back_in_the_queue()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Releaser");
        var jobId = await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        using var released = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { });
        Assert.Equal(HttpStatusCode.NoContent, released.StatusCode);

        // Back on the queue, runnable here or by another worker. Giving a job up must never strand
        // it.
        Assert.Equal(JobStatus.Queued, await StatusOf(jobId));
    }

    [Fact]
    public async Task A_worker_can_end_an_oversized_candidate_without_requeuing_or_touching_the_source()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Size guard");
        var other = await PairCapableWorker("Next worker");
        var jobId = await QueueAJob();

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;
        var budget = assignment.GetProperty("maxCandidateBytes").GetInt64();
        Assert.Equal(SourceBytes.Length - 1, budget);

        using var intruder = await other.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-exceeded", new { observedBytes = budget + 1 });
        Assert.Equal(HttpStatusCode.Forbidden, intruder.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));

        using var premature = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-exceeded", new { observedBytes = budget });
        Assert.Equal(HttpStatusCode.BadRequest, premature.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOf(jobId));

        using var stopped = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-exceeded", new { observedBytes = budget + 1 });
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        using var retriedReport = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-exceeded", new { observedBytes = budget + 1 });
        Assert.Equal(HttpStatusCode.NoContent, retriedReport.StatusCode);
        Assert.Equal(JobStatus.Failed, await StatusOf(jobId));
        using var next = await other.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.Include(item => item.MediaFile).SingleAsync(item => item.Id == jobId);
        Assert.Equal(FailureCategory.SizeSaving, job.FailureCategory);
        Assert.Contains("Size saving", job.ErrorMessage);
        Assert.Null(job.ProcessLog);
        Assert.Equal(1, job.MediaFile!.FailureCount);
        var lease = await db.JobLeases.SingleAsync(item => item.Id == Guid.Parse(leaseId));
        Assert.Equal(budget + 1, lease.SizeBudgetExceededAtBytes);
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(job.MediaFile!.Path));
    }

    [Fact]
    public async Task A_worker_can_end_an_over_compressed_candidate_without_requeuing_or_touching_the_source()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Compression floor");
        var other = await PairCapableWorker("Unrelated worker");
        var jobId = await QueueAJob();
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var libraryId = await db.Jobs.Where(job => job.Id == jobId)
                .Select(job => job.LibraryId).SingleAsync();
            var library = await db.Libraries.SingleAsync(row => row.Id == libraryId);
            library.MaximumSizeSavingPercent = 65;
            await db.SaveChangesAsync();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;
        var floor = assignment.GetProperty("minCandidateBytes").GetInt64();
        Assert.Equal(SizeBudget.MinCandidateBytes(SourceBytes.Length, true, false, 65), floor);

        using var intruder = await other.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-undershot", new { observedBytes = floor - 1 });
        Assert.Equal(HttpStatusCode.Forbidden, intruder.StatusCode);
        using var premature = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-undershot", new { observedBytes = floor });
        Assert.Equal(HttpStatusCode.BadRequest, premature.StatusCode);
        using var stopped = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-undershot", new { observedBytes = floor - 1 });
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        using var repeated = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/size-budget-undershot", new { observedBytes = floor - 1 });
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Equal(JobStatus.Failed, await StatusOf(jobId));
        using var next = await other.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, next.StatusCode);

        using var inspect = _api.Services.CreateScope();
        var inspectedDb = inspect.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await inspectedDb.Jobs.Include(item => item.MediaFile).SingleAsync(item => item.Id == jobId);
        Assert.Equal(FailureCategory.SizeSaving, job.FailureCategory);
        Assert.Contains("Compression ceiling", job.ErrorMessage);
        Assert.Equal(1, job.MediaFile!.FailureCount);
        var lease = await inspectedDb.JobLeases.SingleAsync(item => item.Id == Guid.Parse(leaseId));
        Assert.Equal(floor - 1, lease.SizeBudgetUndershotAtBytes);
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(job.MediaFile.Path));
    }

    [Fact]
    public async Task A_worker_cannot_touch_a_lease_it_does_not_hold()
    {
        await EnableRemoteWorkers();
        var holder = await PairCapableWorker("Holder");
        var intruder = await PairCapableWorker("Intruder");
        await QueueAJob();

        var assignment = await (await holder.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        using var stolenRenew = await intruder.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { });
        using var stolenRelease = await intruder.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { });

        Assert.Equal(HttpStatusCode.Forbidden, stolenRenew.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stolenRelease.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_jobs_release_worker_capacity_and_cannot_renew(bool legacyHeldLease)
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Cancelled lease");
        var jobId = await QueueAJob();
        var assignment = await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetGuid();
        if (legacyHeldLease)
        {
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            (await db.Jobs.FindAsync(jobId))!.Status = JobStatus.Cancelled;
            await db.SaveChangesAsync();
        }
        else
        {
            (await Admin().PostAsync($"/api/jobs/{jobId}/cancel", null)).EnsureSuccessStatusCode();
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            Assert.Equal(Optimisarr.Core.Workers.LeaseState.Released,
                (await db.JobLeases.FindAsync(leaseId))!.State);
        }
        using var renewal = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { stage = "Delivering" });
        Assert.Equal(HttpStatusCode.Conflict, renewal.StatusCode);
        using var check = _api.Services.CreateScope();
        var database = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var lease = (await database.JobLeases.FindAsync(leaseId))!;
        Assert.Equal(Optimisarr.Core.Workers.LeaseState.Released, lease.State);
        Assert.NotNull(lease.EndedAt);
        Assert.Equal(JobStatus.Cancelled, (await database.Jobs.FindAsync(jobId))!.Status);
        Assert.Empty(await database.JobLeases.Where(l => l.WorkerId == lease.WorkerId
            && l.State == Optimisarr.Core.Workers.LeaseState.Held).ToListAsync());
    }

    [Fact]
    public async Task Renewing_extends_the_claim()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Renewer");
        await QueueAJob();

        var assignment = await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;
        var firstExpiry = assignment.GetProperty("expiresUtc").GetDateTimeOffset();

        await Task.Delay(1100);
        using var renewed = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/renew", new { });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);

        var extended = (await renewed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("expiresUtc").GetDateTimeOffset();
        Assert.True(extended > firstExpiry, $"expiry did not move: {firstExpiry} -> {extended}");
    }

    [Fact]
    public async Task A_worker_advertising_nothing_is_never_offered_work()
    {
        await EnableRemoteWorkers();
        await QueueAJob();

        // The pairing-only sidecar reports no encoders and zero concurrency. The matcher fails
        // closed, so it must be offered nothing rather than handed a job it cannot run.
        var admin = Admin();
        var pin = (await (await admin.PostAsync("/api/workers/pairing-code", null))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var paired = await _api.CreateClient().PostAsJsonAsync("/api/workers/pair", new
        {
            code = pin,
            name = "Incapable",
            operatingSystem = "macos",
            architecture = "arm64",
            protocolMinimum = 1,
            protocolMaximum = 1,
            vmaf = "None",
            freeScratchBytes = 0L,
            maxConcurrency = 0,
        });
        paired.EnsureSuccessStatusCode();
        var credential = (await paired.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("credential").GetString()!;

        var incapable = _api.CreateClient();
        incapable.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);

        using var claim = await incapable.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
    }


    [Fact]
    public async Task The_lease_holder_can_fetch_its_source_with_a_hash_it_can_verify()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Fetcher");
        await QueueAJob();

        var assignment = await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        using var source = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.OK, source.StatusCode);

        var received = await source.Content.ReadAsByteArrayAsync();
        Assert.Equal(SourceBytes, received);

        // The worker must be able to confirm what it received without a second pass, and the value
        // is what later binds a returned candidate to these exact bytes.
        var advertised = source.Headers.GetValues("X-Optimisarr-Source-Sha256").Single();
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(received)).ToLowerInvariant();
        Assert.Equal(actual, advertised);
    }

    [Fact]
    public async Task A_worker_cannot_fetch_a_source_for_a_lease_it_does_not_hold()
    {
        await EnableRemoteWorkers();
        var holder = await PairCapableWorker("Source holder");
        var intruder = await PairCapableWorker("Source intruder");
        await QueueAJob();

        var assignment = await (await holder.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        using var stolen = await intruder.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);

        using var anonymous = await _api.CreateClient().GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Lease_artwork_is_only_for_the_worker_holding_the_lease()
    {
        // A sidecar's own page shows the poster of what it is working on. The worker still names
        // nothing but its lease, so this cannot become a way to browse the library's artwork.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Poster holder");
        var intruder = await PairCapableWorker("Poster intruder");
        await QueueAJob();
        var leaseId = (await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetString()!;

        // No integration is configured here, so the holder's honest answer is "no artwork".
        using var held = await worker.GetAsync($"/api/workers/leases/{leaseId}/artwork");
        Assert.Equal(HttpStatusCode.NotFound, held.StatusCode);
        using var stolen = await intruder.GetAsync($"/api/workers/leases/{leaseId}/artwork");
        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);
        using var anonymous = await _api.CreateClient().GetAsync($"/api/workers/leases/{leaseId}/artwork");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        (await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { })).EnsureSuccessStatusCode();
        using var afterRelease = await worker.GetAsync($"/api/workers/leases/{leaseId}/artwork");
        Assert.Equal(HttpStatusCode.Conflict, afterRelease.StatusCode);
    }

    [Fact]
    public async Task A_released_lease_stops_granting_access_to_the_media()
    {
        // The lease is what bounds a worker's reach into the library. Giving the job back must end
        // that reach, or a worker could keep pulling media it no longer has any claim on.
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Handback");
        await QueueAJob();

        var assignment = await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        (await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/release", new { }))
            .EnsureSuccessStatusCode();

        using var afterRelease = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.Conflict, afterRelease.StatusCode);
    }

    [Fact]
    public async Task A_dropped_transfer_can_resume_with_a_range_request()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Resumer");
        await QueueAJob();

        var assignment = await (await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var leaseId = assignment.GetProperty("leaseId").GetString()!;

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/workers/leases/{leaseId}/source");
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1000, 1999);

        using var partial = await worker.SendAsync(request);

        // Without this a worker whose connection drops part-way through a multi-gigabyte source has
        // to start again from zero.
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(1000, partial.Content.Headers.ContentRange?.From);
        Assert.Equal(1999, partial.Content.Headers.ContentRange?.To);
        Assert.Equal(SourceBytes.Length, partial.Content.Headers.ContentRange?.Length);
        var range = await partial.Content.ReadAsByteArrayAsync();
        Assert.Equal(SourceBytes.Skip(1000).Take(1000).ToArray(), range);
        Assert.Single(partial.Headers.GetValues("X-Optimisarr-Source-Sha256"));
    }

    [Fact]
    public async Task Claiming_is_refused_while_remote_workers_are_switched_off()
    {
        await EnableRemoteWorkers();
        var worker = await PairCapableWorker("Switched off");

        var admin = Admin();
        var current = await (await admin.GetAsync("/api/settings")).Content.ReadFromJsonAsync<JsonElement>();
        using (var doc = JsonDocument.Parse(current.GetRawText()))
        {
            var payload = new Dictionary<string, object?>();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                payload[property.Name] = JsonSerializer.Deserialize<object?>(property.Value.GetRawText());
            }
            payload["remoteWorkersEnabled"] = false;
            (await admin.PutAsJsonAsync("/api/settings", payload)).EnsureSuccessStatusCode();
        }

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.Forbidden, claim.StatusCode);

        await EnableRemoteWorkers();
    }

    private static async Task<HttpResponseMessage> ClaimWhenReady(HttpClient worker)
    {
        for (var attempt = 0; ; attempt++)
        {
            var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            if (claim.StatusCode != HttpStatusCode.NoContent || attempt == 100) return claim;
            claim.Dispose();
            await Task.Delay(20);
        }
    }
}
