using System.Globalization;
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
    public async Task Eligible_cfr_mkv_pair_uses_seek_timestamp_and_falls_back_sequentially_on_gate_miss()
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
            sourceContainerStart: "-0.023000",
            candidateContainerStart: "0.000000",
            sourceRate: "25/1",
            sourceAvgRate: "25/1",
            candidateRate: "25/1",
            candidateAvgRate: "25/1",
            frameCount: 5_000,
            videoStartSeconds: 0.042,
            candidatePtsOffsetSeconds: 0.0,
            hdrTransfer: null);
        // Fail the QSV exact-seek run on window 3 so VmafSoftwareConfirmation re-scores it sequentially on CPU.
        var ffmpeg = WriteFakeFfmpeg(vmafLog, mode: "fail-third-window");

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
        var qualityCheck = Assert.Single(outcome.Report.Checks, c => c.Name == "Perceptual quality (VMAF)");
        Assert.Contains("exact-timestamp seek with software sequential fallback", qualityCheck.Detail);

        var invocations = File.ReadAllLines(vmafLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .ToList();

        // 3 sampled windows on QSV + 1 sequential software confirmation on the 3rd window.
        Assert.Equal(4, invocations.Count);

        // Window 0 starts at 0s (first frame 0) -> no -seek_timestamp or -ss.
        Assert.DoesNotContain("-seek_timestamp", invocations[0]);
        Assert.DoesNotContain("-ss", invocations[0]);
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[0]));

        // Window 1 (start=80s -> frame 2000, pts=80.042):
        // Both inputs pass -seek_timestamp 1 -ss 80.022 (80.042 - 0.020), ignoring format.start_time=-0.023.
        Assert.Equal("1", ValueAfter(invocations[1], "-seek_timestamp", 1));
        Assert.Equal("80.022", ValueAfter(invocations[1], "-ss", 1));
        Assert.Equal("1", ValueAfter(invocations[1], "-seek_timestamp", 2));
        Assert.Equal("80.022", ValueAfter(invocations[1], "-ss", 2));
        Assert.Contains("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[1]));
        Assert.Contains("lavfi.optimisarr.seek.candidate", FilterGraph(invocations[1]));
        Assert.Contains("lavfi.optimisarr.seek.reference", FilterGraph(invocations[1]));

        // Window 2 (start=160s -> frame 4000, pts=160.042) on QSV:
        Assert.Contains("-hwaccel", invocations[2]);
        Assert.Equal("160.022", ValueAfter(invocations[2], "-ss", 1));
        Assert.Equal("160.022", ValueAfter(invocations[2], "-ss", 2));

        // Software confirmation pass for Window 2 drops QSV flags AND exact seeking -> sequential CPU from frame 0.
        Assert.DoesNotContain("-hwaccel", invocations[3]);
        Assert.DoesNotContain("-seek_timestamp", invocations[3]);
        Assert.DoesNotContain("-ss", invocations[3]);
        Assert.DoesNotContain("hwdownload", FilterGraph(invocations[3]));
        Assert.Contains("trim=start_frame=4000:end_frame=5000,settb=AVTB,setpts=N*40000", FilterGraph(invocations[3]));
    }

    [PosixFact]
    public async Task Cpu_exact_seek_window_that_misses_the_gate_is_reconfirmed_sequentially()
    {
        var source = Path.Combine(_root, "IntraRefresh.mkv");
        var candidate = Path.Combine(_root, "IntraRefresh.out.mkv");
        File.WriteAllBytes(source, new byte[2048]);
        File.WriteAllBytes(candidate, new byte[1024]);

        var vmafLog = Path.Combine(_root, "vmaf-cpu-confirm.jsonl");
        var ffprobe = WriteFakeFfprobe(
            sourcePath: source,
            candidatePath: candidate,
            sourceFormatName: "matroska,webm",
            candidateFormatName: "matroska,webm",
            sourceCodec: "h264",
            candidateCodec: "hevc",
            sourceContainerStart: "0.000000",
            candidateContainerStart: "0.000000",
            sourceRate: "25/1",
            sourceAvgRate: "25/1",
            candidateRate: "25/1",
            candidateAvgRate: "25/1",
            frameCount: 5_000,
            videoStartSeconds: 0.0,
            candidatePtsOffsetSeconds: 0.0,
            hdrTransfer: null);
        // On CPU, window 2 scores 70 on exact seek (e.g. intra-refresh) and 95 sequentially.
        var ffmpeg = WriteFakeFfmpeg(vmafLog, mode: "fail-third-window-cpu");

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
            vmafAcceleration: VmafAcceleration.None);

        Assert.True(outcome.Report.Passed, string.Join("; ", outcome.Report.Checks.Select(c => $"{c.Name}:{c.Outcome}:{c.Detail}")));
        var qualityCheck = Assert.Single(outcome.Report.Checks, c => c.Name == "Perceptual quality (VMAF)");
        Assert.Contains("exact-timestamp seek with sequential fallback", qualityCheck.Detail);

        var invocations = File.ReadAllLines(vmafLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .ToList();
        Assert.Equal(4, invocations.Count);
        Assert.Contains("-seek_timestamp", invocations[2]);
        Assert.DoesNotContain("-seek_timestamp", invocations[3]);
        Assert.DoesNotContain("-ss", invocations[3]);
        Assert.Contains("trim=start_frame=4000:end_frame=5000", FilterGraph(invocations[3]));
    }

    [PosixTheory]
    [InlineData("misaligned-landing")]
    [InlineData("missing-landing")]
    [InlineData("timeout")]
    public async Task Exact_seek_landing_mismatch_missing_telemetry_or_timeout_falls_back_sequentially(string mode)
    {
        var source = Path.Combine(_root, $"fallback-{mode}-src.mkv");
        var candidate = Path.Combine(_root, $"fallback-{mode}-out.mkv");
        File.WriteAllText(source, "source");
        File.WriteAllText(candidate, "candidate");

        var vmafLog = Path.Combine(_root, $"vmaf-{mode}.jsonl");
        var ffmpeg = WriteFakeFfmpeg(vmafLog, mode: mode);
        var quality = new QualityScoreService(ffmpeg, TimeSpan.FromMilliseconds(500));
        var context = new QualityMeasurementContext(
            ReferenceWidth: 1920,
            ReferenceHeight: 1080,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 80,
            ReferenceDurationSeconds: 200,
            DistortedStartSeconds: 80,
            MeasureDurationSeconds: 40,
            ReferenceFrameRate: 25,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: "h264",
            ReferenceFrameCount: 5_000,
            ExactWindowSeek: new VmafExactWindowSeek(
                FirstFrame: 2_000,
                FrameCount: 1_000,
                SeekSeconds: 79.98,
                ExpectedFirstFramePtsSeconds: 80.0));

        var result = await quality.MeasureAsync(source, candidate, context, CancellationToken.None);

        Assert.True(result.Measured, result.Error);
        Assert.False(result.UsedExactWindowSeek);
        Assert.Equal(95.0, result.Scores!.VmafHarmonicMean);
        Assert.Contains("sequential decode", result.Scores.Preprocessing);

        var invocations = File.ReadAllLines(vmafLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .ToList();
        Assert.Equal(2, invocations.Count);
        Assert.Contains("-seek_timestamp", invocations[0]);
        Assert.DoesNotContain("-seek_timestamp", invocations[1]);
        Assert.DoesNotContain("-ss", invocations[1]);
        Assert.Contains("trim=start_frame=2000:end_frame=3000", FilterGraph(invocations[1]));
    }

    [PosixTheory]
    [InlineData("non-mkv")]
    [InlineData("vfr")]
    [InlineData("vc1")]
    [InlineData("hdr")]
    [InlineData("timestamp-mismatch")]
    [InlineData("missing-source-pts")]
    public async Task Ineligible_pairs_stay_on_sequential_decode_path(string scenario)
    {
        var source = Path.Combine(_root, scenario == "non-mkv" ? "Movie.mp4" : $"Movie-{scenario}.mkv");
        var candidate = Path.Combine(_root, $"Movie-{scenario}.out.mkv");
        File.WriteAllBytes(source, new byte[2048]);
        File.WriteAllBytes(candidate, new byte[1024]);

        var vmafLog = Path.Combine(_root, $"vmaf-{scenario}.jsonl");
        var ffprobeLog = Path.Combine(_root, $"ffprobe-{scenario}.jsonl");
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
            hdrTransfer: scenario == "hdr" ? "smpte2084" : null,
            missingRawSourcePts: scenario == "missing-source-pts",
            invocationLogPath: ffprobeLog);
        var ffmpeg = WriteFakeFfmpeg(vmafLog, mode: "normal");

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

        // None of the three windows may use -seek_timestamp or -ss; windows 1 and 2 decode sequentially.
        Assert.All(invocations, args =>
        {
            Assert.DoesNotContain("-seek_timestamp", args);
            Assert.DoesNotContain("-ss", args);
        });
        Assert.Contains("trim=start_frame=2000:end_frame=3000", FilterGraph(invocations[1]));
        Assert.Contains("trim=start_frame=4000:end_frame=5000", FilterGraph(invocations[2]));

        // Obviously ineligible sources (non-MKV, HDR, VFR, VC-1) skip collecting source stored PTS,
        // so the source timestamp scan runs directly with +genpts in a single pass.
        if (scenario is "non-mkv" or "hdr" or "vfr" or "vc1")
        {
            var sourcePacketCalls = File.ReadAllLines(ffprobeLog)
                .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
                .Where(args => args.Contains("packet=pts_time,dts_time,duration_time") && args[^1] == source)
                .ToList();
            Assert.Single(sourcePacketCalls);
            Assert.Contains("+genpts", sourcePacketCalls[0]);
        }
    }

    [PosixFact]
    public async Task Short_videos_at_or_below_sampled_threshold_skip_collecting_stored_source_timestamps()
    {
        var source = Path.Combine(_root, "Short.mkv");
        var candidate = Path.Combine(_root, "Short.out.mkv");
        File.WriteAllBytes(source, new byte[2048]);
        File.WriteAllBytes(candidate, new byte[1024]);

        var vmafLog = Path.Combine(_root, "vmaf-short.jsonl");
        var ffprobeLog = Path.Combine(_root, "ffprobe-short.jsonl");
        var ffprobe = WriteFakeFfprobe(
            sourcePath: source,
            candidatePath: candidate,
            sourceFormatName: "matroska,webm",
            candidateFormatName: "matroska,webm",
            sourceCodec: "h264",
            candidateCodec: "hevc",
            sourceContainerStart: "0.000000",
            candidateContainerStart: "0.000000",
            sourceRate: "25/1",
            sourceAvgRate: "25/1",
            candidateRate: "25/1",
            candidateAvgRate: "25/1",
            frameCount: 2_500,
            videoStartSeconds: 0.0,
            candidatePtsOffsetSeconds: 0.0,
            hdrTransfer: null,
            durationSeconds: 100,
            invocationLogPath: ffprobeLog);
        var ffmpeg = WriteFakeFfmpeg(vmafLog, mode: "normal");

        var service = CreateVerificationService(ffprobe, ffmpeg);
        var policy = VerificationPolicy.Default with
        {
            QualityGateEnabled = true,
            ClipVmafEnabled = true,
            AudioLoudnessGateEnabled = false,
            AudioClippingGateEnabled = false
        };
        var snapshot = new OriginalSnapshot(
            Path: source,
            SizeBytes: 2048,
            DurationSeconds: 100,
            AudioTrackCount: 0,
            SubtitleTrackCount: 0,
            IsHdr: false,
            HdrConvertedToSdr: false,
            Kind: MediaKind.Video,
            VideoReencoded: true,
            ExpectedVideoCodec: "hevc",
            VmafModel: QualityScoreCommandBuilder.LegacyHdModelVersion);

        var outcome = await service.VerifyAsync(snapshot, candidate, policy, CancellationToken.None);
        Assert.True(outcome.Report.Passed, string.Join("; ", outcome.Report.Checks.Select(c => $"{c.Name}:{c.Outcome}:{c.Detail}")));

        var sourcePacketCalls = File.ReadAllLines(ffprobeLog)
            .Select(line => JsonSerializer.Deserialize<string[]>(line)!)
            .Where(args => args.Contains("packet=pts_time,dts_time,duration_time") && args[^1] == source)
            .ToList();
        Assert.Single(sourcePacketCalls);
        Assert.Contains("+genpts", sourcePacketCalls[0]);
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
        string? hdrTransfer,
        bool missingRawSourcePts = false,
        int durationSeconds = 200,
        string? invocationLogPath = null)
    {
        var tool = Path.Combine(_root, "ffprobe-" + Guid.NewGuid().ToString("N")[..8]);
        var script = """
            import json, pathlib, sys

            args = sys.argv[1:]
            log_file = __LOG_FILE__
            if log_file:
                with pathlib.Path(log_file).open('a') as f:
                    f.write(json.dumps(args) + '\n')

            target = args[-1]
            is_source = target == __SOURCE_PATH__

            if '-count_frames' in args:
                print(__FRAME_COUNT__)
                sys.exit(0)

            if 'packet=pts_time,dts_time,duration_time' in args:
                start = __VIDEO_START__
                offset = 0.0 if is_source else __CANDIDATE_PTS_OFFSET__
                has_genpts = '+genpts' in args
                omit_raw_pts = is_source and __MISSING_RAW_SOURCE_PTS__ and not has_genpts
                lines = []
                for i in range(__FRAME_COUNT__):
                    pts = start + (i * 0.04) + (offset if i == 2500 else 0.0)
                    dts = start + (i * 0.04)
                    lines.append((pts, dts))
                for i in range(0, len(lines) - 1, 2):
                    p0, d0 = lines[i]
                    p1, d1 = lines[i + 1]
                    p1_str = 'N/A' if (omit_raw_pts and i == 100) else f'{p1:.6f}'
                    sys.stdout.write(f'{p1_str},{d0:.6f},0.040000\n')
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
                'duration': __DURATION_STR__,
            }
            if transfer:
                stream['color_transfer'] = transfer
                stream['color_primaries'] = 'bt2020'
                stream['color_space'] = 'bt2020nc'
            payload = {
                'streams': [stream],
                'format': {
                    'format_name': fmt_name,
                    'duration': __DURATION_STR__,
                    'start_time': cstart,
                }
            }
            print(json.dumps(payload))
            """
            .Replace("__LOG_FILE__", invocationLogPath is null ? "None" : JsonSerializer.Serialize(invocationLogPath), StringComparison.Ordinal)
            .Replace("__SOURCE_PATH__", JsonSerializer.Serialize(sourcePath), StringComparison.Ordinal)
            .Replace("__FRAME_COUNT__", frameCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__VIDEO_START__", videoStartSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__CANDIDATE_PTS_OFFSET__", candidatePtsOffsetSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__MISSING_RAW_SOURCE_PTS__", missingRawSourcePts ? "True" : "False", StringComparison.Ordinal)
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
            .Replace("__VIDEO_START_STR__", JsonSerializer.Serialize(videoStartSeconds.ToString("0.000000", CultureInfo.InvariantCulture)), StringComparison.Ordinal)
            .Replace("__DURATION_STR__", JsonSerializer.Serialize($"{durationSeconds}.000000"), StringComparison.Ordinal);
        File.WriteAllText(tool, TestPython.Shebang + script + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return tool;
    }

    private string WriteFakeFfmpeg(string vmafLogPath, string mode)
    {
        var tool = Path.Combine(_root, "ffmpeg-" + Guid.NewGuid().ToString("N")[..8]);
        var script = """
            import json, pathlib, re, sys, time

            args = sys.argv[1:]
            mode = __MODE__
            if '-lavfi' in args:
                graph = args[args.index('-lavfi') + 1]
                log_match = re.search(r'log_path=([^:]+)', graph)
                log_path = log_match.group(1).strip("'")
                log_file = pathlib.Path(__VMAF_LOG__)
                existing = log_file.read_text().splitlines() if log_file.exists() else []
                with log_file.open('a') as f:
                    f.write(json.dumps(args) + '\n')
                call_index = len(existing)
                is_exact_seek = '-seek_timestamp' in args

                if mode == 'timeout' and is_exact_seek:
                    time.sleep(30)
                    sys.exit(0)

                if is_exact_seek and mode != 'missing-landing':
                    ref_pts = '3.520' if mode == 'misaligned-landing' else '0.020'
                    sys.stdout.write(f'frame:0    pts:20      pts_time:{ref_pts}\n')
                    sys.stdout.write('lavfi.optimisarr.seek.reference=1\n')
                    sys.stdout.flush()
                    sys.stderr.write('frame:0    pts:20      pts_time:0.020\n')
                    sys.stderr.write('lavfi.optimisarr.seek.candidate=1\n')
                    sys.stderr.flush()

                score = 95.0
                if mode == 'fail-third-window' and call_index == 2 and '-hwaccel' in args:
                    score = 70.0
                elif mode == 'fail-third-window-cpu' and call_index == 2 and is_exact_seek:
                    score = 70.0
                elif mode == 'misaligned-landing' and is_exact_seek:
                    score = 10.0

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
            .Replace("__MODE__", JsonSerializer.Serialize(mode), StringComparison.Ordinal);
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
