using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Optimisarr.Core.Library;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

/// <summary>
/// Real FFmpeg + libvmaf integration proof for #671: verifies ordered per-frame SHA-256 hashes
/// and exact per-frame VMAF scores (seek vs sequential decode-from-start) across mismatched GOP
/// layouts, AAC-primed MKVs, audio-before-video container-start offsets, 50 fps CFR, 4K CFR,
/// wrong Cues automatic fallback, H.264 intra-refresh sequential confirmation, and ineligible
/// non-MKV / VFR / HDR fixtures. Runs locally and in CI against pinned FFmpeg 9.1.
/// </summary>
public sealed class VmafExactWindowSeekFfmpegIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "optimisarr-vmaf-seek-ffmpeg-" + Guid.NewGuid().ToString("N"));

    private readonly MediaProbeService _probe = new("ffprobe");
    private readonly TimestampIntegrityCheck _timestamps = new("ffprobe", "ffmpeg");
    private readonly QualityScoreService _quality = new("ffmpeg");

    public VmafExactWindowSeekFfmpegIntegrationTests()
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

    [FfmpegVmafFact]
    public async Task Mismatched_keyframe_spacing_matches_sequential_frame_hashes_and_per_frame_vmaf()
    {
        var source = Path.Combine(_root, "source-gop24.mkv");
        var candidate = Path.Combine(_root, "candidate-gop60.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24000/1001:duration=10",
            "-c:v", "libx264", "-g", "24", "-bf", "2", "-crf", "18", "-pix_fmt", "yuv420p",
            source
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", source,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=60:bframes=4", "-crf", "26",
            candidate
        ]);

        await AssertExactSeekMatchesSequentialAsync(source, candidate, windowStartSeconds: 5, windowDurationSeconds: 3);
    }

    [FfmpegVmafFact]
    public async Task Aac_primed_and_audio_before_video_container_offsets_match_sequential_frame_hashes_and_per_frame_vmaf()
    {
        // Regression from #671:
        // 1. Both video streams start at 42 ms with identical sorted video PTS while containers
        //    start at 42 ms (video-only), 0 ms (AAC audio at 0), or -80 ms (audio before 0).
        // 2. AAC-primed MKVs at 23.976 fps and 50 fps where ffprobe 7.1 and ffmpeg 9.1 can disagree
        //    on format.start_time; -seek_timestamp 1 targets absolute stream PTS directly.
        var source42 = Path.Combine(_root, "source-42ms.mkv");
        var candidateAudioAtZero = Path.Combine(_root, "candidate-audio-0ms.mkv");
        var candidateNegativeStart = Path.Combine(_root, "candidate-audio-neg.mkv");
        var candidateBothAt42ms = Path.Combine(_root, "candidate-42ms.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24000/1001:duration=10",
            "-c:v", "libx264", "-g", "24", "-bf", "2", "-crf", "18", "-pix_fmt", "yuv420p",
            "-output_ts_offset", "0.042",
            source42
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-i", source42,
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=10",
            "-map", "0:v:0", "-map", "1:a:0",
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=60:bframes=4", "-crf", "26",
            "-c:a", "aac", "-copyts", "-avoid_negative_ts", "disabled",
            candidateAudioAtZero
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-i", source42,
            "-itsoffset", "-0.060",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=10",
            "-map", "0:v:0", "-map", "1:a:0",
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=50:bframes=3", "-crf", "26",
            "-c:a", "aac", "-copyts", "-avoid_negative_ts", "disabled",
            candidateNegativeStart
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-i", source42,
            "-map", "0:v:0",
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=60:bframes=4", "-crf", "26",
            "-copyts", "-avoid_negative_ts", "disabled",
            candidateBothAt42ms
        ]);

        var sourceProbe = await _probe.ProbeAsync(source42, CancellationToken.None);
        var zeroProbe = await _probe.ProbeAsync(candidateAudioAtZero, CancellationToken.None);
        var negativeProbe = await _probe.ProbeAsync(candidateNegativeStart, CancellationToken.None);
        var bothProbe = await _probe.ProbeAsync(candidateBothAt42ms, CancellationToken.None);

        Assert.Equal(0.042, sourceProbe.ContainerStartSeconds!.Value, precision: 3);
        Assert.Equal(0.0, zeroProbe.ContainerStartSeconds!.Value, precision: 3);
        Assert.True(negativeProbe.ContainerStartSeconds < -0.04, $"Expected negative container start, got {negativeProbe.ContainerStartSeconds}");
        Assert.Equal(0.042, bothProbe.ContainerStartSeconds!.Value, precision: 3);

        await AssertExactSeekMatchesSequentialAsync(source42, candidateAudioAtZero, windowStartSeconds: 5, windowDurationSeconds: 3);
        await AssertExactSeekMatchesSequentialAsync(source42, candidateNegativeStart, windowStartSeconds: 5, windowDurationSeconds: 3);
        await AssertExactSeekMatchesSequentialAsync(source42, candidateBothAt42ms, windowStartSeconds: 5, windowDurationSeconds: 3);

        // AAC-primed MKV pair at 23.976 fps and 50 fps (negative audio priming on 44.1 kHz AAC).
        foreach (var (rateArg, tag) in new[] { ("24000/1001", "23976"), ("50", "50fps") })
        {
            var aacSource = Path.Combine(_root, $"aac-primed-src-{tag}.mkv");
            var aacCandidate = Path.Combine(_root, $"aac-primed-out-{tag}.mkv");
            await RunFfmpegAsync([
                "-y", "-v", "error",
                "-f", "lavfi", "-i", $"testsrc2=size=160x90:rate={rateArg}:duration=8",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100:duration=8",
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "libx264", "-g", "24", "-bf", "2", "-crf", "18", "-pix_fmt", "yuv420p",
                "-c:a", "aac",
                aacSource
            ]);
            await RunFfmpegAsync([
                "-y", "-v", "error", "-i", aacSource,
                "-map", "0:v:0", "-map", "0:a:0",
                "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
                "-c:v", "libx265", "-x265-params", "log-level=error:keyint=60:bframes=4", "-crf", "26",
                "-c:a", "copy",
                aacCandidate
            ]);

            await AssertExactSeekMatchesSequentialAsync(aacSource, aacCandidate, windowStartSeconds: 4, windowDurationSeconds: 2);
        }
    }

    [FfmpegVmafFact]
    public async Task Wrong_cues_entry_is_caught_by_first_frame_pts_probe_and_falls_back_sequentially()
    {
        var goodSource = Path.Combine(_root, "cues-good-source.mkv");
        var corruptedSource = Path.Combine(_root, "cues-corrupted-source.mkv");
        var candidate = Path.Combine(_root, "cues-candidate.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24:duration=10",
            "-c:v", "libx264", "-g", "24", "-bf", "0", "-crf", "18", "-pix_fmt", "yuv420p",
            goodSource
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", goodSource,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=48", "-crf", "24",
            candidate
        ]);

        // Corrupt the CuePoint at t=4000ms (selected when seeking to 5.0 - 0.5/24 = 4.979167s)
        // to point to the t=8000ms cluster (72 frames late!).
        CorruptMatroskaCueClusterPosition(goodSource, corruptedSource, targetCueTimeMs: 4_000, redirectToCueTimeMs: 8_000);

        var sourceProbe = await _probe.ProbeAsync(corruptedSource, CancellationToken.None);
        var candidateProbe = await _probe.ProbeAsync(candidate, CancellationToken.None);
        var sourceTs = await _timestamps.CheckSourceAsync(corruptedSource, collectPresentationTimestamps: true, CancellationToken.None);
        var candidateTs = await _timestamps.CheckAsync(candidate, collectPresentationTimestamps: true, CancellationToken.None);
        var sourceFrames = await _timestamps.CountDecodedFramesAsync(corruptedSource, CancellationToken.None);
        var candidateFrames = await _timestamps.CountDecodedFramesAsync(candidate, CancellationToken.None);

        var plan = VmafExactSeekPlan.TryCreate(BuildEligibilityInput(
            corruptedSource, candidate, sourceProbe, candidateProbe, sourceTs, candidateTs, sourceFrames, candidateFrames));
        Assert.NotNull(plan);

        var duration = Math.Max(0, sourceTs.LastPresentationSeconds!.Value - (sourceProbe.VideoStartSeconds ?? 0));
        var seek = plan.ForWindow(startSeconds: 5, durationSeconds: 2, referenceDurationSeconds: duration);
        Assert.NotNull(seek);

        var baseContext = new QualityMeasurementContext(
            ReferenceWidth: sourceProbe.Width!.Value,
            ReferenceHeight: sourceProbe.Height!.Value,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 5,
            ReferenceDurationSeconds: duration,
            DistortedStartSeconds: 5,
            MeasureDurationSeconds: 2,
            ReferenceFrameRate: sourceProbe.VideoFrameRate,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: sourceProbe.VideoCodec,
            ReferenceFrameCount: sourceFrames);

        // First prove the raw unguarded exact-seek command silently produces a catastrophically wrong VMAF score.
        var unguardedLog = Path.Combine(_root, "cues-unguarded.json");
        var unguardedCmd = QualityScoreCommandBuilder.Build(candidate, corruptedSource, unguardedLog, baseContext with { ExactWindowSeek = seek }, threads: 2);
        await RunFfmpegAsync(unguardedCmd.Arguments);
        var unguardedScores = QualityScoreParser.Parse(await File.ReadAllTextAsync(unguardedLog));
        Assert.NotNull(unguardedScores);
        Assert.True(unguardedScores.VmafHarmonicMean < 30, $"Expected corrupted Cues seek to misalign frames, got {unguardedScores.VmafHarmonicMean}");

        // Now prove QualityScoreService catches the misaligned first-frame pts_time and recovers the exact sequential score.
        var sequential = await _quality.MeasureAsync(corruptedSource, candidate, baseContext, CancellationToken.None);
        var guarded = await _quality.MeasureAsync(corruptedSource, candidate, baseContext with { ExactWindowSeek = seek }, CancellationToken.None);

        Assert.True(sequential.Measured, sequential.Error);
        Assert.True(guarded.Measured, guarded.Error);
        Assert.False(guarded.UsedExactWindowSeek);
        Assert.Contains("sequential decode", guarded.Scores!.Preprocessing);
        Assert.True(guarded.Scores.VmafHarmonicMean > 90, $"Expected recovered VMAF > 90, got {guarded.Scores.VmafHarmonicMean}");
        Assert.Equal(sequential.Scores!.VmafHarmonicMean, guarded.Scores.VmafHarmonicMean);
        Assert.Equal(sequential.Scores.VmafMin, guarded.Scores.VmafMin);
        Assert.Equal(sequential.Scores.FrameCount, guarded.Scores.FrameCount);
    }

    [FfmpegVmafFact]
    public async Task H264_intra_refresh_degraded_seek_score_is_reconfirmed_sequentially_and_never_rejects_good_encode()
    {
        var source = Path.Combine(_root, "intra-refresh-src.mkv");
        var candidate = Path.Combine(_root, "intra-refresh-out.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=10",
            "-c:v", "libx264", "-g", "48", "-bf", "0", "-x264-params", "intra-refresh=1", "-crf", "18", "-pix_fmt", "yuv420p",
            source
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", source,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=48", "-crf", "22",
            candidate
        ]);

        var sourceProbe = await _probe.ProbeAsync(source, CancellationToken.None);
        var candidateProbe = await _probe.ProbeAsync(candidate, CancellationToken.None);
        var sourceTs = await _timestamps.CheckSourceAsync(source, collectPresentationTimestamps: true, CancellationToken.None);
        var candidateTs = await _timestamps.CheckAsync(candidate, collectPresentationTimestamps: true, CancellationToken.None);
        var sourceFrames = await _timestamps.CountDecodedFramesAsync(source, CancellationToken.None);
        var candidateFrames = await _timestamps.CountDecodedFramesAsync(candidate, CancellationToken.None);

        var plan = VmafExactSeekPlan.TryCreate(BuildEligibilityInput(
            source, candidate, sourceProbe, candidateProbe, sourceTs, candidateTs, sourceFrames, candidateFrames));
        Assert.NotNull(plan);

        var duration = Math.Max(0, sourceTs.LastPresentationSeconds!.Value - (sourceProbe.VideoStartSeconds ?? 0));
        var seek = plan.ForWindow(startSeconds: 5, durationSeconds: 2, referenceDurationSeconds: duration);
        Assert.NotNull(seek);

        var baseContext = new QualityMeasurementContext(
            ReferenceWidth: sourceProbe.Width!.Value,
            ReferenceHeight: sourceProbe.Height!.Value,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 5,
            ReferenceDurationSeconds: duration,
            DistortedStartSeconds: 5,
            MeasureDurationSeconds: 2,
            ReferenceFrameRate: sourceProbe.VideoFrameRate,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: sourceProbe.VideoCodec,
            ReferenceFrameCount: sourceFrames);

        var sequential = await _quality.MeasureAsync(source, candidate, baseContext, CancellationToken.None);
        var seekContext = baseContext with { ExactWindowSeek = seek };
        var seekResult = await _quality.MeasureAsync(source, candidate, seekContext, CancellationToken.None);

        Assert.True(sequential.Measured, sequential.Error);
        Assert.True(seekResult.Measured, seekResult.Error);
        Assert.True(seekResult.UsedExactWindowSeek);
        // Intra-refresh recovery degrades initial frames after a seek even when frame timestamps align.
        Assert.True(
            seekResult.Scores!.VmafMin < sequential.Scores!.VmafMin - 1.0,
            $"Expected intra-refresh seek min VMAF ({seekResult.Scores.VmafMin}) to be noticeably lower than sequential ({sequential.Scores.VmafMin}).");

        // Place the gate between the degraded seek score and the true sequential score.
        var threshold = (seekResult.Scores.VmafMin!.Value + sequential.Scores.VmafMin!.Value) / 2.0;
        var policy = VerificationPolicy.Default with
        {
            QualityGateEnabled = true,
            MinimumVmafHarmonicMean = Math.Min(sequential.Scores.VmafHarmonicMean!.Value - 0.5, 90),
            MinimumVmafMin = threshold,
            MinimumVmafCatastrophicMin = threshold
        };

        Assert.True(VmafSoftwareConfirmation.IsRequired(seekResult, policy));
        var confirmed = await VmafSoftwareConfirmation.ConfirmAsync(
            seekResult,
            policy,
            () => _quality.MeasureAsync(source, candidate, VmafSoftwareConfirmation.SoftwareContext(seekContext), CancellationToken.None));

        Assert.True(confirmed.Measured, confirmed.Error);
        Assert.False(confirmed.UsedExactWindowSeek);
        Assert.True(VmafSoftwareConfirmation.MeetsGate(confirmed.Scores!, policy));
        Assert.Equal(sequential.Scores.VmafHarmonicMean, confirmed.Scores!.VmafHarmonicMean);
        Assert.Equal(sequential.Scores.VmafMin, confirmed.Scores.VmafMin);
    }

    [FfmpegVmafFact]
    public async Task Fifty_fps_cfr_mkv_matches_sequential_frame_hashes_and_per_frame_vmaf()
    {
        var source = Path.Combine(_root, "source-50fps.mkv");
        var candidate = Path.Combine(_root, "candidate-50fps.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=50:duration=8",
            "-c:v", "libx264", "-g", "25", "-bf", "2", "-crf", "18", "-pix_fmt", "yuv420p",
            source
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", source,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=75:bframes=4", "-crf", "26",
            candidate
        ]);

        await AssertExactSeekMatchesSequentialAsync(source, candidate, windowStartSeconds: 4, windowDurationSeconds: 2);
    }

    [FfmpegVmafFact]
    public async Task Four_k_cfr_mkv_matches_sequential_frame_hashes_and_per_frame_vmaf()
    {
        var source = Path.Combine(_root, "source-4k.mkv");
        var candidate = Path.Combine(_root, "candidate-4k.mkv");

        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=24:duration=3",
            "-c:v", "libx264", "-preset", "ultrafast", "-g", "12", "-bf", "2", "-crf", "22", "-pix_fmt", "yuv420p",
            source
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", source,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error:keyint=24:bframes=3", "-crf", "28",
            candidate
        ]);

        await AssertExactSeekMatchesSequentialAsync(
            source,
            candidate,
            windowStartSeconds: 1,
            windowDurationSeconds: 1,
            modelVersion: QualityScoreCommandBuilder.LegacyUhdModelVersion);
    }

    [FfmpegVmafFact]
    public async Task Non_mkv_vfr_and_hdr_fixtures_stay_on_sequential_decode_path()
    {
        // 1. Non-MKV (.mp4 source -> .mkv output)
        var mp4Source = Path.Combine(_root, "source.mp4");
        var mp4Candidate = Path.Combine(_root, "candidate-from-mp4.mkv");
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24000/1001:duration=4",
            "-c:v", "libx264", "-g", "24", "-bf", "2", "-pix_fmt", "yuv420p",
            mp4Source
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", mp4Source,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=48", "-crf", "26",
            mp4Candidate
        ]);
        Assert.Null(await TryBuildExactSeekPlanAsync(mp4Source, mp4Candidate));

        // 2. VFR MKV (15 fps + 30 fps concatenated; Matroska headers still claim 15/1 CFR!)
        var seg15 = Path.Combine(_root, "vfr-15.mkv");
        var seg30 = Path.Combine(_root, "vfr-30.mkv");
        var concatList = Path.Combine(_root, "vfr-concat.txt");
        var vfrSource = Path.Combine(_root, "vfr-source.mkv");
        var vfrCandidate = Path.Combine(_root, "vfr-candidate.mkv");
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=15:duration=2",
            "-c:v", "libx264", "-g", "15", "-pix_fmt", "yuv420p",
            seg15
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=30:duration=2",
            "-c:v", "libx264", "-g", "30", "-pix_fmt", "yuv420p",
            seg30
        ]);
        await File.WriteAllTextAsync(concatList, $"file '{seg15}'\nfile '{seg30}'\n");
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "concat", "-safe", "0", "-i", concatList,
            "-c", "copy",
            vfrSource
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", vfrSource,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-x265-params", "log-level=error:keyint=30", "-crf", "26",
            vfrCandidate
        ]);
        Assert.Null(await TryBuildExactSeekPlanAsync(vfrSource, vfrCandidate));

        // 3. HDR10 MKV (smpte2084 transfer characteristics)
        var hdrSource = Path.Combine(_root, "hdr-source.mkv");
        var hdrCandidate = Path.Combine(_root, "hdr-candidate.mkv");
        await RunFfmpegAsync([
            "-y", "-v", "error",
            "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24:duration=4",
            "-c:v", "libx265", "-preset", "ultrafast",
            "-x265-params", "log-level=error:keyint=24:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc",
            "-pix_fmt", "yuv420p10le",
            hdrSource
        ]);
        await RunFfmpegAsync([
            "-y", "-v", "error", "-i", hdrSource,
            "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
            "-c:v", "libx265", "-preset", "ultrafast",
            "-x265-params", "log-level=error:keyint=48:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc",
            "-pix_fmt", "yuv420p10le",
            hdrCandidate
        ]);
        var hdrSourceProbe = await _probe.ProbeAsync(hdrSource, CancellationToken.None);
        Assert.True(hdrSourceProbe.IsHdr, "HDR10 fixture should be probed as HDR.");
        Assert.Null(await TryBuildExactSeekPlanAsync(hdrSource, hdrCandidate));
    }

    private static VmafExactSeekEligibilityInput BuildEligibilityInput(
        string source,
        string candidate,
        MediaProbeResult sourceProbe,
        MediaProbeResult candidateProbe,
        TimestampCheckResult sourceTs,
        TimestampCheckResult candidateTs,
        int? sourceFrames,
        int? candidateFrames) =>
        new(
            SourcePath: source,
            CandidatePath: candidate,
            SourceContainer: sourceProbe.Container,
            CandidateContainer: candidateProbe.Container,
            SourceVideoCodec: sourceProbe.VideoCodec,
            CandidateVideoCodec: candidateProbe.VideoCodec,
            SourceIsHdr: sourceProbe.IsHdr,
            CandidateIsHdr: candidateProbe.IsHdr,
            HdrConvertedToSdr: false,
            SourceIsDolbyVision: sourceProbe.IsDolbyVision,
            CandidateIsDolbyVision: candidateProbe.IsDolbyVision,
            SourceIsVariableFrameRate: sourceProbe.IsVariableFrameRate,
            CandidateIsVariableFrameRate: candidateProbe.IsVariableFrameRate,
            ReferenceFrameRate: sourceProbe.VideoFrameRate,
            CandidateFrameRate: candidateProbe.VideoFrameRate,
            SourceDecodedFrameCount: sourceFrames,
            CandidateDecodedFrameCount: candidateFrames,
            SourceTimestampsMeasured: sourceTs.Measured,
            CandidateTimestampsMeasured: candidateTs.Measured,
            SourceNonMonotonicTimestampCount: sourceTs.NonMonotonicCount,
            CandidateNonMonotonicTimestampCount: candidateTs.NonMonotonicCount,
            SourceSortedPresentationTimestamps: sourceTs.SortedPresentationTimestamps,
            CandidateSortedPresentationTimestamps: candidateTs.SortedPresentationTimestamps,
            SourceProbeSucceeded: sourceProbe.Success,
            CandidateProbeSucceeded: candidateProbe.Success);

    private async Task<VmafExactSeekPlan?> TryBuildExactSeekPlanAsync(string source, string candidate)
    {
        var sourceProbe = await _probe.ProbeAsync(source, CancellationToken.None);
        var candidateProbe = await _probe.ProbeAsync(candidate, CancellationToken.None);
        var sourceTs = await _timestamps.CheckSourceAsync(source, collectPresentationTimestamps: true, CancellationToken.None);
        var candidateTs = await _timestamps.CheckAsync(candidate, collectPresentationTimestamps: true, CancellationToken.None);
        var sourceFrames = await _timestamps.CountDecodedFramesAsync(source, CancellationToken.None);
        var candidateFrames = await _timestamps.CountDecodedFramesAsync(candidate, CancellationToken.None);

        return VmafExactSeekPlan.TryCreate(BuildEligibilityInput(
            source, candidate, sourceProbe, candidateProbe, sourceTs, candidateTs, sourceFrames, candidateFrames));
    }

    private async Task AssertExactSeekMatchesSequentialAsync(
        string source,
        string candidate,
        int windowStartSeconds,
        int windowDurationSeconds,
        string modelVersion = QualityScoreCommandBuilder.LegacyHdModelVersion)
    {
        var sourceProbe = await _probe.ProbeAsync(source, CancellationToken.None);
        var candidateProbe = await _probe.ProbeAsync(candidate, CancellationToken.None);
        var sourceTs = await _timestamps.CheckSourceAsync(source, collectPresentationTimestamps: true, CancellationToken.None);
        var candidateTs = await _timestamps.CheckAsync(candidate, collectPresentationTimestamps: true, CancellationToken.None);
        var sourceFrames = await _timestamps.CountDecodedFramesAsync(source, CancellationToken.None);
        var candidateFrames = await _timestamps.CountDecodedFramesAsync(candidate, CancellationToken.None);

        Assert.True(sourceProbe.Success, sourceProbe.Error);
        Assert.True(candidateProbe.Success, candidateProbe.Error);
        Assert.Equal(sourceFrames, candidateFrames);
        Assert.NotNull(sourceTs.SortedPresentationTimestamps);
        Assert.NotNull(candidateTs.SortedPresentationTimestamps);
        Assert.Equal(sourceTs.SortedPresentationTimestamps, candidateTs.SortedPresentationTimestamps);

        var plan = VmafExactSeekPlan.TryCreate(BuildEligibilityInput(
            source, candidate, sourceProbe, candidateProbe, sourceTs, candidateTs, sourceFrames, candidateFrames));
        Assert.NotNull(plan);

        var referenceDuration = Math.Max(0, sourceTs.LastPresentationSeconds!.Value - (sourceProbe.VideoStartSeconds ?? 0));
        var seek = plan.ForWindow(windowStartSeconds, windowDurationSeconds, referenceDuration);
        Assert.NotNull(seek);

        var range = VmafWindowPlanner.FrameRangeForWindow(
            windowStartSeconds,
            windowDurationSeconds,
            sourceProbe.VideoFrameRate!.Value,
            sourceFrames,
            referenceDuration);
        var step = (long)Math.Round(1_000_000 / sourceProbe.VideoFrameRate.Value);

        // 1. Prove ordered per-frame SHA-256 hashes match identically on BOTH inputs using -seek_timestamp 1.
        var seqSourceHashes = await ReadOrderedFrameHashesAsync(source, seekSeconds: null, range.FirstFrame, range.FrameCount, step);
        var seekSourceHashes = await ReadOrderedFrameHashesAsync(source, seekSeconds: seek.SeekSeconds, 0, seek.FrameCount, step);
        Assert.Equal((int)range.FrameCount, seqSourceHashes.Count);
        Assert.Equal(seqSourceHashes, seekSourceHashes);

        var seqCandidateHashes = await ReadOrderedFrameHashesAsync(candidate, seekSeconds: null, range.FirstFrame, range.FrameCount, step);
        var seekCandidateHashes = await ReadOrderedFrameHashesAsync(candidate, seekSeconds: seek.SeekSeconds, 0, seek.FrameCount, step);
        Assert.Equal((int)range.FrameCount, seqCandidateHashes.Count);
        Assert.Equal(seqCandidateHashes, seekCandidateHashes);

        // 2. Prove per-frame libvmaf JSON scores match identically between exact seek and sequential commands.
        var baseContext = new QualityMeasurementContext(
            ReferenceWidth: sourceProbe.Width!.Value,
            ReferenceHeight: sourceProbe.Height!.Value,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: windowStartSeconds,
            ReferenceDurationSeconds: referenceDuration,
            DistortedStartSeconds: windowStartSeconds,
            MeasureDurationSeconds: windowDurationSeconds,
            ReferenceFrameRate: sourceProbe.VideoFrameRate,
            PairFramesByNumber: true,
            ModelVersion: modelVersion,
            ReferenceVideoCodec: sourceProbe.VideoCodec,
            ReferenceFrameCount: sourceFrames);

        var seqLog = Path.Combine(_root, $"vmaf-seq-{Guid.NewGuid():N}.json");
        var seekLog = Path.Combine(_root, $"vmaf-seek-{Guid.NewGuid():N}.json");
        var threads = Math.Clamp(Environment.ProcessorCount, 1, 4);

        var seqCmd = QualityScoreCommandBuilder.Build(candidate, source, seqLog, baseContext, threads: threads);
        var seekCmd = QualityScoreCommandBuilder.Build(candidate, source, seekLog, baseContext with { ExactWindowSeek = seek }, threads: threads);
        Assert.DoesNotContain("-seek_timestamp", seqCmd.Arguments);
        Assert.DoesNotContain("-ss", seqCmd.Arguments);
        Assert.Contains("-seek_timestamp", seekCmd.Arguments);
        Assert.Contains("-ss", seekCmd.Arguments);

        await RunFfmpegAsync(seqCmd.Arguments);
        await RunFfmpegAsync(seekCmd.Arguments);

        var seqPerFrame = ReadPerFrameVmafScores(seqLog);
        var seekPerFrame = ReadPerFrameVmafScores(seekLog);
        Assert.Equal((int)range.FrameCount, seqPerFrame.Count);
        Assert.Equal(seqPerFrame, seekPerFrame);

        // 3. Prove QualityScoreService.MeasureAsync passes its first-frame pts_time landing check
        //    and returns exact-seek scores matching sequential decode.
        var seqMeasured = await _quality.MeasureAsync(source, candidate, baseContext, CancellationToken.None);
        var seekMeasured = await _quality.MeasureAsync(source, candidate, baseContext with { ExactWindowSeek = seek }, CancellationToken.None);

        Assert.True(seqMeasured.Measured, seqMeasured.Error);
        Assert.True(seekMeasured.Measured, seekMeasured.Error);
        Assert.False(seqMeasured.UsedExactWindowSeek);
        Assert.True(seekMeasured.UsedExactWindowSeek);
        Assert.Equal(seqMeasured.Scores!.FrameCount, seekMeasured.Scores!.FrameCount);
        Assert.Equal(seqMeasured.Scores.VmafMean, seekMeasured.Scores.VmafMean);
        Assert.Equal(seqMeasured.Scores.VmafHarmonicMean, seekMeasured.Scores.VmafHarmonicMean);
        Assert.Equal(seqMeasured.Scores.VmafMin, seekMeasured.Scores.VmafMin);
        Assert.Equal(seqMeasured.Scores.VmafFifthPercentile, seekMeasured.Scores.VmafFifthPercentile);
    }

    private static void CorruptMatroskaCueClusterPosition(
        string inputPath,
        string outputPath,
        long targetCueTimeMs,
        long redirectToCueTimeMs)
    {
        var data = File.ReadAllBytes(inputPath);
        ReadOnlySpan<byte> cuesId = [0x1C, 0x53, 0xBB, 0x6B];
        var cuesPos = data.AsSpan().LastIndexOf(cuesId);
        Assert.True(cuesPos >= 0, "Matroska Cues element not found.");

        var pos = cuesPos + 4;
        var cuesSize = ReadEbmlVint(data, ref pos);
        var cuesEnd = pos + (int)cuesSize;
        var entries = new Dictionary<long, (int Offset, int Length, ulong Value)>();

        while (pos < cuesEnd)
        {
            var elementId = ReadEbmlId(data, ref pos);
            var elementSize = (int)ReadEbmlVint(data, ref pos);
            var elementEnd = pos + elementSize;
            if (elementId == 0xBB) // CuePoint
            {
                var p = pos;
                long? cueTime = null;
                (int Offset, int Length, ulong Value)? clusterPos = null;
                while (p < elementEnd)
                {
                    var childId = ReadEbmlId(data, ref p);
                    var childSize = (int)ReadEbmlVint(data, ref p);
                    if (childId == 0xB3) // CueTime
                    {
                        cueTime = (long)ReadBigEndianUInt(data, p, childSize);
                    }
                    else if (childId == 0xB7) // CueTrackPositions
                    {
                        var tp = p;
                        var tpEnd = p + childSize;
                        while (tp < tpEnd)
                        {
                            var trackId = ReadEbmlId(data, ref tp);
                            var trackSize = (int)ReadEbmlVint(data, ref tp);
                            if (trackId == 0xF1) // CueClusterPosition
                            {
                                clusterPos = (tp, trackSize, ReadBigEndianUInt(data, tp, trackSize));
                            }
                            tp += trackSize;
                        }
                    }
                    p += childSize;
                }

                if (cueTime is { } t && clusterPos is { } cp)
                {
                    entries[t] = cp;
                }
            }
            pos = elementEnd;
        }

        Assert.True(entries.TryGetValue(targetCueTimeMs, out var target), $"CueTime {targetCueTimeMs}ms not found.");
        Assert.True(entries.TryGetValue(redirectToCueTimeMs, out var redirect), $"CueTime {redirectToCueTimeMs}ms not found.");
        WriteBigEndianUInt(data, target.Offset, target.Length, redirect.Value);
        File.WriteAllBytes(outputPath, data);
    }

    private static ulong ReadEbmlId(byte[] data, ref int pos)
    {
        var first = data[pos];
        var length = 1;
        var mask = 0x80;
        while ((first & mask) == 0)
        {
            mask >>= 1;
            length++;
        }
        ulong id = 0;
        for (var i = 0; i < length; i++)
        {
            id = (id << 8) | data[pos + i];
        }
        pos += length;
        return id;
    }

    private static ulong ReadEbmlVint(byte[] data, ref int pos)
    {
        var first = data[pos];
        var length = 1;
        var mask = 0x80;
        while ((first & mask) == 0)
        {
            mask >>= 1;
            length++;
        }
        ulong value = (ulong)(first & (mask - 1));
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | data[pos + i];
        }
        pos += length;
        return value;
    }

    private static ulong ReadBigEndianUInt(byte[] data, int offset, int length)
    {
        ulong value = 0;
        for (var i = 0; i < length; i++)
        {
            value = (value << 8) | data[offset + i];
        }
        return value;
    }

    private static void WriteBigEndianUInt(byte[] data, int offset, int length, ulong value)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            data[offset + i] = (byte)(value & 0xFF);
            value >>= 8;
        }
    }

    private static List<double> ReadPerFrameVmafScores(string jsonPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        return document.RootElement
            .GetProperty("frames")
            .EnumerateArray()
            .Select(frame => frame.GetProperty("metrics").GetProperty("vmaf").GetDouble())
            .ToList();
    }

    private static async Task<List<string>> ReadOrderedFrameHashesAsync(
        string path,
        double? seekSeconds,
        long startFrame,
        long frameCount,
        long stepMicroseconds)
    {
        var args = new List<string> { "-nostdin", "-v", "error" };
        if (seekSeconds is > 0)
        {
            args.Add("-seek_timestamp");
            args.Add("1");
            args.Add("-ss");
            args.Add(seekSeconds.Value.ToString("0.######", CultureInfo.InvariantCulture));
        }
        args.AddRange([
            "-i", path,
            "-map", "0:V:0",
            "-vf", FormattableString.Invariant(
                $"trim=start_frame={startFrame}:end_frame={startFrame + frameCount},settb=AVTB,setpts=N*{stepMicroseconds},format=yuv420p"),
            "-f", "framehash", "-hash", "sha256", "-"
        ]);
        var stdout = await RunFfmpegAsync(args);
        return stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(',')[^1].Trim())
            .ToList();
    }

    private static async Task<string> RunFfmpegAsync(IReadOnlyList<string> arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("ffmpeg")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"ffmpeg exited with code {process.ExitCode}: {stderr}");
        }
        return stdout;
    }
}
