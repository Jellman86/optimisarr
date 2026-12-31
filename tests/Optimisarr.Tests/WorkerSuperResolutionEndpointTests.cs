using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests;

/// <summary>
/// An upscaling job may only reach a worker that proved the exact engine run, and everything such a
/// worker sends back is judged here. A worker that took one without the engine would return an
/// ordinary encode at the source's size, which is the failure these tests exist to rule out.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class WorkerSuperResolutionEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api) : IAsyncLifetime
{
    private const long MiB = 1024 * 1024;
    private static readonly byte[] SourceBytes = [.. Enumerable.Range(0, 4096).Select(i => (byte)(i % 251))];

    private readonly string _tools = Path.Combine(Path.GetTempPath(), "optimisarr-remote-upscale-" + Guid.NewGuid().ToString("N"));
    private readonly List<int> _libraries = [];
    private readonly List<int> _workers = [];

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tools);
        try
        {
            await SetServer(enabled: true);
        }
        catch
        {
            // Every class in this collection shares the server, and xUnit cleans up only after a set-up that worked.
            await SetServer(enabled: false);
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        await SetServer(enabled: false);
        await WithDb(async db =>
        {
            var jobs = db.Jobs.Where(job => job.LibraryId != null && _libraries.Contains(job.LibraryId.Value)).Select(job => job.Id);
            db.JobLeases.RemoveRange(db.JobLeases.Where(lease => jobs.Contains(lease.JobId)));
            var replacements = await db.Replacements.Where(replacement => jobs.Contains(replacement.JobId)).ToListAsync();
            // A test host's Quarantine is in the source tree, so what was moved there goes with its test.
            foreach (var replacement in replacements) Directory.Delete(Path.GetDirectoryName(replacement.QuarantinePath)!, recursive: true);
            db.Replacements.RemoveRange(replacements);
            await db.SaveChangesAsync();
            db.Libraries.RemoveRange(db.Libraries.Where(library => _libraries.Contains(library.Id)));
            db.Workers.RemoveRange(db.Workers.Where(worker => _workers.Contains(worker.Id)));
            await db.SaveChangesAsync();
        });
        Directory.Delete(_tools, recursive: true);
    }

    [Fact]
    public async Task A_proved_worker_receives_the_whole_engine_run_and_no_path_of_this_server()
    {
        var jobId = await QueueJob(WorkPlacement.WorkerOnly);
        // A server that verifies on workers still measures an upscale itself.
        using var worker = await PairWorker(Proof(deviceIndex: 3), vmaf: "None");

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var body = await claim.Content.ReadAsStringAsync();
        Assert.DoesNotContain(api.LibraryDirectory, body);
        Assert.DoesNotContain("private-engine", body);
        var assignment = JsonDocument.Parse(body).RootElement;
        var contract = assignment.GetProperty("superResolution").Deserialize<RemoteSuperResolutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Null(contract.Refusal(SourceBytes.Length));
        Assert.Equal(("realcugan", "mixed", 2, 1, 3), (contract.Engine, contract.Model, contract.Scale, contract.NoiseLevel, contract.GpuIndex));
        Assert.Equal(new PictureSize(3840, 2160), contract.ExpectedUpscaled);
        Assert.Contains("{{input}}", contract.DecoderArguments);
        Assert.Contains("{{output}}.mkv", contract.EncoderArguments);
        Assert.Equal(contract.RequiredScratchBytes, assignment.GetProperty("requiredScratchBytes").GetInt64());
        Assert.False(assignment.GetProperty("quality").GetProperty("measure").GetBoolean());
        Assert.Equal(JsonValueKind.Null, assignment.GetProperty("fullVerification").ValueKind);
        Assert.Equal(JsonValueKind.Null, assignment.GetProperty("maxCandidateBytes").ValueKind);

        var job = await Job(jobId);
        Assert.Equal((JobStatus.Leased, true, "realcugan mixed 2x"), (job.Status, job.SuperResolutionApplied, job.SuperResolutionRun));
    }

    [Fact]
    public async Task Attachments_travel_as_a_second_pass_with_the_working_space_for_it()
    {
        await QueueJob(WorkPlacement.WorkerOnly, "fonts.mkv");
        using var worker = await PairWorker(Proof());

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        var contract = (await claim.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("superResolution").Deserialize<RemoteSuperResolutionAssignment>(JsonSerializerOptions.Web)!;
        Assert.Equal(2, contract.ExpectedAttachmentCount);
        Assert.Contains("{{videoPass}}.mkv", contract.EncoderArguments);
        Assert.Contains("{{output}}.mkv", contract.Finish!.Arguments);
        Assert.Null(contract.Refusal(SourceBytes.Length));
    }

    [Theory]
    [InlineData("film.mkv", "libx265")]
    [InlineData("fonts.mkv", "hevc_nvenc")]
    public async Task What_the_server_sends_passes_the_checks_the_windows_and_linux_workers_make(string file, string encoder)
    {
        await QueueJob(WorkPlacement.WorkerOnly, file);
        using var worker = await PairWorker(Proof(), encoder: encoder);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        // Read as the worker reads it. The two ends are built apart, so agreement is checked on the wire format.
        var received = (await claim.Content.ReadFromJsonAsync<Optimisarr.Sidecar.Core.Session.Assignment>(JsonSerializerOptions.Web))!;
        Assert.Equal(encoder, received.VideoEncoder);
        Assert.Null(received.RefuseMediaContract());
        Assert.Null(Optimisarr.Sidecar.Core.Session.SuperResolutionCommand.Refuse(received.SuperResolution!, received.VideoEncoder, received.OutputExtension)?.Reason);
        Assert.Equal(WorkerProtocol.Current, Optimisarr.Sidecar.Core.Session.WorkerProtocol.Maximum);
    }

    public static TheoryData<string> UnprovedWorkers => new() { "older", "no-proof", "software", "other-noise", "other-model", "no-encoder", "no-space" };

    [Theory]
    [MemberData(nameof(UnprovedWorkers))]
    public async Task In_a_mixed_fleet_a_worker_without_the_exact_proof_only_gets_ordinary_work(string kind)
    {
        var upscale = await QueueJob(WorkPlacement.WorkerOnly);
        var ordinary = await QueueJob(WorkPlacement.WorkerOnly, upscale: false);
        using var worker = kind switch
        {
            // It even claims the proof, but its protocol says it cannot read the contract.
            "older" => await PairWorker(Proof(), protocol: WorkerProtocol.SuperResolutionVersion - 1),
            "no-proof" => await PairWorker(null),
            "software" => await PairWorker(Proof(software: true)),
            "other-noise" => await PairWorker(Proof(noise: 0)),
            "other-model" => await PairWorker(Proof(model: "pro")),
            "no-encoder" => await PairWorker(Proof(), encoder: "hevc_qsv"),
            _ => await PairWorker(Proof(), scratch: 200 * MiB),
        };

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var assignment = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ordinary, assignment.GetProperty("jobId").GetInt32());
        Assert.Equal(JsonValueKind.Null, assignment.GetProperty("superResolution").ValueKind);
        Assert.Equal(JobStatus.Queued, (await Job(upscale)).Status);
        Assert.False((await Job(ordinary)).SuperResolutionApplied);
    }

    [Fact]
    public async Task The_queue_says_a_worker_only_upscale_is_waiting_while_a_preferred_one_may_run_here()
    {
        var waits = await QueueJob(WorkPlacement.WorkerOnly);
        var preferred = await QueueJob(WorkPlacement.PreferWorker);
        var ordinary = await QueueJob(WorkPlacement.WorkerOnly, upscale: false);
        // With no worker at all, only the upscale is waiting for one that can upscale.
        Assert.Equal((true, true), await Waiting(waits));
        Assert.Equal((true, false), await Waiting(ordinary));
        // Online and able to encode, but it cannot upscale.
        using var ordinaryWorker = await PairWorker(null);

        async Task<(bool ForWorker, bool ForUpscaler)> Waiting(int id)
        {
            var job = await Admin().GetFromJsonAsync<JsonElement>($"/api/jobs/{id}");
            return (job.GetProperty("waitingForWorker").GetBoolean(), job.GetProperty("waitingForUpscaler").GetBoolean());
        }

        Assert.Equal((true, true), await Waiting(waits));
        Assert.Equal((false, false), await Waiting(preferred));
        using var provedWorker = await PairWorker(Proof());
        Assert.Equal((true, false), await Waiting(waits));
        Assert.Equal((true, false), await Waiting(preferred));
    }

    [Fact]
    public async Task A_source_no_machine_can_upscale_fails_with_its_reason_instead_of_waiting_for_good()
    {
        var jobId = await QueueJob(WorkPlacement.WorkerOnly, "full-chroma.mkv");
        using var worker = await PairWorker(Proof());

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        var job = await Job(jobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("yuv444p", job.ErrorMessage);
    }

    [Fact]
    public async Task Staging_space_is_checked_for_the_upscaled_file_and_for_upscales_already_out()
    {
        var first = await QueueJob(WorkPlacement.WorkerOnly);
        var second = await QueueJob(WorkPlacement.WorkerOnly);
        using var worker = await PairWorker(Proof(), concurrency: 2);
        var uploads = api.Services.GetRequiredService<WorkerUploadOptions>();
        var original = uploads.AvailableFreeSpace;
        // Each upscale is held to four times its source plus 64 MiB, not to the 4 KiB source.
        var needed = CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(SourceBytes.Length, 2);
        Assert.Equal(4 * SourceBytes.Length + 64 * MiB, needed);
        try
        {
            uploads.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + needed - 1;
            using (var refused = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
                Assert.Equal(HttpStatusCode.NoContent, refused.StatusCode);
            Assert.Equal(JobStatus.Queued, (await Job(first)).Status);

            uploads.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 2 * needed - 1;
            using (var accepted = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
                Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            using (var full = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
                Assert.Equal(HttpStatusCode.NoContent, full.StatusCode);
            Assert.Single(new[] { (await Job(first)).Status, (await Job(second)).Status }, JobStatus.Queued);
        }
        finally
        {
            uploads.AvailableFreeSpace = original;
        }
    }

    [Fact]
    public async Task The_upload_limit_of_a_lease_covers_the_upscaled_picture()
    {
        var jobId = await QueueJob(WorkPlacement.WorkerOnly);
        using var worker = await PairWorker(Proof());
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        claim.EnsureSuccessStatusCode();

        await WithDb(async db =>
        {
            var job = await db.Jobs.Include(j => j.MediaFile).ThenInclude(m => m!.Library).SingleAsync(j => j.Id == jobId);
            var lease = await db.JobLeases.SingleAsync(l => l.JobId == jobId);
            var ordinary = CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes.Length, RequireSizeReduction: false,
                DurationSeconds: 100, Width: 1920, Height: 1080, FrameRate: 24))!;

            var budget = WorkerResultEndpoints.ResolveBudget(job, lease)!;

            Assert.Equal(CandidateUploadBudgetMode.Unconstrained, budget.Mode);
            Assert.InRange(budget.MaxBytes, 3 * ordinary.MaxBytes, 4 * ordinary.MaxBytes);
        });
    }

    [Fact]
    public async Task An_ordinary_attempt_after_an_upscaled_one_is_no_longer_held_as_an_upscale()
    {
        var jobId = await QueueJob(WorkPlacement.WorkerOnly, upscale: false);
        await WithDb(async db =>
        {
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            job.SuperResolutionApplied = true;
            job.SuperResolutionRun = "realcugan mixed 2x";
            await db.SaveChangesAsync();
        });
        using var worker = await PairWorker(null);

        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });

        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        var claimed = await Job(jobId);
        Assert.Equal((false, null), (claimed.SuperResolutionApplied, claimed.SuperResolutionRun));
    }

    [PosixTheory]
    [InlineData(3840, 2160, true)]
    // The size of an ordinary encode: what a worker without a working engine would return.
    [InlineData(1920, 1080, false)]
    public async Task A_delivered_upscale_is_verified_here_and_always_waits_for_a_person(int width, int height, bool accepted)
    {
        var (jobId, attempt, source) = await Deliver("film.mkv");
        using var dispatcher = Dispatcher(width, height);

        await ReplacingForReal(async () =>
        {
            await dispatcher.VerifyDeliveredAsync(jobId, attempt, CancellationToken.None);
            // The sweep that replaces whatever was left ready must pass it by as well.
            await dispatcher.ReconcileAutoReplaceAsync(CancellationToken.None);
        });

        var job = await Job(jobId);
        Assert.Equal(accepted, job.VerificationPassed);
        if (!accepted) Assert.Contains("3840", job.VerificationReportJson);
        Assert.Equal(accepted ? JobStatus.ReadyToReplace : JobStatus.Failed, job.Status);
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(source));
    }

    [PosixFact]
    public async Task The_same_library_does_replace_an_ordinary_file_by_itself()
    {
        // Without this, the test above would pass wherever nothing is ever replaced.
        await SetServer(enabled: true, verifyOnWorkers: false);
        var (jobId, attempt, source) = await Deliver("film.mkv", upscale: false);
        using var dispatcher = Dispatcher(1920, 1080);

        await ReplacingForReal(() => dispatcher.VerifyDeliveredAsync(jobId, attempt, CancellationToken.None));

        var job = await Job(jobId);
        Assert.True(job.Status == JobStatus.Completed, $"{job.Status}: {job.ErrorMessage} {job.VerificationReportJson}");
        Assert.NotEqual(SourceBytes, await File.ReadAllBytesAsync(source));
    }

    /// <summary>A new server starts in dry-run mode, where nothing is ever replaced.</summary>
    private async Task ReplacingForReal(Func<Task> work)
    {
        async Task SetDryRun(bool on)
        {
            await using var scope = api.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
            await settings.SetQueueSettingsAsync(await settings.GetQueueSettingsAsync(CancellationToken.None) with { DryRunMode = on }, CancellationToken.None);
        }

        await SetDryRun(false);
        try { await work(); }
        finally { await SetDryRun(true); }
    }

    [PosixFact]
    public async Task A_delivered_upscale_without_the_sources_fonts_is_refused()
    {
        var (jobId, attempt, source) = await Deliver("fonts.mkv");
        using var dispatcher = Dispatcher(3840, 2160);

        await dispatcher.VerifyDeliveredAsync(jobId, attempt, CancellationToken.None);

        var job = await Job(jobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Contains("0 of the source's 2 attachments", job.ErrorMessage);
        Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(source));
    }

    /// <summary>Claims a job for real, then records the lease as the upload route leaves it once a candidate is in.</summary>
    private async Task<(int JobId, int Attempt, string Source)> Deliver(string fileName, bool upscale = true)
    {
        var jobId = await QueueJob(WorkPlacement.WorkerOnly, fileName, upscale);
        using var worker = await PairWorker(Proof());
        using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
        claim.EnsureSuccessStatusCode();
        var candidateBytes = "UPSCALED-CANDIDATE"u8.ToArray();
        (int, int, string) delivered = default;
        await WithDb(async db =>
        {
            var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
            var folder = Path.Combine(WorkPaths.Resolve(api.Services.GetRequiredService<IWebHostEnvironment>()),
                job.MediaFileId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            var candidate = Path.Combine(folder, "candidate.mkv");
            await File.WriteAllBytesAsync(candidate, candidateBytes);
            var lease = await db.JobLeases.SingleAsync(l => l.JobId == jobId);
            lease.State = LeaseState.Completed;
            lease.DeliveredSha256 = Convert.ToHexStringLower(SHA256.HashData(candidateBytes));
            job.Status = JobStatus.Verifying;
            job.SourceSha256 = Convert.ToHexStringLower(SHA256.HashData(SourceBytes));
            job.WorkOutputPath = candidate;
            await db.SaveChangesAsync();
            delivered = (job.Id, job.ExecutionAttempt, job.MediaFile!.Path);
        });
        return delivered;
    }

    /// <summary>A dispatcher whose verification tools report a 1080p source and a candidate of the given size.</summary>
    private QueueDispatcher Dispatcher(int width, int height)
    {
        var ffprobe = Tool("ffprobe", $$$"""
            import sys
            args = sys.argv[1:]
            candidate = args[-1].endswith('candidate.mkv')
            if '-count_frames' in args:
                print('2398')
            elif 'packet=pts_time,dts_time,duration_time' in args:
                print('0.000,0.000,0.041708\n99.958,99.958,0.041708')
            else:
                size = ({{{width}}}, {{{height}}}) if candidate else (1920, 1080)
                codec = 'hevc' if candidate else 'h264'
                print('{"streams":[{"codec_type":"video","codec_name":"%s","profile":"Main","width":%d,"height":%d,"pix_fmt":"yuv420p","duration":"100.0"}],"format":{"duration":"100.0","format_name":"matroska,webm"}}' % (codec, *size))
            """);
        var ffmpeg = Tool("ffmpeg", "print('frame=2398\\nout_time=00:01:40.000000\\nprogress=end')");
        return ActivatorUtilities.CreateInstance<QueueDispatcher>(api.Services, new VerificationService(
            new MediaProbeService(ffprobe), new DecodeHealthCheck(ffmpeg), new TimestampIntegrityCheck(ffprobe, ffmpeg),
            new ReferenceFrameAlignmentProbe(ffprobe), new QualityScoreService(ffmpeg), new LoudnessService(ffmpeg),
            new ImageQualityService(ffmpeg), new ImageMetadataService(ffmpeg), new TranscodeOptions(ffmpeg)));
    }

    private string Tool(string name, string script)
    {
        var path = Path.Combine(_tools, name);
        File.WriteAllText(path, TestPython.Shebang + script + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    private static WorkerSuperResolutionCapabilities Proof(
        string model = "mixed", int noise = 1, int deviceIndex = 0, bool software = false) =>
        new([new("realcugan", [new(model, 2, [noise])], new(deviceIndex, software ? "llvmpipe" : "Test GPU", software))]);

    private HttpClient Admin()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }

    private async Task WithDb(Func<OptimisarrDbContext, Task> work)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>());
    }

    private async Task<Job> Job(int id)
    {
        Job? job = null;
        await WithDb(async db => job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id));
        return job!;
    }

    private async Task SetServer(bool enabled, bool verifyOnWorkers = true)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        await settings.SetSuperResolutionOptionsAsync(SuperResolutionOptions.Defaults with
        {
            Enabled = enabled,
            // This server's own device and paths, which must neither reach a worker nor rule one out.
            Device = enabled ? "cpu" : "auto",
            BinaryPath = enabled ? Path.Combine(_tools, "private-engine", "realcugan") : string.Empty,
        }, CancellationToken.None);
        var admin = Admin();
        var saved = (await admin.GetFromJsonAsync<Dictionary<string, JsonElement>>("/api/settings"))!
            .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
        saved["remoteWorkersEnabled"] = true;
        saved["workerVerificationRequired"] = enabled && verifyOnWorkers;
        (await admin.PutAsJsonAsync("/api/settings", saved)).EnsureSuccessStatusCode();
    }

    private async Task<HttpClient> PairWorker(
        WorkerSuperResolutionCapabilities? proof, int protocol = WorkerProtocol.Current, string encoder = "libx265",
        long scratch = 500L * 1024 * MiB, int concurrency = 1, string vmaf = "Cpu")
    {
        var pin = await (await Admin().PostAsync("/api/workers/pairing-code", null)).Content.ReadFromJsonAsync<JsonElement>();
        using var paired = await api.CreateClient().PostAsJsonAsync("/api/workers/pair", new
        {
            code = pin.GetProperty("code").GetString(), name = "Upscaler", operatingSystem = "linux", architecture = "x64",
            protocolMinimum = 1, protocolMaximum = protocol, videoEncoders = new[] { encoder }, audioEncoders = new[] { "aac" },
            vmaf, freeScratchBytes = scratch, maxConcurrency = concurrency, superResolution = proof,
        });
        paired.EnsureSuccessStatusCode();
        var pair = await paired.Content.ReadFromJsonAsync<JsonElement>();
        _workers.Add(pair.GetProperty("workerId").GetInt32());
        var worker = api.CreateClient();
        worker.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pair.GetProperty("credential").GetString());
        return worker;
    }

    private async Task<int> QueueJob(WorkPlacement placement, string fileName = "film.mkv", bool upscale = true)
    {
        var id = 0;
        await WithDb(async db =>
        {
            var library = new Library
            {
                Name = "Upscales",
                Path = Path.Combine(api.LibraryDirectory, Guid.NewGuid().ToString("N")),
                RuleProfile = RuleProfile.ConservativeHevc,
                WorkPlacement = placement,
                VmafQualityGateEnabled = false,
                TargetContainer = "mkv",
                SuperResolutionEnabled = upscale,
                SuperResolutionQualityCheck = SuperResolutionQualityCheck.Off,
                AutoReplace = true,
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            _libraries.Add(library.Id);
            Directory.CreateDirectory(library.Path);
            var path = Path.Combine(library.Path, fileName);
            await File.WriteAllBytesAsync(path, SourceBytes);
            var job = new Job
            {
                LibraryId = library.Id,
                Status = JobStatus.Queued,
                Type = JobType.Normal,
                MediaFile = new MediaFile
                {
                    LibraryId = library.Id, Path = path, RelativePath = fileName, SizeBytes = SourceBytes.Length,
                    MediaKind = MediaKind.Video, VideoCodec = "h264", VideoProfile = "High", PixelFormat = "yuv420p",
                    Width = 1920, Height = 1080, DurationSeconds = 100,
                },
            };
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            id = job.Id;
        });
        return id;
    }
}
