using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// Proves that remote worker claims obey each library's auto-optimise window by the same rule as
/// local dispatch, without starving open libraries, probing closed ones, reporting false queue
/// reasons, or interrupting jobs already in flight.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class WorkerLibraryWindowTests : IAsyncLifetime
{
    private static readonly byte[] SourceBytes =
        [.. Enumerable.Range(0, 4096).Select(i => (byte)(i % 251))];

    private readonly AdminTokenAuthEndpointTests.TokenedApi _api;
    private readonly List<int> _createdLibraries = [];
    private readonly List<int> _createdWorkers = [];
    private readonly List<string> _createdFiles = [];

    public WorkerLibraryWindowTests(AdminTokenAuthEndpointTests.TokenedApi api) => _api = api;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_createdLibraries.Count > 0 || _createdWorkers.Count > 0)
        {
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

            if (_createdLibraries.Count > 0)
            {
                var jobs = await db.Jobs
                    .Where(job => job.LibraryId != null && _createdLibraries.Contains(job.LibraryId.Value))
                    .Select(job => new { job.Id, job.WorkOutputPath })
                    .ToListAsync();
                var jobIds = jobs.Select(job => job.Id).ToList();
                foreach (var output in jobs.Select(j => j.WorkOutputPath).OfType<string>())
                {
                    if (File.Exists(output)) File.Delete(output);
                }

                db.JobLeases.RemoveRange(db.JobLeases.Where(lease => jobIds.Contains(lease.JobId)));
                var replacements = await db.Replacements.Where(r => jobIds.Contains(r.JobId)).ToListAsync();
                foreach (var replacement in replacements)
                {
                    var quarantineDir = Path.GetDirectoryName(replacement.QuarantinePath);
                    if (!string.IsNullOrEmpty(quarantineDir) && Directory.Exists(quarantineDir))
                    {
                        Directory.Delete(quarantineDir, recursive: true);
                    }
                }
                db.Replacements.RemoveRange(replacements);
                await db.SaveChangesAsync();

                db.Libraries.RemoveRange(db.Libraries.Where(library => _createdLibraries.Contains(library.Id)));
            }

            if (_createdWorkers.Count > 0)
            {
                db.JobLeases.RemoveRange(db.JobLeases.Where(lease => _createdWorkers.Contains(lease.WorkerId)));
                await db.SaveChangesAsync();
                db.Workers.RemoveRange(db.Workers.Where(worker => _createdWorkers.Contains(worker.Id)));
            }

            await db.SaveChangesAsync();
        }

        foreach (var path in _createdFiles)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class MutableLocalClock(TimeOnly initialLocalTime) : TimeProvider
    {
        private DateTimeOffset _now = ToUtc(initialLocalTime);

        public void SetLocalTime(TimeOnly localTime) => _now = ToUtc(localTime);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => _now;

        private static DateTimeOffset ToUtc(TimeOnly time) =>
            new(2027, 1, 2, time.Hour, time.Minute, time.Second, TimeSpan.Zero);
    }

    private sealed class RecordingProbe(IMediaProbeService inner) : IMediaProbeService
    {
        public ConcurrentBag<string> ProbedPaths { get; } = [];

        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken = default)
        {
            ProbedPaths.Add(path);
            return inner.ProbeAsync(path, cancellationToken);
        }
    }

    private sealed class RecordingTimelinePreflight(ISourceTimelinePreflight inner) : ISourceTimelinePreflight
    {
        public ConcurrentBag<string> CheckedPaths { get; } = [];

        public Task<SourceTimelineVerdict> CheckAsync(string path, CancellationToken cancellationToken)
        {
            CheckedPaths.Add(path);
            return inner.CheckAsync(path, cancellationToken);
        }
    }

    private sealed class WaitingTimelinePreflight : ISourceTimelinePreflight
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

    private WebApplicationFactory<Program> HostAt(
        MutableLocalClock clock,
        Action<IServiceCollection>? configure = null) =>
        _api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
            configure?.Invoke(services);
        }));

    private HttpClient Admin(WebApplicationFactory<Program>? host = null)
    {
        var admin = (host ?? _api).CreateClient();
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return admin;
    }

    private static HttpClient WorkerClient(WebApplicationFactory<Program> host, string credential)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return client;
    }

    private async Task EnableRemoteWorkersAsync(bool strict = false)
    {
        using var admin = Admin();
        var current = await (await admin.GetAsync("/api/settings")).Content.ReadFromJsonAsync<JsonElement>();
        using var doc = JsonDocument.Parse(current.GetRawText());
        var payload = new Dictionary<string, object?>();
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            payload[property.Name] = JsonSerializer.Deserialize<object?>(property.Value.GetRawText());
        }
        payload["remoteWorkersEnabled"] = true;
        payload["workerVerificationRequired"] = strict;
        (await admin.PutAsJsonAsync("/api/settings", payload)).EnsureSuccessStatusCode();
    }

    private async Task<(HttpClient Client, int WorkerId, string Credential)> PairCapableWorkerAsync(
        string name,
        int concurrency = 1)
    {
        using var admin = Admin();
        var issued = await admin.PostAsync("/api/workers/pairing-code", null);
        issued.EnsureSuccessStatusCode();
        var pin = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

        using var pairClient = _api.CreateClient();
        var paired = await pairClient.PostAsJsonAsync("/api/workers/pair", new
        {
            code = pin,
            name,
            operatingSystem = "linux",
            architecture = "x64",
            protocolMinimum = 1,
            protocolMaximum = WorkerProtocol.Current,
            videoEncoders = new[] { "libx265" },
            audioEncoders = new[] { "aac" },
            hardwareDecoders = Array.Empty<string>(),
            vmaf = "Cpu",
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = concurrency,
        });
        paired.EnsureSuccessStatusCode();
        var body = await paired.Content.ReadFromJsonAsync<JsonElement>();
        var workerId = body.GetProperty("workerId").GetInt32();
        var credential = body.GetProperty("credential").GetString()!;
        _createdWorkers.Add(workerId);

        return (WorkerClient(_api, credential), workerId, credential);
    }

    private async Task<(int LibraryId, string LibraryRoot)> CreateLibraryAsync(
        bool autoEnqueueEnabled,
        TimeOnly windowStart,
        TimeOnly windowEnd,
        WorkPlacement placement = WorkPlacement.Anywhere,
        bool autoReplace = false,
        string? name = null)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var root = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var library = new Library
        {
            Name = name ?? "Windowed " + Guid.NewGuid().ToString("N")[..8],
            Path = root,
            VideoQualityStrategy = VideoQualityStrategy.Fixed,
            RuleProfile = RuleProfile.ConservativeHevc,
            WorkPlacement = placement,
            AutoEnqueueEnabled = autoEnqueueEnabled,
            AutoEnqueueWindowStart = windowStart,
            AutoEnqueueWindowEnd = windowEnd,
            AutoReplace = autoReplace,
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        _createdLibraries.Add(library.Id);
        return (library.Id, root);
    }

    private async Task<int> AddJobToLibraryAsync(
        int libraryId,
        string libraryRoot,
        JobType type = JobType.Normal,
        int priority = 0,
        string? fileName = null)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var name = fileName ?? $"film-{Guid.NewGuid():N}.mkv";
        var sourcePath = Path.Combine(libraryRoot, name);
        await File.WriteAllBytesAsync(sourcePath, SourceBytes);

        var file = new MediaFile
        {
            LibraryId = libraryId,
            Path = sourcePath,
            RelativePath = name,
            SizeBytes = SourceBytes.Length,
            MediaKind = MediaKind.Video,
            VideoCodec = "h264",
            PixelFormat = "yuv420p",
            Width = 1920,
            Height = 1080,
            VideoProfile = "High",
            DurationSeconds = 100,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();

        var job = new Job
        {
            MediaFileId = file.Id,
            LibraryId = libraryId,
            Status = JobStatus.Queued,
            Type = type,
            Priority = priority,
            VideoEncoder = "libx265",
            CalibrationSessionId = type == JobType.Calibration ? Guid.NewGuid() : null,
            RequestedVideoQuality = type == JobType.Normal ? null : 24,
            RequestedRuleProfile = type == JobType.Calibration ? RuleProfile.ConservativeHevc : null,
            CalibrationClipSeconds = type == JobType.Normal ? null : 12,
            CalibrationClipStartSeconds = type == JobType.Normal ? null : 24,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<(int LibraryId, int JobId)> QueueJobAsync(
        bool autoEnqueueEnabled,
        TimeOnly windowStart,
        TimeOnly windowEnd,
        WorkPlacement placement = WorkPlacement.Anywhere,
        JobType type = JobType.Normal,
        int priority = 0,
        string fileName = "film.mkv",
        string? libraryName = null,
        bool autoReplace = false)
    {
        var (libraryId, root) = await CreateLibraryAsync(
            autoEnqueueEnabled, windowStart, windowEnd, placement, autoReplace, libraryName);
        var jobId = await AddJobToLibraryAsync(libraryId, root, type, priority, fileName);
        return (libraryId, jobId);
    }

    private async Task<JobStatus> StatusOfAsync(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        return (await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId)).Status;
    }

    private async Task<int> LeaseCountAsync(int jobId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        return await db.JobLeases.CountAsync(l => l.JobId == jobId);
    }

    private static async Task<HttpResponseMessage> ClaimWhenReadyAsync(HttpClient worker)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (true)
        {
            var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            if (response.StatusCode != HttpStatusCode.NoContent || DateTimeOffset.UtcNow >= deadline)
            {
                return response;
            }
            response.Dispose();
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Closed_library_window_returns_204_and_leaves_the_job_queued()
    {
        await EnableRemoteWorkersAsync();
        var (worker, _, _) = await PairCapableWorkerAsync("Closed window worker");
        using var _ = worker;
        var now = TimeOnly.FromDateTime(DateTime.Now);
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: now.AddHours(2),
            windowEnd: now.AddHours(4));

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOfAsync(jobId));
        Assert.Equal(0, await LeaseCountAsync(jobId));
    }

    [Fact]
    public async Task Open_library_window_offers_the_job_and_leases_it()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("Open window worker");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0));

        var clock = new MutableLocalClock(new TimeOnly(3, 0));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(jobId, assignment.GetProperty("jobId").GetInt32());
        Assert.Equal(JobStatus.Leased, await StatusOfAsync(jobId));
        Assert.Equal(1, await LeaseCountAsync(jobId));
    }

    [Theory]
    [InlineData(22, 0, true)]   // start inclusive
    [InlineData(23, 30, true)]  // before midnight (inside)
    [InlineData(2, 0, true)]    // after midnight (inside)
    [InlineData(6, 0, false)]   // end exclusive
    [InlineData(12, 0, false)]  // midday (outside)
    public async Task Window_crossing_midnight_offers_on_both_sides_and_refuses_outside(
        int hour, int minute, bool shouldOffer)
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync($"Midnight {hour:00}{minute:00}");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(22, 0),
            windowEnd: new TimeOnly(6, 0));

        var clock = new MutableLocalClock(new TimeOnly(hour, minute));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(shouldOffer ? HttpStatusCode.OK : HttpStatusCode.NoContent, claim.StatusCode);
        Assert.Equal(shouldOffer ? JobStatus.Leased : JobStatus.Queued, await StatusOfAsync(jobId));
        Assert.Equal(shouldOffer ? 1 : 0, await LeaseCountAsync(jobId));
    }

    [Fact]
    public async Task All_day_window_offers_work_at_any_hour()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("All day worker");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(0, 0),
            windowEnd: new TimeOnly(0, 0));

        var clock = new MutableLocalClock(new TimeOnly(14, 15));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOfAsync(jobId));
    }

    [Theory]
    [InlineData(JobType.Preview)]
    [InlineData(JobType.Calibration)]
    public async Task Preview_and_calibration_jobs_outside_a_closed_window_are_still_offered(JobType type)
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync($"Interactive {type}");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0),
            placement: WorkPlacement.WorkerOnly,
            type: type);

        var clock = new MutableLocalClock(new TimeOnly(12, 0));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);

        using var claim = await ClaimWhenReadyAsync(worker);

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(jobId, assignment.GetProperty("jobId").GetInt32());
        Assert.Equal(JobStatus.Leased, await StatusOfAsync(jobId));
    }

    [Fact]
    public async Task Library_without_automatic_optimisation_is_always_offered()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("Manual library worker");
        using var _ = paired;
        // Even with closed start/end hours stored on the row, auto-optimise off means no window.
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: false,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0));

        var clock = new MutableLocalClock(new TimeOnly(12, 0));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal(JobStatus.Leased, await StatusOfAsync(jobId));
    }

    [Fact]
    public async Task Open_library_job_is_found_behind_many_closed_library_jobs_without_probing_closed_files()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("Past closed backlog");
        using var _ = paired;

        // 30 higher-priority jobs (exceeding the 25-job claim batch) in a closed library.
        var (closedLibId, closedRoot) = await CreateLibraryAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0),
            name: "Closed Nightly");
        var closedJobIds = new List<int>(30);
        for (var i = 0; i < 30; i++)
        {
            closedJobIds.Add(await AddJobToLibraryAsync(closedLibId, closedRoot, priority: 10, fileName: $"closed-{i:00}.mkv"));
        }

        // One lower-priority job in an open library.
        var (_, openJobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(10, 0),
            windowEnd: new TimeOnly(14, 0),
            priority: 0,
            fileName: "open-daytime.mkv",
            libraryName: "Open Daytime");

        var innerProbe = _api.Services.GetRequiredService<IMediaProbeService>();
        var innerTimeline = _api.Services.GetRequiredService<ISourceTimelinePreflight>();
        var probe = new RecordingProbe(innerProbe);
        var timeline = new RecordingTimelinePreflight(innerTimeline);
        var clock = new MutableLocalClock(new TimeOnly(12, 0));

        await using var host = HostAt(clock, services =>
        {
            services.RemoveAll<IMediaProbeService>();
            services.AddSingleton<IMediaProbeService>(probe);
            services.RemoveAll<ISourceTimelinePreflight>();
            services.AddSingleton<ISourceTimelinePreflight>(timeline);
        });
        using var worker = WorkerClient(host, credential);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(openJobId, assignment.GetProperty("jobId").GetInt32());
        Assert.Equal(JobStatus.Leased, await StatusOfAsync(openJobId));

        // Closed library jobs remain queued and none of their files were probed.
        foreach (var id in closedJobIds)
        {
            Assert.Equal(JobStatus.Queued, await StatusOfAsync(id));
        }
        Assert.DoesNotContain(probe.ProbedPaths, path => path.StartsWith(closedRoot, StringComparison.Ordinal));
        Assert.DoesNotContain(timeline.CheckedPaths, path => path.StartsWith(closedRoot, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Already_running_worker_job_finishes_renewing_uploading_and_replacing_after_window_closes()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("In-flight across close", concurrency: 2);
        using var _ = paired;

        var (libraryId, root) = await CreateLibraryAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0),
            autoReplace: true,
            name: "Nightly Finish");
        var runningJobId = await AddJobToLibraryAsync(libraryId, root, fileName: "running.mkv");
        var waitingJobId = await AddJobToLibraryAsync(libraryId, root, fileName: "waiting.mkv");
        var autoReplaceJobId = await AddJobToLibraryAsync(libraryId, root, fileName: "auto-ready.mkv");

        var clock = new MutableLocalClock(new TimeOnly(3, 0));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);
        using var admin = Admin(host);

        // Claim the first job while the window is open.
        using var firstClaim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.OK, firstClaim.StatusCode);
        var assignment = await firstClaim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(runningJobId, assignment.GetProperty("jobId").GetInt32());
        var leaseId = assignment.GetProperty("leaseId").GetGuid();

        // The window closes while the worker is working on the first job.
        clock.SetLocalTime(new TimeOnly(12, 0));

        // No new job from this library is offered while the window is closed.
        using var secondClaim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, secondClaim.StatusCode);
        Assert.Equal(JobStatus.Queued, await StatusOfAsync(waitingJobId));

        // Fetching the source, renewing the lease, and uploading the finished candidate all succeed.
        using var sourceResponse = await worker.GetAsync($"/api/workers/leases/{leaseId}/source");
        Assert.Equal(HttpStatusCode.OK, sourceResponse.StatusCode);
        var sourceHash = sourceResponse.Headers.GetValues("X-Optimisarr-Source-Sha256").Single();

        using var renewResponse = await worker.PostAsJsonAsync(
            $"/api/workers/leases/{leaseId}/renew",
            new { stage = "Encoding", encodedSeconds = 40.0 });
        Assert.Equal(HttpStatusCode.OK, renewResponse.StatusCode);

        var candidateBytes = Enumerable.Range(0, 1024).Select(i => (byte)((i * 7) % 251)).ToArray();
        var candidateHash = Convert.ToHexStringLower(SHA256.HashData(candidateBytes));
        using var upload = new HttpRequestMessage(HttpMethod.Post, $"/api/workers/leases/{leaseId}/result");
        upload.Headers.Add("X-Optimisarr-Source-Sha256", sourceHash);
        upload.Headers.Add("X-Optimisarr-Candidate-Sha256", candidateHash);
        upload.Content = new ByteArrayContent(candidateBytes);
        using var delivered = await worker.SendAsync(upload);
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        Assert.Equal(JobStatus.AwaitingVerification, await StatusOfAsync(runningJobId));

        // Simulate verification passing and prove manual and automatic replacement both succeed
        // while the library's window remains closed.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var runningJob = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == runningJobId);
            runningJob.Status = JobStatus.ReadyToReplace;
            runningJob.VerificationPassed = true;
            runningJob.VerifiedSourceSha256 = sourceHash;
            runningJob.VerifiedOutputSha256 = candidateHash;
            runningJob.OutputSizeBytes = candidateBytes.Length;
            runningJob.VerifiedAt = DateTimeOffset.UtcNow;

            var autoJob = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == autoReplaceJobId);
            var autoWorkDir = WorkPaths.Resolve(host.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>());
            var autoOutDir = Path.Combine(autoWorkDir, autoJob.MediaFileId.ToString());
            Directory.CreateDirectory(autoOutDir);
            var autoOutPath = Path.Combine(autoOutDir, $"auto-{autoJob.Id}.mp4");
            await File.WriteAllBytesAsync(autoOutPath, candidateBytes);
            _createdFiles.Add(autoOutPath);
            autoJob.Status = JobStatus.ReadyToReplace;
            autoJob.VerificationPassed = true;
            autoJob.SourceSha256 = sourceHash;
            autoJob.VerifiedSourceSha256 = sourceHash;
            autoJob.VerifiedOutputSha256 = candidateHash;
            autoJob.WorkOutputPath = autoOutPath;
            autoJob.OutputSizeBytes = candidateBytes.Length;
            autoJob.VerifiedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync();
        }

        await WithDryRunOffAsync(host, async () =>
        {
            using var replaceResponse = await admin.PostAsync($"/api/jobs/{runningJobId}/replace", null);
            Assert.Equal(HttpStatusCode.OK, replaceResponse.StatusCode);

            var dispatcher = host.Services.GetRequiredService<QueueDispatcher>();
            await dispatcher.ReconcileAutoReplaceAsync(CancellationToken.None);
        });

        Assert.Equal(JobStatus.Completed, await StatusOfAsync(runningJobId));
        Assert.Equal(JobStatus.Completed, await StatusOfAsync(autoReplaceJobId));
        using (var verifyScope = host.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            foreach (var replacedJobId in new[] { runningJobId, autoReplaceJobId })
            {
                var replacement = await db.Replacements.AsNoTracking().SingleAsync(r => r.JobId == replacedJobId);
                Assert.Equal(ReplacementStatus.Replaced, replacement.Status);
                Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(replacement.QuarantinePath));
                Assert.Equal(candidateBytes, await File.ReadAllBytesAsync(replacement.FinalPath));
            }
        }
    }

    [Fact]
    public async Task A_claim_still_preparing_when_the_window_closes_does_not_acquire_a_lease()
    {
        await EnableRemoteWorkersAsync();
        var (paired, _, credential) = await PairCapableWorkerAsync("Closing mid-prepare");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0));

        var clock = new MutableLocalClock(new TimeOnly(5, 59));
        var preparation = new WaitingTimelinePreflight();
        await using var host = HostAt(clock, services =>
        {
            services.RemoveAll<ISourceTimelinePreflight>();
            services.AddSingleton<ISourceTimelinePreflight>(preparation);
        });
        using var worker = WorkerClient(host, credential);

        var claimTask = worker.PostAsJsonAsync("/api/workers/claim", new { });
        try
        {
            await preparation.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            clock.SetLocalTime(new TimeOnly(6, 0));
            preparation.Release.TrySetResult();

            using var refused = await claimTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.NoContent, refused.StatusCode);
            Assert.Equal(JobStatus.Queued, await StatusOfAsync(jobId));
            Assert.Equal(0, await LeaseCountAsync(jobId));
        }
        finally
        {
            preparation.Release.TrySetResult();
            await claimTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Closed_window_does_not_record_a_worker_problem_or_claim_a_job_is_waiting_for_a_worker()
    {
        await EnableRemoteWorkersAsync();
        var (paired, workerId, credential) = await PairCapableWorkerAsync("Status honesty worker");
        using var _ = paired;
        var (_, jobId) = await QueueJobAsync(
            autoEnqueueEnabled: true,
            windowStart: new TimeOnly(1, 0),
            windowEnd: new TimeOnly(6, 0),
            placement: WorkPlacement.WorkerOnly,
            libraryName: "Overnight Films");

        var clock = new MutableLocalClock(new TimeOnly(12, 0));
        await using var host = HostAt(clock);
        using var worker = WorkerClient(host, credential);
        using var admin = Admin(host);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);

        // Worker card shows no false problem.
        var workers = await (await admin.GetAsync("/api/workers")).Content.ReadFromJsonAsync<JsonElement>();
        var workerRow = workers.EnumerateArray().Single(w => w.GetProperty("id").GetInt32() == workerId);
        Assert.Equal(JsonValueKind.Null, workerRow.GetProperty("lastProblem").ValueKind);
        Assert.Equal(0, workerRow.GetProperty("heldLeases").GetInt32());
        Assert.Empty(workerRow.GetProperty("activeJobs").EnumerateArray());

        // Queue status names the closed library window and reports 0 jobs waiting in the Workers lane.
        var statusClosed = await (await admin.GetAsync("/api/queue/status")).Content.ReadFromJsonAsync<JsonElement>();
        var waitingReason = statusClosed.GetProperty("waitingReason").GetString();
        Assert.NotNull(waitingReason);
        Assert.Contains("Overnight Films", waitingReason);
        Assert.Contains("01:00–06:00", waitingReason);
        var workersLaneClosed = statusClosed.GetProperty("workloadLanes").EnumerateArray()
            .Single(lane => lane.GetProperty("lane").GetString() == "Workers");
        Assert.Equal(0, workersLaneClosed.GetProperty("waiting").GetInt32());
        Assert.Equal(JsonValueKind.Null, workersLaneClosed.GetProperty("reason").ValueKind);

        // Queue rows and job details do not falsely claim the closed-window job is "waiting for a worker".
        var jobsClosed = await (await admin.GetAsync("/api/jobs")).Content.ReadFromJsonAsync<JsonElement>();
        var rowClosed = jobsClosed.EnumerateArray().Single(j => j.GetProperty("id").GetInt32() == jobId);
        Assert.False(rowClosed.GetProperty("waitingForWorker").GetBoolean());
        var detailClosed = await (await admin.GetAsync($"/api/jobs/{jobId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(detailClosed.GetProperty("waitingForWorker").GetBoolean());

        // Once the window opens, the job row and Workers lane report waiting for a worker.
        clock.SetLocalTime(new TimeOnly(3, 0));
        var jobsOpen = await (await admin.GetAsync("/api/jobs")).Content.ReadFromJsonAsync<JsonElement>();
        var rowOpen = jobsOpen.EnumerateArray().Single(j => j.GetProperty("id").GetInt32() == jobId);
        Assert.True(rowOpen.GetProperty("waitingForWorker").GetBoolean());
        var detailOpen = await (await admin.GetAsync($"/api/jobs/{jobId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(detailOpen.GetProperty("waitingForWorker").GetBoolean());
        var statusOpen = await (await admin.GetAsync("/api/queue/status")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, statusOpen.GetProperty("waitingReason").ValueKind);
        var workersLaneOpen = statusOpen.GetProperty("workloadLanes").EnumerateArray()
            .Single(lane => lane.GetProperty("lane").GetString() == "Workers");
        Assert.Equal(1, workersLaneOpen.GetProperty("waiting").GetInt32());
    }

    private static async Task WithDryRunOffAsync(WebApplicationFactory<Program> host, Func<Task> work)
    {
        async Task SetDryRunAsync(bool enabled)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
            var current = await settings.GetQueueSettingsAsync(CancellationToken.None);
            await settings.SetQueueSettingsAsync(current with { DryRunMode = enabled }, CancellationToken.None);
        }

        await SetDryRunAsync(false);
        try { await work(); }
        finally { await SetDryRunAsync(true); }
    }
}
