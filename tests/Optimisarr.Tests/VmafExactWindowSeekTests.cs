using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class VmafExactWindowSeekTests
{
    private const double FilmRate = 24000d / 1001d;

    private static double[] MatroskaCfrTimestamps(int count, double frameRate, double startSeconds = 0)
    {
        var timestamps = new double[count];
        for (var i = 0; i < count; i++)
        {
            timestamps[i] = Math.Round(startSeconds + (i / frameRate), 3);
        }
        return timestamps;
    }

    private static VmafExactSeekEligibilityInput EligibleInput(
        int frameCount = 14_386,
        double frameRate = FilmRate,
        double videoStartSeconds = 0.042,
        double sourceContainerStartSeconds = 0.042,
        double candidateContainerStartSeconds = 0.0)
    {
        var pts = MatroskaCfrTimestamps(frameCount, frameRate, videoStartSeconds);
        return new VmafExactSeekEligibilityInput(
            SourcePath: "/media/Movie.mkv",
            CandidatePath: "/work/Movie.mkv",
            SourceContainer: "matroska,webm",
            CandidateContainer: "matroska,webm",
            SourceVideoCodec: "h264",
            CandidateVideoCodec: "hevc",
            SourceIsHdr: false,
            CandidateIsHdr: false,
            HdrConvertedToSdr: false,
            SourceIsDolbyVision: false,
            CandidateIsDolbyVision: false,
            SourceIsVariableFrameRate: false,
            CandidateIsVariableFrameRate: false,
            SourceContainerStartSeconds: sourceContainerStartSeconds,
            CandidateContainerStartSeconds: candidateContainerStartSeconds,
            ReferenceFrameRate: frameRate,
            CandidateFrameRate: frameRate,
            SourceDecodedFrameCount: frameCount,
            CandidateDecodedFrameCount: frameCount,
            SourceTimestampsMeasured: true,
            CandidateTimestampsMeasured: true,
            SourceNonMonotonicTimestampCount: 0,
            CandidateNonMonotonicTimestampCount: 0,
            SourceSortedPresentationTimestamps: pts,
            CandidateSortedPresentationTimestamps: (double[])pts.Clone());
    }

    [Fact]
    public void Eligible_cfr_mkv_pair_subtracts_each_container_start_and_seeks_half_a_frame_early()
    {
        // Regression case from #671: both video streams start at 42 ms with identical sorted PTS
        // across 14,386 frames, while the source container starts at 42 ms (no audio) and the
        // candidate container starts at 0 ms (audio starts before video).
        var input = EligibleInput(
            frameCount: 14_386,
            frameRate: FilmRate,
            videoStartSeconds: 0.042,
            sourceContainerStartSeconds: 0.042,
            candidateContainerStartSeconds: 0.0);
        var durationSeconds = 14_386 / FilmRate;

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);

        var seek = plan.ForWindow(startSeconds: 520, durationSeconds: 40, referenceDurationSeconds: durationSeconds);
        Assert.NotNull(seek);

        var expectedRange = VmafWindowPlanner.FrameRangeForWindow(520, 40, FilmRate, 14_386, durationSeconds);
        Assert.Equal(12_468, expectedRange.FirstFrame);
        Assert.Equal(expectedRange.FrameCount, seek.FrameCount);

        var firstPts = input.SourceSortedPresentationTimestamps![(int)expectedRange.FirstFrame];
        var halfFrame = 0.5 / FilmRate;
        Assert.Equal(Math.Round(firstPts - 0.042 - halfFrame, 6), seek.ReferenceSeekSeconds);
        Assert.Equal(Math.Round(firstPts - 0.0 - halfFrame, 6), seek.DistortedSeekSeconds);
        Assert.Equal(0.042, Math.Round(seek.DistortedSeekSeconds - seek.ReferenceSeekSeconds, 6));
    }

    [Fact]
    public void Both_containers_starting_at_the_same_nonzero_origin_both_subtract_it()
    {
        // With both containers starting at 42 ms, unadjusted seeks land one frame late on both sides.
        var input = EligibleInput(
            frameCount: 14_386,
            frameRate: FilmRate,
            videoStartSeconds: 0.042,
            sourceContainerStartSeconds: 0.042,
            candidateContainerStartSeconds: 0.042);
        var durationSeconds = 14_386 / FilmRate;

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);

        var seek = plan.ForWindow(520, 40, durationSeconds);
        Assert.NotNull(seek);

        var firstPts = input.SourceSortedPresentationTimestamps![12_468];
        var expected = Math.Round(firstPts - 0.042 - (0.5 / FilmRate), 6);
        Assert.Equal(expected, seek.ReferenceSeekSeconds);
        Assert.Equal(expected, seek.DistortedSeekSeconds);
    }

    [Fact]
    public void Negative_container_start_origin_such_as_opus_preskip_is_subtracted_accurately()
    {
        var input = EligibleInput(
            frameCount: 14_386,
            frameRate: FilmRate,
            videoStartSeconds: 0.042,
            sourceContainerStartSeconds: 0.042,
            candidateContainerStartSeconds: -0.080);
        var durationSeconds = 14_386 / FilmRate;

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);

        var seek = plan.ForWindow(520, 40, durationSeconds);
        Assert.NotNull(seek);

        var firstPts = input.SourceSortedPresentationTimestamps![12_468];
        var halfFrame = 0.5 / FilmRate;
        Assert.Equal(Math.Round(firstPts - 0.042 - halfFrame, 6), seek.ReferenceSeekSeconds);
        Assert.Equal(Math.Round(firstPts - (-0.080) - halfFrame, 6), seek.DistortedSeekSeconds);
    }

    [Fact]
    public void Fifty_fps_cfr_mkv_pair_computes_ten_millisecond_half_frame_preroll()
    {
        var input = EligibleInput(
            frameCount: 10_000,
            frameRate: 50,
            videoStartSeconds: 0.0,
            sourceContainerStartSeconds: 0.0,
            candidateContainerStartSeconds: 0.0);

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);

        var seek = plan.ForWindow(startSeconds: 100, durationSeconds: 40, referenceDurationSeconds: 200);
        Assert.NotNull(seek);
        Assert.Equal(2_000, seek.FrameCount);
        Assert.Equal(99.99, seek.ReferenceSeekSeconds);
        Assert.Equal(99.99, seek.DistortedSeekSeconds);
    }

    [Fact]
    public void Window_starting_at_frame_zero_produces_zero_seek_with_exact_frame_count()
    {
        // Videos between 151s and 199s have window 0 starting at 0s (first frame 0) while windows 1 and 2 seek.
        var input = EligibleInput(frameCount: 4_800, frameRate: 24, videoStartSeconds: 0.0,
            sourceContainerStartSeconds: 0.0, candidateContainerStartSeconds: 0.0);

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);

        var early = plan.ForWindow(startSeconds: 0, durationSeconds: 40, referenceDurationSeconds: 200);
        Assert.NotNull(early);
        Assert.Equal(0, early.ReferenceSeekSeconds);
        Assert.Equal(0, early.DistortedSeekSeconds);
        Assert.Equal(960, early.FrameCount);
    }

    [Theory]
    [InlineData("/media/Movie.mp4", "/work/Movie.mkv", "mov,mp4,m4a,3gp,3g2,mj2", "matroska,webm")]
    [InlineData("/media/Movie.mkv", "/work/Movie.mp4", "matroska,webm", "mov,mp4,m4a,3gp,3g2,mj2")]
    [InlineData("/media/Movie.webm", "/work/Movie.mkv", "matroska,webm", "matroska,webm")]
    [InlineData("/media/Movie.mkv", "/work/Movie.webm", "matroska,webm", "matroska,webm")]
    [InlineData("/media/Movie.mkv", "/work/Movie.mkv", "mov,mp4,m4a,3gp,3g2,mj2", "matroska,webm")]
    [InlineData("/media/Movie.mkv", "/work/Movie.mkv", null, "matroska,webm")]
    [InlineData("/media/Movie.mkv", "/work/Movie.mkv", "matroska,webm", null)]
    [InlineData("/media/Movie.avi", "/work/Movie.mkv", "avi", "matroska,webm")]
    [InlineData("/media/Movie.ts", "/work/Movie.mkv", "mpegts", "matroska,webm")]
    public void Non_mkv_containers_or_extensions_are_rejected(
        string sourcePath, string candidatePath, string? sourceContainer, string? candidateContainer)
    {
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourcePath = sourcePath,
            CandidatePath = candidatePath,
            SourceContainer = sourceContainer,
            CandidateContainer = candidateContainer
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Theory]
    [InlineData("vc1", "hevc")]
    [InlineData("VC1", "hevc")]
    [InlineData("vc-1", "hevc")]
    [InlineData("wmv3", "hevc")]
    [InlineData("h264", "vc1")]
    [InlineData("h264", "wmv3")]
    [InlineData(null, "hevc")]
    [InlineData("h264", "")]
    public void Vc1_and_unknown_video_codecs_are_rejected(string? sourceCodec, string? candidateCodec)
    {
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceVideoCodec = sourceCodec,
            CandidateVideoCodec = candidateCodec
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Theory]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, false, false, true, false)]
    [InlineData(false, false, false, false, true)]
    public void Hdr_tonemapped_and_dolby_vision_material_stays_on_sequential_path(
        bool sourceHdr, bool candidateHdr, bool hdrConverted, bool sourceDv, bool candidateDv)
    {
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceIsHdr = sourceHdr,
            CandidateIsHdr = candidateHdr,
            HdrConvertedToSdr = hdrConverted,
            SourceIsDolbyVision = sourceDv,
            CandidateIsDolbyVision = candidateDv
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    [InlineData(false, null)]
    [InlineData(true, true)]
    [InlineData(null, null)]
    public void Variable_or_unknown_frame_rate_flags_are_rejected(bool? sourceVfr, bool? candidateVfr)
    {
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceIsVariableFrameRate = sourceVfr,
            CandidateIsVariableFrameRate = candidateVfr
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Fact]
    public void Variable_frame_rate_timestamps_are_rejected_even_when_container_headers_claim_cfr()
    {
        // Matroska concatenated from 15 fps + 30 fps segments can report r_frame_rate == avg_frame_rate == 15/1.
        var pts = new double[120];
        var t = 0.0;
        for (var i = 0; i < 60; i++)
        {
            pts[i] = Math.Round(t, 3);
            t += 1.0 / 15.0;
        }
        for (var i = 60; i < 120; i++)
        {
            pts[i] = Math.Round(t, 3);
            t += 1.0 / 30.0;
        }

        var input = EligibleInput(frameCount: 120, frameRate: 15, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceSortedPresentationTimestamps = pts,
            CandidateSortedPresentationTimestamps = (double[])pts.Clone()
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(0.0005)]
    [InlineData(0.000001)]
    [InlineData(-0.000001)]
    public void Near_equal_or_rounded_timestamps_are_rejected_without_rounding(double deltaSeconds)
    {
        var input = EligibleInput(frameCount: 500, frameRate: FilmRate, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0);
        var candidatePts = input.CandidateSortedPresentationTimestamps!.ToArray();
        candidatePts[250] += deltaSeconds;

        Assert.Null(VmafExactSeekPlan.TryCreate(input with
        {
            CandidateSortedPresentationTimestamps = candidatePts
        }));
    }

    [Fact]
    public void Sub_millisecond_source_timestamps_against_millisecond_rounded_mkv_timestamps_are_rejected()
    {
        var sourcePts = Enumerable.Range(0, 500).Select(i => Math.Round(i / FilmRate, 6)).ToArray();
        var candidatePts = Enumerable.Range(0, 500).Select(i => Math.Round(i / FilmRate, 3)).ToArray();

        var input = EligibleInput(frameCount: 500, frameRate: FilmRate, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceSortedPresentationTimestamps = sourcePts,
            CandidateSortedPresentationTimestamps = candidatePts
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Fact]
    public void Duplicate_or_unsorted_or_missing_or_unequal_counts_are_rejected()
    {
        var baseInput = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0);

        // Unequal decoded frame counts
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { CandidateDecodedFrameCount = 499 }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { SourceDecodedFrameCount = null }));

        // Packet count != decoded frame count
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with
        {
            SourceSortedPresentationTimestamps = baseInput.SourceSortedPresentationTimestamps!.Take(499).ToArray(),
            CandidateSortedPresentationTimestamps = baseInput.CandidateSortedPresentationTimestamps!.Take(499).ToArray()
        }));

        // Missing timestamps
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { SourceSortedPresentationTimestamps = null }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { CandidateSortedPresentationTimestamps = null }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { SourceTimestampsMeasured = false }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { CandidateNonMonotonicTimestampCount = 1 }));

        // Duplicate timestamp
        var duplicate = baseInput.SourceSortedPresentationTimestamps!.ToArray();
        duplicate[100] = duplicate[99];
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with
        {
            SourceSortedPresentationTimestamps = duplicate,
            CandidateSortedPresentationTimestamps = (double[])duplicate.Clone()
        }));

        // Unsorted timestamp array
        var unsorted = baseInput.SourceSortedPresentationTimestamps!.ToArray();
        (unsorted[10], unsorted[11]) = (unsorted[11], unsorted[10]);
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with
        {
            SourceSortedPresentationTimestamps = unsorted,
            CandidateSortedPresentationTimestamps = (double[])unsorted.Clone()
        }));
    }

    [Theory]
    [InlineData(null, 0.0)]
    [InlineData(0.0, null)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.PositiveInfinity)]
    public void Unknown_or_nonfinite_container_start_origins_are_rejected(double? sourceStart, double? candidateStart)
    {
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0) with
        {
            SourceContainerStartSeconds = sourceStart,
            CandidateContainerStartSeconds = candidateStart
        };

        Assert.Null(VmafExactSeekPlan.TryCreate(input));
    }

    [Fact]
    public void Temporal_reference_filters_decimation_and_failed_probes_stay_on_sequential_path()
    {
        var baseInput = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 0, candidateContainerStartSeconds: 0);

        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { ReferenceDeinterlace = true }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { ReferenceDenoise = NoiseReduction.Light }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { ReferenceDecimation = new FrameRateDecimation(50, 25, 2) }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { SourceProbeSucceeded = false }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { CandidateProbeSucceeded = false }));
        Assert.Null(VmafExactSeekPlan.TryCreate(baseInput with { CandidateFrameRate = 30 }));
    }

    [Fact]
    public void Non_positive_adjusted_seek_for_nonzero_first_frame_falls_back_to_sequential()
    {
        // Abnormal container start after the target window start would yield a negative -ss.
        var input = EligibleInput(frameCount: 500, frameRate: 25, videoStartSeconds: 0,
            sourceContainerStartSeconds: 5.0, candidateContainerStartSeconds: 0.0);

        var plan = VmafExactSeekPlan.TryCreate(input);
        Assert.NotNull(plan);
        Assert.Null(plan.ForWindow(startSeconds: 2, durationSeconds: 4, referenceDurationSeconds: 20));
    }

    [Fact]
    public void Command_builder_emits_per_input_seeks_and_zero_based_exact_frame_trim()
    {
        var context = new QualityMeasurementContext(
            ReferenceWidth: 1920,
            ReferenceHeight: 1080,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 520,
            ReferenceDurationSeconds: 14_386 / FilmRate,
            DistortedStartSeconds: 520,
            MeasureDurationSeconds: 40,
            Acceleration: VmafAcceleration.Qsv,
            ReferenceFrameRate: FilmRate,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: "h264",
            ReferenceFrameCount: 14_386,
            ExactWindowSeek: new VmafExactWindowSeek(
                DistortedSeekSeconds: 520.041146,
                ReferenceSeekSeconds: 519.999146,
                FrameCount: 959));

        Assert.True(QualityScoreCommandBuilder.UsesAbsoluteFramePairing(context));
        Assert.True(QualityScoreCommandBuilder.UsesExactWindowSeek(context));

        var command = QualityScoreCommandBuilder.Build("/work/out.mkv", "/media/src.mkv", "/tmp/score.json", context, threads: 4);

        Assert.Equal("520.041146", ValueAfter(command.Arguments, "-ss", occurrence: 1));
        Assert.Equal("/work/out.mkv", ValueAfter(command.Arguments, "-i", occurrence: 1));
        Assert.Equal("519.999146", ValueAfter(command.Arguments, "-ss", occurrence: 2));
        Assert.Equal("/media/src.mkv", ValueAfter(command.Arguments, "-i", occurrence: 2));
        Assert.Equal("40", ValueAfter(command.Arguments, "-t", occurrence: 1));
        Assert.Equal(2, command.FilterGraph.Split("trim=start_frame=0:end_frame=959,settb=AVTB,setpts=N*41708").Length - 1);
        Assert.DoesNotContain("fps=", command.FilterGraph);
        Assert.Contains("exact-timestamp seek", command.Preprocessing);
        Assert.DoesNotContain("sequential decode", command.Preprocessing);

        // Software confirmation drops GPU flags while preserving the exact per-input seeks.
        var softwareContext = VmafSoftwareConfirmation.SoftwareContext(context);
        var softwareCommand = QualityScoreCommandBuilder.Build("/work/out.mkv", "/media/src.mkv", "/tmp/score.json", softwareContext, threads: 4);
        Assert.DoesNotContain("-hwaccel", softwareCommand.Arguments);
        Assert.DoesNotContain("hwdownload", softwareCommand.FilterGraph);
        Assert.Equal("520.041146", ValueAfter(softwareCommand.Arguments, "-ss", occurrence: 1));
        Assert.Equal("519.999146", ValueAfter(softwareCommand.Arguments, "-ss", occurrence: 2));
        Assert.Equal(2, softwareCommand.FilterGraph.Split("trim=start_frame=0:end_frame=959,settb=AVTB,setpts=N*41708").Length - 1);
    }

    [Fact]
    public void Command_builder_ignores_exact_seek_for_hdr_vc1_temporal_filters_or_mismatched_frame_count()
    {
        var validSeek = new VmafExactWindowSeek(117.99, 117.99, 2_000);
        var baseContext = new QualityMeasurementContext(
            ReferenceWidth: 1920,
            ReferenceHeight: 1080,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 118,
            ReferenceDurationSeconds: 200,
            DistortedStartSeconds: 118,
            MeasureDurationSeconds: 40,
            ReferenceFrameRate: 50,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: "h264",
            ReferenceFrameCount: 10_000,
            ExactWindowSeek: validSeek);

        foreach (var rejected in new[]
        {
            baseContext with { ReferenceIsHdr = true },
            baseContext with { HdrConvertedToSdr = true },
            baseContext with { ReferenceVideoCodec = "vc1" },
            baseContext with { ReferenceVideoCodec = "wmv3" },
            baseContext with { ReferenceVideoCodec = null },
            baseContext with { ReferenceDeinterlace = true },
            baseContext with { ReferenceDenoise = NoiseReduction.Light },
            baseContext with { ExactWindowSeek = validSeek with { FrameCount = 1_999 } },
            baseContext with { ExactWindowSeek = new VmafExactWindowSeek(0, 0, 2_000) },
            baseContext with { ExactWindowSeek = new VmafExactWindowSeek(-1, 117.99, 2_000) }
        })
        {
            Assert.False(QualityScoreCommandBuilder.UsesExactWindowSeek(rejected));
            var command = QualityScoreCommandBuilder.Build("/work/out.mkv", "/media/src.mkv", "/tmp/score.json", rejected, threads: 4);
            Assert.DoesNotContain("-ss", command.Arguments);
            Assert.Equal(2, command.FilterGraph.Split("trim=start_frame=5900:end_frame=7900,settb=AVTB,setpts=N*20000").Length - 1);
            Assert.Contains("sequential decode", command.Preprocessing);
        }
    }

    [Fact]
    public void Command_builder_emits_no_seek_flag_for_exact_seek_starting_at_frame_zero()
    {
        var context = new QualityMeasurementContext(
            ReferenceWidth: 1920,
            ReferenceHeight: 1080,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 0,
            ReferenceDurationSeconds: 180,
            DistortedStartSeconds: 0,
            MeasureDurationSeconds: 40,
            ReferenceFrameRate: 25,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion,
            ReferenceVideoCodec: "h264",
            ReferenceFrameCount: 4_500,
            ExactWindowSeek: new VmafExactWindowSeek(0, 0, 1_000));

        Assert.True(QualityScoreCommandBuilder.UsesExactWindowSeek(context));
        var command = QualityScoreCommandBuilder.Build("/work/out.mkv", "/media/src.mkv", "/tmp/score.json", context, threads: 4);
        Assert.DoesNotContain("-ss", command.Arguments);
        Assert.Equal(2, command.FilterGraph.Split("trim=start_frame=0:end_frame=1000,settb=AVTB,setpts=N*40000").Length - 1);
        Assert.Contains("exact-timestamp seek", command.Preprocessing);
    }

    [Fact]
    public void Command_builder_supports_vmaf_v1_ten_bit_cpu_path_with_exact_window_seek()
    {
        var context = new QualityMeasurementContext(
            ReferenceWidth: 1920,
            ReferenceHeight: 1080,
            ReferenceIsHdr: false,
            HdrConvertedToSdr: false,
            ReferenceStartSeconds: 520,
            ReferenceDurationSeconds: 14_386 / FilmRate,
            DistortedStartSeconds: 520,
            MeasureDurationSeconds: 40,
            Acceleration: VmafAcceleration.Qsv,
            ReferenceFrameRate: FilmRate,
            PairFramesByNumber: true,
            ModelVersion: QualityScoreCommandBuilder.HdModelVersion,
            EncodedVideo: new VmafEncodedVideo(1920, 1080, 10),
            ReferenceVideoCodec: "h264",
            ReferenceFrameCount: 14_386,
            ExactWindowSeek: new VmafExactWindowSeek(520.041146, 519.999146, 959));

        var command = QualityScoreCommandBuilder.Build("/work/out.mkv", "/media/src.mkv", "/tmp/score.json", context, threads: 4);

        Assert.DoesNotContain("-hwaccel", command.Arguments);
        Assert.Equal("520.041146", ValueAfter(command.Arguments, "-ss", occurrence: 1));
        Assert.Equal("519.999146", ValueAfter(command.Arguments, "-ss", occurrence: 2));
        Assert.Equal(2, command.FilterGraph.Split("trim=start_frame=0:end_frame=959,settb=AVTB,setpts=N*41708").Length - 1);
        Assert.Equal(2, command.FilterGraph.Split("format=yuv420p10le").Length - 1);
        Assert.Contains("vmaf_v1.0.16_3d0h\\:cambi.enc_width=1920", command.FilterGraph);
        Assert.Contains("exact-timestamp seek", command.Preprocessing);
    }

    private static string ValueAfter(IReadOnlyList<string> arguments, string option, int occurrence)
    {
        var seen = 0;
        for (var index = 0; index < arguments.Count - 1; index++)
        {
            if (arguments[index] == option && ++seen == occurrence)
            {
                return arguments[index + 1];
            }
        }

        throw new InvalidOperationException($"Missing occurrence {occurrence} of {option}.");
    }
}
