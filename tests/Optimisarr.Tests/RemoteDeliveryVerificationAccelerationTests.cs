using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
/// A remote worker delivery verified on the server (when full worker verification is off) carries
/// the worker's encoder and hardware-decode flag in its frozen work snapshot. Server verification
/// must never apply that remote GPU family to local frame counting or local VMAF, while keeping
/// the worker's software-decode retry path intact.
/// </summary>
[Collection(TokenedApiCollection.Name)]
public sealed class RemoteDeliveryVerificationAccelerationTests(AdminTokenAuthEndpointTests.TokenedApi api) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "optimisarr-remote-verify-accel-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _createdWorkDirs = [];
    private readonly List<int> _createdLibraries = [];
    private readonly List<int> _createdWorkers = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            db.Libraries.RemoveRange(db.Libraries.Where(library => _createdLibraries.Contains(library.Id)));
            db.Workers.RemoveRange(db.Workers.Where(worker => _createdWorkers.Contains(worker.Id)));
            await db.SaveChangesAsync();
        }

        foreach (var workDir in _createdWorkDirs)
        {
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [PosixFact]
    public async Task Remote_worker_delivery_without_full_evidence_does_not_pass_worker_gpu_to_server_verification()
    {
        var (jobId, attempt, source, candidate) = await SeedDeliveredJobAsync();
        var gpuMarker = Path.Combine(_root, "gpu-used");
        var countLog = Path.Combine(_root, "ffprobe-counts.log");

        var ffprobe = Tool("ffprobe",
            "import sys\n" +
            "args = sys.argv[1:]\n" +
            "if '-count_frames' in args:\n" +
            $"    with open({PyStr(countLog)}, 'a') as f: f.write(args[-1] + '\\n')\n" +
            "    print('240')\n" +
            "elif 'packet=pts_time,dts_time,duration_time' in args:\n" +
            "    print('0.000,0.000,0.041667\\n9.958333,9.958333,0.041667')\n" +
            "else:\n" +
            "    print('{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"hevc\",\"profile\":\"Main\",\"width\":1280,\"height\":720,\"pix_fmt\":\"yuv420p\",\"duration\":\"10.0\"}],\"format\":{\"duration\":\"10.0\",\"format_name\":\"matroska,webm\"}}')\n");
        var ffmpeg = Tool("ffmpeg",
            "import sys\n" +
            "if '-hwaccel' in sys.argv:\n" +
            $"    open({PyStr(gpuMarker)}, 'w').write(' '.join(sys.argv))\n" +
            "    sys.exit(99)\n" +
            // No frame total, so the output is counted separately, where a GPU could be used.
            "print('out_time=00:00:10.000000\\nprogress=end')\n");

        var verification = BuildVerificationService(ffprobe, ffmpeg);
        using var dispatcher = ActivatorUtilities.CreateInstance<QueueDispatcher>(api.Services, verification);

        await dispatcher.VerifyDeliveredAsync(jobId, attempt, CancellationToken.None);

        Assert.False(File.Exists(gpuMarker), "Server verification must not invoke ffmpeg with -hwaccel for a remote worker delivery.");
        Assert.Equal([source, candidate], File.ReadAllLines(countLog));

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == jobId);
        Assert.Equal(JobStatus.ReadyToReplace, job.Status);
        Assert.True(job.VerificationPassed, job.ErrorMessage);
    }

    [PosixFact]
    public async Task Remote_worker_delivery_still_requeues_for_software_decode_when_hardware_decode_corrupted_output()
    {
        var (jobId, attempt, _, _) = await SeedDeliveredJobAsync();
        var ffprobe = Tool("ffprobe",
            "print('{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"hevc\",\"profile\":\"Main\",\"width\":1280,\"height\":720,\"pix_fmt\":\"yuv420p\",\"duration\":\"10.0\"}],\"format\":{\"duration\":\"10.0\",\"format_name\":\"matroska,webm\"}}')\n");
        var ffmpeg = Tool("ffmpeg",
            "import sys\n" +
            "sys.stderr.write('[hevc @ 0x1] corrupt decoded frame\\n')\n" +
            "sys.exit(1)\n");

        var verification = BuildVerificationService(ffprobe, ffmpeg);
        using var dispatcher = ActivatorUtilities.CreateInstance<QueueDispatcher>(api.Services, verification);

        await dispatcher.VerifyDeliveredAsync(jobId, attempt, CancellationToken.None);

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == jobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.True(job.PreferSoftwareDecode);
    }

    private VerificationService BuildVerificationService(string ffprobe, string ffmpeg) =>
        new(
            new MediaProbeService(ffprobe),
            new DecodeHealthCheck(ffmpeg),
            new TimestampIntegrityCheck(ffprobe, ffmpeg),
            new ReferenceFrameAlignmentProbe(ffprobe),
            new QualityScoreService(ffmpeg),
            new LoudnessService(ffmpeg),
            new ImageQualityService(ffmpeg),
            new ImageMetadataService(ffmpeg),
            new TranscodeOptions(ffmpeg));

    private async Task<(int JobId, int Attempt, string Source, string Candidate)> SeedDeliveredJobAsync()
    {
        var libraryDir = Path.Combine(api.LibraryDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(libraryDir);
        var source = Path.Combine(libraryDir, "Episode.mkv");
        var sourceBytes = "SOURCE-MEDIA-PAYLOAD-0123456789"u8.ToArray();
        await File.WriteAllBytesAsync(source, sourceBytes);

        var workRoot = WorkPaths.Resolve(api.Services.GetRequiredService<IWebHostEnvironment>());
        var candidateDir = Path.Combine(workRoot, "remote-accel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(candidateDir);
        _createdWorkDirs.Add(candidateDir);
        var candidate = Path.Combine(candidateDir, "Episode.delivered.mkv");
        var candidateBytes = "SMALLER-CANDIDATE"u8.ToArray();
        await File.WriteAllBytesAsync(candidate, candidateBytes);

        var sourceSha = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();
        var candidateSha = Convert.ToHexString(SHA256.HashData(candidateBytes)).ToLowerInvariant();

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var library = new Library
        {
            Name = "Remote GPU Test",
            Path = libraryDir,
            WorkPlacement = WorkPlacement.Anywhere,
            AutoReplace = false,
        };
        db.Libraries.Add(library);

        var worker = new Worker
        {
            Name = "qsv-worker-" + Guid.NewGuid().ToString("N")[..6],
            OperatingSystem = "linux",
            Architecture = "x64",
            VideoEncoders = "hevc_qsv",
        };
        db.Workers.Add(worker);
        await db.SaveChangesAsync();
        _createdLibraries.Add(library.Id);
        _createdWorkers.Add(worker.Id);

        var media = new MediaFile
        {
            LibraryId = library.Id,
            Path = source,
            RelativePath = Path.GetFileName(source),
            SizeBytes = sourceBytes.Length,
            MediaKind = MediaKind.Video,
            VideoCodec = "h264",
            PixelFormat = "yuv420p",
            Width = 1280,
            Height = 720,
            DurationSeconds = 10,
        };
        db.MediaFiles.Add(media);
        await db.SaveChangesAsync();

        var spec = new TranscodeSpec(source, candidate, "hevc", 23, "medium", false);
        var policy = VerificationPolicy.Default with
        {
            QualityGateEnabled = false,
            AudioLoudnessGateEnabled = false,
            AudioClippingGateEnabled = false,
        };
        var work = new QueueDispatcher.JobWork(
            spec,
            FfmpegCommandBuilder.Build(spec),
            VideoEncoder: "hevc_qsv",
            VideoQuality: null,
            IsDisposable: false,
            IsCalibration: false,
            DurationSeconds: 10,
            FrameCount: 240,
            VideoFrameRate: 24,
            MoveOnComplete: false,
            TargetFolder: null,
            MoveOverwrite: false,
            MediaFileId: media.Id,
            Original: new OriginalSnapshot(
                source,
                sourceBytes.Length,
                DurationSeconds: 10,
                AudioTrackCount: 0,
                SubtitleTrackCount: 0,
                IsHdr: false,
                HdrConvertedToSdr: false,
                Kind: MediaKind.Video,
                VideoReencoded: true,
                ExpectedVideoCodec: "hevc"),
            VerificationPolicy: policy,
            VideoQualityStrategy: VideoQualityStrategy.Fixed,
            Placement: WorkPlacement.Anywhere,
            AdaptiveVideoQuality: null,
            AutoReplace: false,
            CpuThreadLimit: 4,
            HardwareDecodeRequested: true,
            HardwareToneMapRequested: false,
            SoftwareFallbackArguments: null,
            UsedHardwareDecode: true);

        var now = DateTimeOffset.UtcNow;
        var job = new Job
        {
            MediaFileId = media.Id,
            LibraryId = library.Id,
            Status = JobStatus.Verifying,
            Type = JobType.Normal,
            ExecutionAttempt = 1,
            SourceSha256 = sourceSha,
            WorkOutputPath = candidate,
            UpdatedAt = now,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();

        db.JobLeases.Add(new JobLease
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            WorkerId = worker.Id,
            State = LeaseState.Completed,
            AcquiredAt = now,
            ExpiresAt = now.AddHours(1),
            DeliveredSha256 = candidateSha,
            HardwareDecoder = "qsv",
            VerificationWorkJson = JsonSerializer.Serialize(work, JsonOptions),
            VerificationContractJson = null,
            VerificationEvidenceJson = null,
        });
        await db.SaveChangesAsync();

        return (job.Id, job.ExecutionAttempt, source, candidate);
    }

    private string Tool(string name, string script)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, TestPython.Shebang + script + "\n");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private static string PyStr(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
}
