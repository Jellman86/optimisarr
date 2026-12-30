using System.Text.Json;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;

namespace Optimisarr.Tests;

public sealed class VerificationServiceExactSeekWiringTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "optimisarr-vmaf-exact-seek-wiring-" + Guid.NewGuid().ToString("N"));

    public VerificationServiceExactSeekWiringTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Sorted_presentation_timestamps_are_not_serialised_in_remote_verification_evidence()
    {
        var check = new TimestampCheckResult(true, 0, null, 10.0, 250, 0.0)
        {
            SortedPresentationTimestamps = [0.0, 0.04, 0.08]
        };
        var evidence = new RemoteVerificationEvidence(
            ContractId: Guid.NewGuid(),
            SourceSha256: "abc",
            CandidateSha256: "def",
            SourceVideo: check,
            CandidateVideo: check);

        var json = JsonSerializer.Serialize(evidence);

        Assert.DoesNotContain("SortedPresentationTimestamps", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0.04", json, StringComparison.Ordinal);
    }

    [PosixFact]
    public async Task Eligible_cfr_mkv_pair_with_container_start_offset_uses_exact_seeks_including_software_confirmation()
    {
        var source = Path.Combine(_root, "Movie.mkv");
        var candidate = Path.Combine(_root, "Movie.out.mkv");
        File.WriteAllBytes(source, new byte[2048]);
        File.WriteAllBytes(candidate, new byte[1024]);

        var vmafLog = Path.Combine(_root, "vmaf-invocations.jsonl");
        var ffprobe = WriteFakeFfprobe(
            sourcePath: source,
            candidatePath: candidate,
            sourceFormatName: "matroska,webm",
            candidateFormatName: "matroska,webm",
            sourceCodec: "h264",
            candidateCodec: "hevc",
            sourceContainerStart: "0.042000",
            candidateContainerStart: "0.000000",
            sourceRate: "25/1",
            sourceAvgRate: "25/1",
            candidateRate: "25/1",
            candidateAvgRate: "25/1",
            frameCount: 5_000,
            videoStartSeconds: 0.042,
            candidatePtsOffsetSeconds: 0.0,
            hdrTransfer: null);
        // Fail the QSV run on window 3 so VmafSoftwareConfirmation re-scores it on CPU.
        var ffmpeg = WriteFakeFfmpeg(vmafLog, failQsvOnThirdWindow: true);

        var service = CreateVerificationService(ffprobe, ffmpeg);
        var policy = VerificationPolicy.Default with
        {
            QualityGateEnabled = true,
            ClipVmafEnabled = true,
            MinimumVmafHarmonicMean = 85,
            MinimumVmafMin = 60,
            MinimumVmafCatastrophicMin = 30,
            AudioLoudnessGateEnabled = false,
            AudioClippingGateEnabled = false
        };
        var snapshot = new OriginalSnapshot(
            Path: source,
            SizeBytes: 2048,
            DurationSeconds: 200,
            AudioTrackCount: 0,
            SubtitleTrackCount: 0,
            IsHdr: false,
            HdrConvertedToSdr: false,
            Kind: MediaKind.Video,
            VideoReencoded: true,
            ExpectedVideoCodec: "hevc",
            VmafModel: QualityScoreCommandBuilder.LegacyHdModelVersion);

        var outcome = await service.VerifyAsync(
            snapshot,
            candidate,
            policy,
            CancellationToken.None,
            vmafAcceleration: VmafAcceleration.Qsv);

        Assert.True(outcome.Report.Passed, string.Join("; ", outcome.Report.Checks.Select(c => $"{c.Name}:{c.Outcome}:{c.Detail}")));

        var invocations = File.ReadAllLines(vmafLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .ToList();

        // 3 sampled windows on QSV + 1 software confirmation on the 3rd window.
        Assert.Equal(4, invocations.Count);

        // Window 0 starts at 0s (first frame 0) -> no -ss, trim=start_frame=0:end_frame=1000.
        Assert.DoesNotContain("-ss", invocations[0]);
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[0]));

        // Window 1 (start=80s -> frame 2000, pts=80.042):
        // candidate seek = 80.042 - 0.000 - 0.020 = 80.022
        // source seek    = 80.042 - 0.042 - 0.020 = 79.980
        Assert.Equal("80.022", ValueAfter(invocations[1], "-ss", 1));
        Assert.Equal("79.98", ValueAfter(invocations[1], "-ss", 2));
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[1]));
        Assert.DoesNotContain("metadata=", FilterGraph(invocations[1]));

        // Window 2 (start=160s -> frame 4000, pts=160.042) on QSV:
        Assert.Contains("-hwaccel", invocations[2]);
        Assert.Equal("160.022", ValueAfter(invocations[2], "-ss", 1));
        Assert.Equal("159.98", ValueAfter(invocations[2], "-ss", 2));
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[2]));

        // Software confirmation pass for Window 2 drops QSV flags AND keeps exact per-input seeks.
        Assert.DoesNotContain("-hwaccel", invocations[3]);
        Assert.DoesNotContain("hwdownload", FilterGraph(invocations[3]));
        Assert.Equal("160.022", ValueAfter(invocations[3], "-ss", 1));
        Assert.Equal("159.98", ValueAfter(invocations[3], "-ss", 2));
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[3]));
        Assert.DoesNotContain("metadata=", FilterGraph(invocations[3]));
    }

    [PosixTheory]
    [InlineData("non-mkv")]
    [InlineData("vfr")]
    [InlineData("vc1")]
    [InlineData("hdr")]
    [InlineData("timestamp-mismatch")]
    public async Task Ineligible_pairs_stay_on_sequential_decode_path(string scenario)
    {
        var source = Path.Combine(_root, scenario == "non-mkv" ? "Movie.mp4" : "Movie.mkv");
        var candidate = Path.Combine(_root, "Movie.out.mkv");
        File.WriteAllBytes(source, new byte[2048]);
        File.WriteAllBytes(candidate, new byte[1024]);

        var vmafLog = Path.Combine(_root, $"vmaf-{scenario}.jsonl");
        var ffprobe = WriteFakeFfprobe(
            sourcePath: source,
            candidatePath: candidate,
            sourceFormatName: scenario == "non-mkv" ? "mov,mp4,m4a,3gp,3g2,mj2" : "matroska,webm",
            candidateFormatName: "matroska,webm",
            sourceCodec: scenario == "vc1" ? "vc1" : "h264",
            candidateCodec: "hevc",
            sourceContainerStart: "0.000000",
            candidateContainerStart: "0.000000",
            sourceRate: scenario == "vfr" ? "30/1" : "25/1",
            sourceAvgRate: "25/1",
            candidateRate: "25/1",
            candidateAvgRate: "25/1",
            frameCount: 5_000,
            videoStartSeconds: 0.0,
            candidatePtsOffsetSeconds: scenario == "timestamp-mismatch" ? 0.001 : 0.0,
            hdrTransfer: scenario == "hdr" ? "smpte2084" : null);
        var ffmpeg = WriteFakeFfmpeg(vmafLog, failQsvOnThirdWindow: false);

        var service = CreateVerificationService(ffprobe, ffmpeg);
        var policy = VerificationPolicy.Default with
        {
            QualityGateEnabled = true,
            ClipVmafEnabled = true,
            MinimumVmafHarmonicMean = 85,
            MinimumVmafMin = 60,
            MinimumVmafCatastrophicMin = 30,
            AudioLoudnessGateEnabled = false,
            AudioClippingGateEnabled = false
        };
        var snapshot = new OriginalSnapshot(
            Path: source,
            SizeBytes: 2048,
            DurationSeconds: 200,
            AudioTrackCount: 0,
            SubtitleTrackCount: 0,
            IsHdr: scenario == "hdr",
            HdrConvertedToSdr: false,
            Kind: MediaKind.Video,
            VideoReencoded: true,
            ExpectedVideoCodec: "hevc",
            VmafModel: QualityScoreCommandBuilder.LegacyHdModelVersion);

        var outcome = await service.VerifyAsync(
            snapshot,
            candidate,
            policy,
            CancellationToken.None,
            vmafAcceleration: VmafAcceleration.None);

        Assert.True(outcome.Report.Passed, string.Join("; ", outcome.Report.Checks.Select(c => $"{c.Name}:{c.Outcome}:{c.Detail}")));

        var invocations = File.ReadAllLines(vmafLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .ToList();
        Assert.Equal(3, invocations.Count);

        // None of the three windows may use -ss; windows 1 and 2 must decode sequentially to start_frame.
        Assert.All(invocations, args => Assert.DoesNotContain("-ss", args));
        Assert.Contains("trim=start_frame=2000:end_frame=3000", FilterGraph(invocations[1]));
        Assert.Contains("trim=start_frame=4000:end_frame=5000", FilterGraph(invocations[2]));
    }

    private static VerificationService CreateVerificationService(string ffprobe, string ffmpeg) =>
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

    private string WriteFakeFfprobe(
        string sourcePath,
        string candidatePath,
        string sourceFormatName,
        string candidateFormatName,
        string sourceCodec,
        string candidateCodec,
        string sourceContainerStart,
        string candidateContainerStart,
        string sourceRate,
        string sourceAvgRate,
        string candidateRate,
        string candidateAvgRate,
        int frameCount,
        double videoStartSeconds,
        double candidatePtsOffsetSeconds,
        string? hdrTransfer)
    {
        var tool = Path.Combine(_root, "ffprobe-" + Guid.NewGuid().ToString("N")[..8]);
        var script = """
            import json, sys

            args = sys.argv[1:]
            target = args[-1]
            is_source = target == __SOURCE_PATH__

            if '-count_frames' in args:
                print(__FRAME_COUNT__)
                sys.exit(0)

            if 'packet=pts_time,dts_time,duration_time' in args:
                start = __VIDEO_START__
                offset = 0.0 if is_source else __CANDIDATE_PTS_OFFSET__
                # Emit in B-frame-reordered pairs so sorting is exercised too.
                lines = []
                for i in range(__FRAME_COUNT__):
                    pts = start + (i * 0.04) + (offset if i == 2500 else 0.0)
                    dts = start + (i * 0.04)
                    lines.append((pts, dts))
                for i in range(0, len(lines) - 1, 2):
                    p0, d0 = lines[i]
                    p1, d1 = lines[i + 1]
                    sys.stdout.write(f'{p1:.6f},{d0:.6f},0.040000\n')
                    sys.stdout.write(f'{p0:.6f},{d1:.6f},0.040000\n')
                sys.exit(0)

            fmt_name = __SOURCE_FORMAT__ if is_source else __CANDIDATE_FORMAT__
            codec = __SOURCE_CODEC__ if is_source else __CANDIDATE_CODEC__
            cstart = __SOURCE_CSTART__ if is_source else __CANDIDATE_CSTART__
            r_rate = __SOURCE_RATE__ if is_source else __CANDIDATE_RATE__
            avg_rate = __SOURCE_AVG_RATE__ if is_source else __CANDIDATE_AVG_RATE__
            transfer = __HDR_TRANSFER__

            stream = {
                'codec_type': 'video',
                'codec_name': codec,
                'profile': 'Main 10' if transfer else 'Main',
                'width': 1920,
                'height': 1080,
                'pix_fmt': 'yuv420p10le' if transfer else 'yuv420p',
                'r_frame_rate': r_rate,
                'avg_frame_rate': avg_rate,
                'start_time': __VIDEO_START_STR__,
                'duration': '200.000000',
            }
            if transfer:
                stream['color_transfer'] = transfer
                stream['color_primaries'] = 'bt2020'
                stream['color_space'] = 'bt2020nc'
            payload = {
                'streams': [stream],
                'format': {
                    'format_name': fmt_name,
                    'duration': '200.000000',
                    'start_time': cstart,
                }
            }
            print(json.dumps(payload))
            """
            .Replace("__SOURCE_PATH__", JsonSerializer.Serialize(sourcePath), StringComparison.Ordinal)
            .Replace("__FRAME_COUNT__", frameCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__VIDEO_START__", videoStartSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__CANDIDATE_PTS_OFFSET__", candidatePtsOffsetSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__SOURCE_FORMAT__", JsonSerializer.Serialize(sourceFormatName), StringComparison.Ordinal)
            .Replace("__CANDIDATE_FORMAT__", JsonSerializer.Serialize(candidateFormatName), StringComparison.Ordinal)
            .Replace("__SOURCE_CODEC__", JsonSerializer.Serialize(sourceCodec), StringComparison.Ordinal)
            .Replace("__CANDIDATE_CODEC__", JsonSerializer.Serialize(candidateCodec), StringComparison.Ordinal)
            .Replace("__SOURCE_CSTART__", JsonSerializer.Serialize(sourceContainerStart), StringComparison.Ordinal)
            .Replace("__CANDIDATE_CSTART__", JsonSerializer.Serialize(candidateContainerStart), StringComparison.Ordinal)
            .Replace("__SOURCE_RATE__", JsonSerializer.Serialize(sourceRate), StringComparison.Ordinal)
            .Replace("__SOURCE_AVG_RATE__", JsonSerializer.Serialize(sourceAvgRate), StringComparison.Ordinal)
            .Replace("__CANDIDATE_RATE__", JsonSerializer.Serialize(candidateRate), StringComparison.Ordinal)
            .Replace("__CANDIDATE_AVG_RATE__", JsonSerializer.Serialize(candidateAvgRate), StringComparison.Ordinal)
            .Replace("__HDR_TRANSFER__", hdrTransfer is null ? "None" : JsonSerializer.Serialize(hdrTransfer), StringComparison.Ordinal)
            .Replace("__VIDEO_START_STR__", JsonSerializer.Serialize(videoStartSeconds.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)), StringComparison.Ordinal);
        File.WriteAllText(tool, TestPython.Shebang + script + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return tool;
    }

    private string WriteFakeFfmpeg(string vmafLogPath, bool failQsvOnThirdWindow)
    {
        var tool = Path.Combine(_root, "ffmpeg-" + Guid.NewGuid().ToString("N")[..8]);
        var script = """
            import json, pathlib, re, sys

            args = sys.argv[1:]
            if '-lavfi' in args:
                graph = args[args.index('-lavfi') + 1]
                log_match = re.search(r'log_path=([^:]+)', graph)
                log_path = log_match.group(1).strip("'")
                log_file = pathlib.Path(__VMAF_LOG__)
                existing = log_file.read_text().splitlines() if log_file.exists() else []
                with log_file.open('a') as f:
                    f.write(json.dumps(args) + '\n')
                call_index = len(existing)
                fail_third = __FAIL_THIRD__
                score = 70.0 if (fail_third and call_index == 2 and '-hwaccel' in args) else 95.0
                payload = {
                    'frames': [{'frameNum': 0, 'metrics': {'vmaf': score}}, {'frameNum': 1, 'metrics': {'vmaf': score}}],
                    'pooled_metrics': {'vmaf': {'mean': score, 'harmonic_mean': score, 'min': score}}
                }
                pathlib.Path(log_path).write_text(json.dumps(payload))
                sys.stderr.write('frame=1000 time=00:00:40.00 speed=10x\n')
                sys.exit(0)

            if '-progress' in args:
                sys.stdout.write('frame=5000\nout_time=00:03:20.000000\ndrop_frames=0\ndup_frames=0\nprogress=end\n')
                sys.exit(0)

            sys.exit(0)
            """
            .Replace("__VMAF_LOG__", JsonSerializer.Serialize(vmafLogPath), StringComparison.Ordinal)
            .Replace("__FAIL_THIRD__", failQsvOnThirdWindow ? "True" : "False", StringComparison.Ordinal);
        File.WriteAllText(tool, TestPython.Shebang + script + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return tool;
    }

    private static string FilterGraph(string[] args) => args[Array.IndexOf(args, "-lavfi") + 1];

    private static string ValueAfter(string[] args, string option, int occurrence)
    {
        var seen = 0;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == option && ++seen == occurrence)
            {
                return args[i + 1];
            }
        }
        throw new InvalidOperationException($"Missing occurrence {occurrence} of {option}.");
    }
}
