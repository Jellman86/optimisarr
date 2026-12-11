using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class VerificationEvaluatorTests
{
    // An audio output: decodes, keeps its audio and duration, is smaller, and has no video.
    private static VerificationInput HealthyAudio() => Healthy() with
    {
        Kind = MediaKind.Audio,
        OutputVideoCodec = null,
        OriginalSubtitleTrackCount = 0,
        OutputSubtitleTrackCount = 0
    };

    [Theory]
    [InlineData(400, 390)]
    [InlineData(400, 401)]
    [InlineData(400, null)]
    [InlineData(null, 400)]
    [InlineData(0, 0)]
    public void Required_picture_retention_rejects_lost_added_or_unmeasured_pictures(int? source, int? candidate)
    {
        var report = VerificationEvaluator.Evaluate(Healthy() with {
            RequireVideoFrameRetention = true, OriginalDecodedFrameCount = source, OutputDecodedFrameCount = candidate
        }, VerificationPolicy.Default);
        Assert.Contains(report.Checks, c => c.Name == "Picture retention" && c.Outcome == CheckOutcome.Failed);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Every_decoded_picture_passes_the_retention_check()
    {
        var report = VerificationEvaluator.Evaluate(Healthy() with {
            RequireVideoFrameRetention = true, OriginalDecodedFrameCount = 400, OutputDecodedFrameCount = 400
        }, VerificationPolicy.Default);
        Assert.True(report.Passed);
        Assert.Contains(report.Checks, c => c.Name == "Picture retention" && c.Detail.Contains("400"));
    }

    [Fact]
    public void Intentional_frame_rate_conversion_does_not_require_equal_picture_counts()
    {
        var report = VerificationEvaluator.Evaluate(Healthy() with {
            RequireVideoFrameRetention = true, OriginalDecodedFrameCount = 400, OutputDecodedFrameCount = 200,
            ExpectedFrameRate = 12, OutputFrameRate = 12
        }, VerificationPolicy.Default);
        Assert.DoesNotContain(report.Checks, c => c.Name == "Picture retention");
        Assert.True(report.Passed);
    }

    [Fact]
    public void An_audio_output_passes_without_a_video_stream_check()
    {
        var report = VerificationEvaluator.Evaluate(HealthyAudio(), VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.DoesNotContain(report.Checks, check => check.Name == "Video stream");
    }

    [Fact]
    public void An_audio_output_skips_the_video_only_integrity_gates()
    {
        // These fields would add video gates for a video job; for audio they must be ignored.
        var input = HealthyAudio() with
        {
            OriginalIsHdr = true,
            OutputVideoStartSeconds = 0,
            OutputAudioStartSeconds = 0,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 10
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        foreach (var name in new[] { "HDR signal", "A/V sync", "Tail integrity" })
        {
            Assert.DoesNotContain(report.Checks, check => check.Name == name);
        }
    }

    [Fact]
    public void Audio_packet_regressions_fail_when_measured()
    {
        var report = VerificationEvaluator.Evaluate(HealthyAudio() with {
            TimestampsMeasured = true, NonMonotonicTimestampCount = 1 }, VerificationPolicy.Default);
        Assert.Contains(report.Checks, check => check.Name == "Timestamp integrity" && check.Outcome == CheckOutcome.Failed);
    }

    // An image output: a smaller still that decodes, keeps its dimensions, and has no
    // duration, audio, or subtitle tracks to compare.
    private static VerificationInput HealthyImage() => Healthy() with
    {
        Kind = MediaKind.Image,
        OutputVideoCodec = "webp",
        ExpectedVideoCodec = "webp",
        OriginalDurationSeconds = null,
        OutputDurationSeconds = null,
        OriginalAudioTrackCount = 0,
        OutputAudioTrackCount = 0,
        OriginalSubtitleTrackCount = 0,
        OutputSubtitleTrackCount = 0,
        OriginalWidth = 4000,
        OriginalHeight = 3000,
        OutputWidth = 4000,
        OutputHeight = 3000,
        ImageQualityMeasured = true,
        ImageSsim = 0.99,
        ImageMetadataMeasured = true
    };

    [Fact]
    public void An_image_output_passes_with_a_picture_and_no_time_based_gates()
    {
        var report = VerificationEvaluator.Evaluate(HealthyImage(), VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Contains(report.Checks, check => check.Name == "Picture");
        // Duration and track-retention gates do not apply to a still.
        foreach (var name in new[] { "Duration", "Audio tracks", "Subtitle tracks", "Video stream" })
        {
            Assert.DoesNotContain(report.Checks, check => check.Name == name);
        }
    }

    [Fact]
    public void An_image_with_no_picture_stream_fails()
    {
        var input = HealthyImage() with { OutputVideoCodec = null };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Picture"));
    }

    [Theory]
    [InlineData("webp", "webp", true)]
    [InlineData("WEBP", "webp", true)]
    [InlineData("mjpeg", "mjpeg", true)]
    [InlineData("webp", "png", false)]
    [InlineData("mjpeg", "webp", false)]
    [InlineData("webp", null, false)]
    public void Image_format_is_verified_against_the_frozen_intent(string expected, string? actual, bool passes)
    {
        var report = VerificationEvaluator.Evaluate(HealthyImage() with
            { ExpectedVideoCodec = expected, OutputVideoCodec = actual }, VerificationPolicy.Default);
        Assert.Equal(passes, report.Passed);
        Assert.Equal(passes ? CheckOutcome.Passed : CheckOutcome.Failed, Outcome(report, "Image format"));
    }

    [Fact]
    public void An_image_shrunk_in_dimensions_fails_verification()
    {
        // No downscaling is performed yet, so a smaller output is a degenerate/corrupt encode.
        var input = HealthyImage() with { OutputWidth = 1, OutputHeight = 1 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Dimensions"));
    }

    [Fact]
    public void A_requested_image_downscale_passes_the_dimensions_gate()
    {
        // 4000x3000 capped to a 1920 long edge → 1920x1440, same 4:3 aspect.
        var input = HealthyImage() with
        {
            ImageDownscaleRequested = true,
            OutputWidth = 1920,
            OutputHeight = 1440
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Dimensions"));
    }

    [Fact]
    public void A_requested_downscale_that_changes_aspect_ratio_fails()
    {
        var input = HealthyImage() with
        {
            ImageDownscaleRequested = true,
            OutputWidth = 1920,
            OutputHeight = 1920 // 1:1 instead of the original 4:3 — stretched/cropped.
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Dimensions"));
    }

    [Fact]
    public void A_requested_downscale_must_not_enlarge_the_image()
    {
        var input = HealthyImage() with
        {
            ImageDownscaleRequested = true,
            OutputWidth = 8000,
            OutputHeight = 6000
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Dimensions"));
    }

    [Fact]
    public void An_unrequested_shrink_still_fails_even_with_a_preserved_aspect_ratio()
    {
        // No downscale requested, so any shrink is a degenerate encode — even at the right aspect.
        var input = HealthyImage() with { OutputWidth = 2000, OutputHeight = 1500 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Dimensions"));
    }

    [Fact]
    public void An_image_skips_the_video_and_audio_only_integrity_gates()
    {
        var input = HealthyImage() with
        {
            OriginalIsHdr = true,
            OutputVideoStartSeconds = 0,
            OutputAudioStartSeconds = 0,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 10
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        foreach (var name in new[] { "HDR signal", "A/V sync", "Timestamp integrity", "Tail integrity" })
        {
            Assert.DoesNotContain(report.Checks, check => check.Name == name);
        }
    }

    private static readonly VerificationPolicy ImageQualityGate =
        VerificationPolicy.Default with { ImageQualityGateEnabled = true, MinimumImageSsim = 0.95 };

    private const string ImageQualityCheck = "Image quality (SSIM)";

    private static readonly VerificationPolicy ImageMetadataGate =
        VerificationPolicy.Default with { ImageMetadataGateEnabled = true };

    private const string ImageMetadataCheck = "Image metadata (EXIF/ICC)";

    [Fact]
    public void Image_metadata_gate_is_absent_when_explicitly_disabled()
    {
        var policy = VerificationPolicy.Default with { ImageMetadataGateEnabled = false };
        var report = VerificationEvaluator.Evaluate(HealthyImage(), policy);

        Assert.DoesNotContain(report.Checks, check => check.Name == ImageMetadataCheck);
    }

    [Fact]
    public void Image_metadata_gate_is_a_still_only_gate()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), ImageMetadataGate);

        Assert.DoesNotContain(report.Checks, check => check.Name == ImageMetadataCheck);
    }

    [Fact]
    public void Image_metadata_gate_fails_closed_when_it_could_not_be_measured()
    {
        // The gate is enabled but exiftool produced nothing; fail rather than assume retention.
        var report = VerificationEvaluator.Evaluate(
            HealthyImage() with { ImageMetadataMeasured = false }, ImageMetadataGate);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_metadata_gate_passes_when_the_icc_profile_and_exif_are_retained()
    {
        var input = HealthyImage() with
        {
            ImageMetadataMeasured = true,
            OriginalHasIccProfile = true,
            OutputHasIccProfile = true,
            OriginalHasExif = true,
            OutputHasExif = true
        };

        var report = VerificationEvaluator.Evaluate(input, ImageMetadataGate);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_metadata_gate_passes_when_the_original_carried_no_metadata()
    {
        // Nothing to preserve, so dropping nothing is fine.
        var input = HealthyImage() with { ImageMetadataMeasured = true };

        var report = VerificationEvaluator.Evaluate(input, ImageMetadataGate);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_metadata_gate_fails_when_the_icc_profile_is_dropped()
    {
        var input = HealthyImage() with
        {
            ImageMetadataMeasured = true,
            OriginalHasIccProfile = true,
            OutputHasIccProfile = false
        };

        var report = VerificationEvaluator.Evaluate(input, ImageMetadataGate);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_metadata_gate_fails_when_exif_is_dropped()
    {
        var input = HealthyImage() with
        {
            ImageMetadataMeasured = true,
            OriginalHasExif = true,
            OutputHasExif = false
        };

        var report = VerificationEvaluator.Evaluate(input, ImageMetadataGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_metadata_gate_allows_metadata_the_output_gained()
    {
        // Optimisarr stamps its own Software marker, so the output can carry EXIF the source lacked.
        var input = HealthyImage() with
        {
            ImageMetadataMeasured = true,
            OriginalHasExif = false,
            OutputHasExif = true
        };

        var report = VerificationEvaluator.Evaluate(input, ImageMetadataGate);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ImageMetadataCheck));
    }

    [Fact]
    public void Image_quality_gate_is_absent_when_explicitly_disabled()
    {
        var policy = VerificationPolicy.Default with { ImageQualityGateEnabled = false };
        var report = VerificationEvaluator.Evaluate(HealthyImage(), policy);

        Assert.DoesNotContain(report.Checks, check => check.Name == ImageQualityCheck);
    }

    [Fact]
    public void Image_quality_gate_is_a_still_only_gate()
    {
        // Even with the gate enabled, a video/audio job must not grow an image SSIM check.
        var report = VerificationEvaluator.Evaluate(Healthy(), ImageQualityGate);

        Assert.DoesNotContain(report.Checks, check => check.Name == ImageQualityCheck);
    }

    [Fact]
    public void Image_quality_gate_passes_when_ssim_clears_the_floor()
    {
        var input = HealthyImage() with { ImageQualityMeasured = true, ImageSsim = 0.992 };

        var report = VerificationEvaluator.Evaluate(input, ImageQualityGate);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, ImageQualityCheck));
    }

    [Fact]
    public void Image_quality_gate_fails_when_ssim_is_below_the_floor()
    {
        var input = HealthyImage() with { ImageQualityMeasured = true, ImageSsim = 0.90 };

        var report = VerificationEvaluator.Evaluate(input, ImageQualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ImageQualityCheck));
    }

    [Fact]
    public void Image_quality_gate_fails_closed_when_ssim_could_not_be_measured()
    {
        var input = HealthyImage() with
        {
            ImageQualityMeasured = false,
            ImageQualityError = "ssim filter unavailable"
        };

        var report = VerificationEvaluator.Evaluate(input, ImageQualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ImageQualityCheck));
    }

    [Fact]
    public void An_audio_reencode_may_normalise_the_sample_rate_without_failing_fidelity()
    {
        // Opus always outputs 48 kHz; a 96 kHz lossless source dropping to 48 kHz is expected
        // for an audio re-encode and must not fail the fidelity gate.
        var input = HealthyAudio() with
        {
            OriginalMaxAudioChannels = 2,
            OutputMaxAudioChannels = 2,
            OriginalMaxAudioSampleRate = 96000,
            OutputMaxAudioSampleRate = 48000
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio fidelity"));
    }

    [Fact]
    public void A_video_job_still_fails_fidelity_on_a_dropped_sample_rate()
    {
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 6,
            OutputMaxAudioChannels = 6,
            OriginalMaxAudioSampleRate = 48000,
            OutputMaxAudioSampleRate = 44100
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio fidelity"));
    }

    [Fact]
    public void A_video_job_that_re_encoded_its_audio_may_normalise_the_sample_rate()
    {
        // When a video library opts into re-encoding its audio (e.g. to AAC/Opus), a sample-rate
        // change is intentional, exactly like an audio-only job — the fidelity gate must allow it.
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 6,
            OutputMaxAudioChannels = 6,
            OriginalMaxAudioSampleRate = 96000,
            OutputMaxAudioSampleRate = 48000,
            AudioReencoded = true
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio fidelity"));
    }

    [Fact]
    public void An_audio_output_that_loses_its_audio_tracks_fails()
    {
        var input = HealthyAudio() with { OutputAudioTrackCount = 0 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
        Assert.False(report.Passed);
    }

    // An MP4 output written with use_metadata_tags, a Matroska output that copied the cover in as a
    // video track, and every super-resolution output lost their cover art while every check passed (#598).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_video_output_that_drops_embedded_cover_art_fails(bool videoReencoded)
    {
        var input = Healthy() with
        {
            VideoReencoded = videoReencoded,
            OutputVideoCodec = videoReencoded ? "hevc" : "h264",
            OriginalAttachedPictureCount = 1,
            OutputAttachedPictureCount = 0
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Embedded artwork"));
        Assert.Contains("has 1 embedded cover picture(s); the output has 0", report.Checks.Single(c => c.Name == "Embedded artwork").Detail);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_video_output_that_keeps_its_cover_art_passes_the_artwork_check()
    {
        var input = Healthy() with { OriginalAttachedPictureCount = 2, OutputAttachedPictureCount = 2 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Embedded artwork"));
        Assert.True(report.Passed);
    }

    // ffprobe reads FFmpeg's rewritten or QuickTime-key copy of an MP4's tags as readily as the
    // source's own, so the copied tags are compared as boxes (#598).
    [Fact]
    public void A_video_whose_mp4_tags_were_copied_must_hold_the_sources_own()
    {
        var source = Mp4MovieTagReader.Read(new MusicTagBytes(Mp4TagFixtures.Video(Mp4TagFixtures.Box("udta",
            Mp4TagFixtures.ItunesMeta(Mp4TagFixtures.Text("©nam", "Film"), Mp4TagFixtures.Text("ldes", "Long"))))));
        var kept = Mp4MovieTagReader.Read(new MusicTagBytes(Mp4TagFixtures.Video(Mp4TagFixtures.Box("udta",
            Mp4TagFixtures.ItunesMeta(Mp4TagFixtures.Text("©nam", "Film"), Mp4TagFixtures.Text("ldes", "Long"),
                Mp4TagFixtures.Freeform("com.optimisarr", "optimisarr", "1.2.3"))))));
        var rewritten = Mp4MovieTagReader.Read(new MusicTagBytes(Mp4TagFixtures.Video(Mp4TagFixtures.Box("udta",
            Mp4TagFixtures.ItunesMeta(Mp4TagFixtures.Text("©nam", "Film"))))));

        var passed = VerificationEvaluator.Evaluate(Healthy() with { MovieTags = new Mp4MovieTagEvidence(source, kept) }, VerificationPolicy.Default);
        var failed = VerificationEvaluator.Evaluate(Healthy() with { MovieTags = new Mp4MovieTagEvidence(source, rewritten) }, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(passed, "Movie tags"));
        Assert.Equal(CheckOutcome.Failed, Outcome(failed, "Movie tags"));
        Assert.Equal("The file's tags lost ldes.", failed.Checks.Single(c => c.Name == "Movie tags").Detail);
        Assert.False(failed.Passed);
    }

    [Fact]
    public void A_video_whose_tags_were_not_copied_gets_no_movie_tag_check() =>
        Assert.DoesNotContain(VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default).Checks, c => c.Name == "Movie tags");

    [Fact]
    public void A_video_without_cover_art_gets_no_artwork_check()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, c => c.Name == "Embedded artwork");
    }

    [Fact]
    public void An_audio_output_that_loses_cover_art_fails()
    {
        var input = HealthyAudio() with
        {
            OriginalAttachedPictureCount = 1,
            OutputAttachedPictureCount = 0
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio metadata and artwork"));
    }

    [Fact]
    public void An_audio_output_that_loses_or_changes_a_source_tag_fails()
    {
        var input = HealthyAudio() with
        {
            OriginalFormatTags = new Dictionary<string, string> { ["ARTIST"] = "Example", ["album"] = "First" },
            OutputFormatTags = new Dictionary<string, string> { ["artist"] = "Example", ["album"] = "Second" }
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio metadata and artwork"));
    }

    [Fact]
    public void Audio_tag_aliases_and_regenerated_container_tags_are_handled_safely()
    {
        var input = HealthyAudio() with
        {
            OriginalAttachedPictureCount = 1,
            OutputAttachedPictureCount = 1,
            OriginalFormatTags = new Dictionary<string, string>
            {
                ["ALBUMARTIST"] = "Example",
                ["YEAR"] = "2026",
                ["encoder"] = "source encoder"
            },
            OutputFormatTags = new Dictionary<string, string>
            {
                ["album_artist"] = "Example",
                ["date"] = "2026",
                ["encoder"] = "Lavf"
            }
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio metadata and artwork"));
    }

    [Fact]
    public void iTunes_gapless_figures_are_technical_and_may_be_dropped_because_they_describe_the_old_length()
    {
        var input = HealthyAudio() with
        {
            OriginalFormatTags = new Dictionary<string, string> { ["title"] = "Track", ["iTunSMPB"] = " 00000000 00000840 000001C0 0000000000AC4400" },
            OutputFormatTags = new Dictionary<string, string> { ["title"] = "Track" },
        };

        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(input, VerificationPolicy.Default), "Audio metadata and artwork"));
    }
    // A converted output that passes every default gate: decodes cleanly, probes,
    // keeps duration and audio, and is meaningfully smaller than the original.
    // --- Intended resolution ------------------------------------------------------------------
    //
    // The stream-structure gate has always required output dimensions to equal the source's, and
    // its own failure message named "a resize policy" that did not exist. These give it one: when
    // an encode intended to produce a particular size, the gate checks the output against that
    // intent rather than against the source.

    // An upscaled DVD is judged against its stored pixels, and VMAF scales the candidate to the
    // reference's stored size whatever shape its pixels are, so neither the size check nor the
    // quality score notices an output that lost its pixel shape. This check does.

    [Fact]
    public void An_output_that_lost_the_sources_pixel_shape_fails_and_says_it_would_display_squashed()
    {
        var input = Healthy() with
        {
            RequirePixelShapeRetained = true,
            OriginalPixelAspect = new SampleAspectRatio(64, 45),
            OutputPixelAspect = null,
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        var failure = Assert.Single(report.Checks, c => c.Outcome == CheckOutcome.Failed);
        Assert.Equal("Picture shape", failure.Name);
        Assert.Contains("64:45", failure.Detail);
        Assert.Contains("1:1", failure.Detail);
    }

    [Theory]
    [InlineData(64, 45, 64, 45)]
    [InlineData(1280, 1281, 1, 1)]
    public void An_output_that_kept_the_pixel_shape_passes(int originalNumerator, int originalDenominator, int outputNumerator, int outputDenominator)
    {
        var input = Healthy() with
        {
            RequirePixelShapeRetained = true,
            OriginalPixelAspect = new SampleAspectRatio(originalNumerator, originalDenominator),
            OutputPixelAspect = new SampleAspectRatio(outputNumerator, outputDenominator),
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed, string.Join(" | ", report.Checks.Where(c => c.Outcome != CheckOutcome.Passed).Select(c => c.Detail)));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Picture shape"));
    }

    [Fact]
    public void Square_and_unspecified_pixels_are_the_same_shape()
    {
        var input = Healthy() with { RequirePixelShapeRetained = true, OriginalPixelAspect = null, OutputPixelAspect = new SampleAspectRatio(1, 1) };

        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(input, VerificationPolicy.Default), "Picture shape"));
    }

    [Fact]
    public void The_pixel_shape_is_judged_only_when_the_job_asks_for_it()
    {
        var input = Healthy() with { OriginalPixelAspect = new SampleAspectRatio(64, 45), OutputPixelAspect = null };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, c => c.Name == "Picture shape");
    }

    [Fact]
    public void An_output_at_the_intended_size_passes_the_structure_gate()
    {
        var input = Healthy() with
        {
            OriginalWidth = 1920, OriginalHeight = 1080,
            OutputWidth = 1280, OutputHeight = 720,
            ExpectedWidth = 1280, ExpectedHeight = 720
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed, string.Join(" | ", report.Checks.Where(c => c.Outcome != CheckOutcome.Passed).Select(c => c.Detail)));
    }

    [Fact]
    public void An_output_that_misses_the_intended_size_fails_and_names_what_was_intended()
    {
        // The encoder produced something other than what was asked for. Naming the intended size
        // is what makes the failure actionable; "changed from the source" would be true but useless.
        var input = Healthy() with
        {
            OriginalWidth = 1920, OriginalHeight = 1080,
            OutputWidth = 1282, OutputHeight = 720,
            ExpectedWidth = 1280, ExpectedHeight = 720
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        var failure = Assert.Single(report.Checks, c => c.Outcome == CheckOutcome.Failed);
        Assert.Contains("1280x720", failure.Detail);
        Assert.Contains("1282x720", failure.Detail);
    }

    [Fact]
    public void An_output_at_the_source_size_fails_when_a_downscale_was_intended()
    {
        // The scale filter was dropped somewhere — a hardware path that ignored it, say. The file
        // is fine as a file, but it is not the job that was asked for, and it must not be the one
        // that replaces the original under the belief that it is smaller.
        var input = Healthy() with
        {
            OriginalWidth = 1920, OriginalHeight = 1080,
            OutputWidth = 1920, OutputHeight = 1080,
            ExpectedWidth = 1280, ExpectedHeight = 720
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
    }

    [Fact]
    public void An_output_at_the_intended_frame_rate_passes_within_probe_rounding()
    {
        // ffprobe reports 29.97 as 30000/1001; the planner computed 59.94/2. Neither is wrong, and
        // the gate must not fail an encode over the fourth decimal place.
        var input = Healthy() with { ExpectedFrameRate = 29.97, OutputFrameRate = 30000.0 / 1001 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed, string.Join(" | ", report.Checks.Where(c => c.Outcome != CheckOutcome.Passed).Select(c => c.Detail)));
    }

    [Fact]
    public void An_output_at_the_source_rate_fails_when_a_decimation_was_intended()
    {
        // The fps filter was dropped somewhere. The file is fine as a file, but it is not the job
        // that was asked for, and the failure names what was intended so it is actionable.
        var input = Healthy() with { ExpectedFrameRate = 30, OutputFrameRate = 60 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        var failure = Assert.Single(report.Checks, c => c.Outcome == CheckOutcome.Failed);
        Assert.Contains("60 fps", failure.Detail);
        Assert.Contains("intended 30 fps", failure.Detail);
    }

    [Fact]
    public void An_unreadable_output_frame_rate_fails_when_a_decimation_was_intended()
    {
        // Not knowing is not passing: the gate exists to prove the decimation happened.
        var input = Healthy() with { ExpectedFrameRate = 30, OutputFrameRate = null };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
    }

    [Fact]
    public void Without_an_intended_frame_rate_the_rate_is_not_judged()
    {
        // Exactly as before this existed: a library with no cap never had its frame rate checked,
        // and a VFR source whose average rate drifts must keep passing.
        var input = Healthy() with { ExpectedFrameRate = null, OutputFrameRate = 24.5 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed, string.Join(" | ", report.Checks.Where(c => c.Outcome != CheckOutcome.Passed).Select(c => c.Detail)));
    }

    [Fact]
    public void An_intended_frame_rate_never_applies_to_a_copied_video_stream()
    {
        // A remux cannot drop frames, so a stray expectation must not fail a copied stream over
        // its rate. The codec fields match because a copy keeps the source codec.
        var input = Healthy() with
        {
            VideoReencoded = false,
            ExpectedVideoCodec = null,
            OutputVideoCodec = "h264",
            ExpectedFrameRate = 30,
            OutputFrameRate = 60
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, c => c.Outcome == CheckOutcome.Failed && c.Detail.Contains("frame rate"));
    }

    [Fact]
    public void Without_an_intended_size_the_gate_still_requires_the_source_size()
    {
        // No policy means no resize, exactly as before this existed. Every library that never sets
        // a downscale keeps the behaviour it always had.
        var input = Healthy() with
        {
            OriginalWidth = 1920, OriginalHeight = 1080,
            OutputWidth = 1280, OutputHeight = 720,
            ExpectedWidth = null, ExpectedHeight = null
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Contains(report.Checks, c => c.Outcome == CheckOutcome.Failed && c.Detail.Contains("without a resize policy"));
    }

    [Fact]
    public void An_intended_size_never_applies_to_a_copied_video_stream()
    {
        // A remux cannot resize. If an intended size somehow reaches a copy job, the safe reading
        // is that the stream must be untouched — not that a size change is now acceptable.
        var input = Healthy() with
        {
            VideoReencoded = false,
            OriginalWidth = 1920, OriginalHeight = 1080,
            OutputWidth = 1280, OutputHeight = 720,
            ExpectedWidth = 1280, ExpectedHeight = 720
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
    }

    // --- Silence trimmed from a music file's start and end ---------------------------------

    private static readonly AudioTrimPlan Trim = new(StartSample: 121_252, EndSample: 474_075, SampleRate: 44_100, SourceSeconds: 13.7, ThresholdDb: -60);

    private static VerificationInput Trimmed(double output, double leading = 0.25, double trailing = 0.25,
        double? lenientLeading = null, double? lenientTrailing = null) => HealthyAudio() with
    {
        OriginalDurationSeconds = 13.7, OriginalAudioLastPresentationSeconds = 13.7, OutputDurationSeconds = output,
        SilenceTrim = Trim,
        OutputEdgeSilence = new TrimmedEdges(new EdgeSilence(leading, trailing),
            new EdgeSilence(lenientLeading ?? leading, lenientTrailing ?? trailing)),
    };

    [Fact]
    public void A_trimmed_file_is_judged_against_the_length_it_was_meant_to_keep()
    {
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds + 0.03), VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Contains("after trimming", report.Checks.Single(c => c.Name == "Duration").Detail);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Silence trimmed"));
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(0.5)]
    public void Cutting_more_or_less_than_planned_fails_the_trim_check(double off)
    {
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds + off), VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Silence trimmed"));
    }

    [Fact]
    public void A_cut_that_stopped_short_keeps_too_much_silence_and_fails()
    {
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds, leading: 1.2), VerificationPolicy.Default);

        Assert.Contains("stopped short", report.Checks.Single(c => c.Name == "Silence trimmed").Detail);
    }

    [Fact]
    public void A_cut_that_reached_into_the_music_keeps_too_little_silence_and_fails_even_at_the_right_length()
    {
        // The right length, but the window moved: the start lost its padding and the end has it twice
        // over, or a start-only trim simply begins on music.
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds, leading: 0, trailing: 0.3), VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Silence trimmed"));
        Assert.Contains("reached into the music", report.Checks.Single(c => c.Name == "Silence trimmed").Detail);
    }

    [Fact]
    public void Lossy_noise_in_the_kept_padding_is_forgiven_by_the_lenient_measurement()
    {
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds, leading: 0.05, lenientLeading: 0.24), VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Silence trimmed"));
    }

    [Fact]
    public void A_trim_whose_output_silence_was_not_measured_cannot_pass()
    {
        var report = VerificationEvaluator.Evaluate(Trimmed(Trim.KeptSeconds) with { OutputEdgeSilence = null }, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Silence trimmed"));
    }

    // --- A trim-only file keeps the source's own audio between its cuts ------------------------

    [Fact]
    public void A_lossless_trim_passes_only_when_it_decodes_to_exactly_the_kept_source_samples()
    {
        var same = Trimmed(Trim.KeptSeconds) with
        {
            KeptAudio = new KeptAudioEvidence(AudioTrimOnlyMethod.LosslessReencode, SourceDecodedDigest: "ab", OutputDecodedDigest: "ab"),
        };

        Assert.True(VerificationEvaluator.Evaluate(same, VerificationPolicy.Default).Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(same, VerificationPolicy.Default), "Kept audio unchanged"));
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(
            same with { KeptAudio = same.KeptAudio! with { OutputDecodedDigest = "cd" } }, VerificationPolicy.Default), "Kept audio unchanged"));
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(
            same with { KeptAudio = same.KeptAudio! with { SourceDecodedDigest = null } }, VerificationPolicy.Default), "Kept audio unchanged"));
    }

    [Fact]
    public void A_copied_trim_passes_only_when_its_packets_are_an_unbroken_run_of_the_source()
    {
        var copied = Trimmed(Trim.KeptSeconds) with
        {
            KeptAudio = new KeptAudioEvidence(AudioTrimOnlyMethod.StreamCopy,
                SourcePacketDigests: ["a", "b", "c", "d"], OutputPacketDigests: ["b", "c"]),
        };

        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(copied, VerificationPolicy.Default), "Kept audio unchanged"));
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(
            copied with { KeptAudio = copied.KeptAudio! with { OutputPacketDigests = ["b", "x"] } }, VerificationPolicy.Default), "Kept audio unchanged"));
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(
            copied with { KeptAudio = copied.KeptAudio! with { OutputPacketDigests = null } }, VerificationPolicy.Default), "Kept audio unchanged"));
    }

    [Fact]
    public void A_trim_only_file_passes_only_when_its_tags_were_read_and_every_one_is_unchanged()
    {
        static MusicTagRead Id3(params MusicTag[] tags) => MusicTagRead.Read(new MusicTagSet(MusicTagLayout.Id3, tags, 3));
        var kept = Trimmed(Trim.KeptSeconds) with
        {
            TagsKept = new TagsKeptEvidence(Id3(new MusicTag("TIT2", ["T"]), new MusicTag("POPM", ["abc"])), Id3(new MusicTag("TIT2", ["T"]), new MusicTag("POPM", ["abc"]))),
        };

        Assert.True(VerificationEvaluator.Evaluate(kept, VerificationPolicy.Default).Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(kept, VerificationPolicy.Default), VerificationEvaluator.TagsKeptCheckName));

        // The ffprobe view of the tags is unchanged, which is exactly what a lost POPM looks like there.
        var lost = kept with { TagsKept = kept.TagsKept! with { Output = Id3(new MusicTag("TIT2", ["T"])) } };
        var lostReport = VerificationEvaluator.Evaluate(lost, VerificationPolicy.Default);
        Assert.False(lostReport.Passed);
        Assert.Equal("The tags lost POPM.", lostReport.Checks.Single(c => c.Name == VerificationEvaluator.TagsKeptCheckName).Detail);

        foreach (var unread in new[] { new TagsKeptEvidence(null, null), kept.TagsKept! with { Output = MusicTagRead.Unreadable("an APE tag") } })
            Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(kept with { TagsKept = unread }, VerificationPolicy.Default),
                VerificationEvaluator.TagsKeptCheckName));
    }

    [Fact]
    public void An_mp3_length_tag_is_technical_and_may_be_cleared_because_it_describes_the_old_length()
    {
        var input = HealthyAudio() with
        {
            OriginalFormatTags = new Dictionary<string, string> { ["title"] = "Track", ["TLEN"] = "183000" },
            OutputFormatTags = new Dictionary<string, string> { ["title"] = "Track" },
        };

        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(input, VerificationPolicy.Default), "Audio metadata and artwork"));
    }

    [Fact]
    public void An_untrimmed_file_has_no_trim_check_and_keeps_its_plain_length_check()
    {
        var report = VerificationEvaluator.Evaluate(HealthyAudio(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, c => c.Name == "Silence trimmed");
        Assert.DoesNotContain(report.Checks, c => c.Name == "Kept audio unchanged");
        Assert.DoesNotContain(report.Checks, c => c.Name == VerificationEvaluator.TagsKeptCheckName);
        Assert.StartsWith("Original 3600s", report.Checks.Single(c => c.Name == "Duration").Detail);
    }

    private static VerificationInput Healthy() => new(
        DecodeSucceeded: true,
        DecodeError: null,
        DecodeErrorCount: 0,
        OutputProbeSucceeded: true,
        OutputProbeError: null,
        OutputVideoCodec: "hevc",
        OriginalSizeBytes: 1_000_000_000,
        OutputSizeBytes: 600_000_000,
        OriginalDurationSeconds: 3600,
        OutputDurationSeconds: 3600,
        OriginalAudioLastPresentationSeconds: 3600,
        OriginalAudioTrackCount: 2,
        OutputAudioTrackCount: 2,
        OriginalSubtitleTrackCount: 1,
        OutputSubtitleTrackCount: 1,
        OriginalWidth: 1920,
        OriginalHeight: 1080,
        OutputWidth: 1920,
        OutputHeight: 1080,
        OriginalVideoCodec: "h264",
        ExpectedVideoCodec: "hevc",
        OriginalPixelFormat: "yuv420p",
        OutputPixelFormat: "yuv420p",
        OriginalBitsPerRawSample: 8,
        OutputBitsPerRawSample: 8,
        OriginalVideoProfile: "High",
        OutputVideoProfile: "Main",
        QualityMeasured: true,
        QualityScores: new QualityScores(
            95.0, 94.5, 88.0, 45.0, 0.99,
            VmafFifthPercentile: 90.0, FrameCount: 2400));

    private static CheckOutcome Outcome(VerificationReport report, string name) =>
        report.Checks.Single(check => check.Name == name).Outcome;

    [Fact]
    public void A_healthy_output_passes_every_check()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.All(report.Checks, check => Assert.Equal(CheckOutcome.Passed, check.Outcome));
    }

    [Fact]
    public void Measure_only_vmaf_is_retained_as_evidence_without_becoming_a_gate()
    {
        var input = Healthy() with
        {
            QualityScores = new QualityScores(
                82.5, 80.5, 42, null, null,
                ModelVersion: "vmaf_v0.6.1",
                VmafFifthPercentile: 65,
                FrameCount: 288)
        };

        var report = VerificationEvaluator.Evaluate(
            input,
            VerificationPolicy.Default with { MeasureVmaf = true });

        Assert.True(report.Passed);
        Assert.DoesNotContain(report.Checks, check => check.Name == "Perceptual quality (VMAF)");
        Assert.True(report.Vmaf?.Measured);
        Assert.Equal(80.5, report.Vmaf?.Scores?.VmafHarmonicMean);
        Assert.Equal(42, report.Vmaf?.Scores?.VmafMin);
    }

    [Fact]
    public void Decode_failure_fails_verification()
    {
        var input = Healthy() with { DecodeSucceeded = false, DecodeError = "corrupt frame" };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Decode health"));
    }

    [Fact]
    public void Unreadable_output_fails_verification()
    {
        var input = Healthy() with { OutputProbeSucceeded = false, OutputProbeError = "invalid data" };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Output readable"));
        Assert.False(report.Passed);
    }

    [Fact]
    public void Missing_video_stream_fails_verification()
    {
        var input = Healthy() with { OutputVideoCodec = null };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video stream"));
    }

    [Fact]
    public void Unexpected_output_video_codec_fails_structural_verification()
    {
        var report = VerificationEvaluator.Evaluate(
            Healthy() with { OutputVideoCodec = "h264" }, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Unrequested_video_resolution_change_fails()
    {
        var report = VerificationEvaluator.Evaluate(
            Healthy() with { OutputWidth = 1280, OutputHeight = 720 }, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Video_bit_depth_reduction_fails()
    {
        var input = Healthy() with
        {
            OriginalPixelFormat = "yuv420p10le",
            OriginalBitsPerRawSample = 10,
            OutputPixelFormat = "yuv420p",
            OutputBitsPerRawSample = 8
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Theory]
    [InlineData("hevc", "Rext", "yuv420p12le", "yuv420p12le", null, CheckOutcome.Passed)]
    [InlineData("hevc", "Main", "yuv420p12le", "yuv420p12le", null, CheckOutcome.Failed)]
    [InlineData("h264", "Rext", "yuv420p12le", "yuv420p12le", null, CheckOutcome.Failed)]
    [InlineData("hevc", "Rext", "yuv420p12le", "yuv420p10le", null, CheckOutcome.Failed)]
    [InlineData("hevc", "Rext", "yuv420p12le", "yuv420p10le", 12, CheckOutcome.Failed)]
    [InlineData("hevc", "Rext", "yuv444p12le", "yuv420p12le", null, CheckOutcome.Failed)]
    public void Hevc_range_extensions_profile_is_valid_for_preserved_12_bit_video(
        string codec, string profile, string sourcePixelFormat, string outputPixelFormat,
        int? outputBitsPerRawSample, CheckOutcome expected)
    {
        var input = Healthy() with
        {
            OriginalPixelFormat = sourcePixelFormat,
            OriginalBitsPerRawSample = null,
            ExpectedVideoCodec = codec,
            OutputVideoCodec = codec,
            OutputVideoProfile = profile,
            OutputPixelFormat = outputPixelFormat,
            OutputBitsPerRawSample = outputBitsPerRawSample
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(expected, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Video_chroma_subsampling_reduction_fails()
    {
        var report = VerificationEvaluator.Evaluate(
            Healthy() with { OriginalPixelFormat = "yuv444p", OutputPixelFormat = "yuv420p" },
            VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Missing_output_video_profile_fails()
    {
        var report = VerificationEvaluator.Evaluate(
            Healthy() with { OutputVideoProfile = null }, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Remux_must_preserve_codec_and_profile()
    {
        var input = Healthy() with
        {
            VideoReencoded = false,
            ExpectedVideoCodec = null,
            OutputVideoCodec = "h264",
            OutputVideoProfile = "Main"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Video structure"));
    }

    [Fact]
    public void Timestamp_check_is_omitted_when_packets_were_not_read()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == "Timestamp integrity");
    }

    [Fact]
    public void Monotonic_timestamps_pass_when_measured()
    {
        var input = Healthy() with { TimestampsMeasured = true, NonMonotonicTimestampCount = 0 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Timestamp integrity"));
    }

    [Fact]
    public void Non_monotonic_timestamps_fail_verification()
    {
        var input = Healthy() with
        {
            TimestampsMeasured = true,
            NonMonotonicTimestampCount = 3,
            TimestampRegressionDetail = "decode timestamp went from 0.083417s back to 0.041708s"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Timestamp integrity"));
    }

    [Fact]
    public void Tail_check_is_omitted_without_a_last_presentation_time()
    {
        var input = Healthy() with { TimestampsMeasured = true };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == "Tail integrity");
    }

    [Fact]
    public void A_complete_tail_passes()
    {
        // Output's last frame reaches the source runtime (one frame short is normal).
        var input = Healthy() with { TimestampsMeasured = true, OutputLastPresentationSeconds = 3599.96 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Tail integrity"));
    }

    [Fact]
    public void A_truncated_tail_fails_even_when_the_header_duration_looks_right()
    {
        // The output container still claims the full 3600s (duration gate passes), but the
        // video packets stop at 3400s — a truncated final GOP.
        var input = Healthy() with
        {
            OutputDurationSeconds = 3600,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 3400
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Duration"));
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Tail integrity"));
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_short_source_video_timeline_is_reported_as_source_corruption_not_output_truncation()
    {
        var input = Healthy() with
        {
            OriginalDurationSeconds = 2362.9,
            OutputDurationSeconds = 2362.9,
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 2362.9,
            OriginalAudioLastPresentationSeconds = 2881.366,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 2361.568
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Source video timeline"));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Tail integrity"));
        Assert.Contains(
            "primary audio",
            report.Checks.Single(check => check.Name == "Source video timeline").Detail,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_indeterminate_source_packet_scan_blocks_replacement_without_claiming_corruption()
    {
        var input = Healthy() with
        {
            OriginalDurationSeconds = 1279.24,
            OutputDurationSeconds = 1279.24,
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 0.08,
            OriginalAudioLastPresentationSeconds = 1277.27,
            OutputLastPresentationSeconds = 1279.24,
            TimestampsMeasured = true,
            SourceTimelineIndeterminate = true
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        var check = report.Checks.Single(item => item.Name == VerificationEvaluator.SourceVideoTimelineCheckName);
        Assert.Equal(CheckOutcome.Failed, check.Outcome);
        Assert.Contains("indeterminate", check.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0.08s", check.Detail);
        Assert.DoesNotContain("corrupt", check.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(report.Checks, item => item.Name == "Tail integrity");
        Assert.False(HardwareDecodeFallback.ShouldRetryAfterVerification(report, catastrophicFloor: 40));
    }

    [Fact]
    public void An_incomplete_source_with_catastrophic_vmaf_stays_failed_without_a_futile_retry()
    {
        var input = Healthy() with
        {
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 2898.395,
            OriginalAudioLastPresentationSeconds = 3268.863,
            OutputLastPresentationSeconds = 2898.395,
            TimestampsMeasured = true,
            QualityScores = new QualityScores(75, 40, 0, null, null)
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default with { QualityGateEnabled = true });

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, VerificationEvaluator.SourceVideoTimelineCheckName));
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Perceptual quality (VMAF)"));
        Assert.False(HardwareDecodeFallback.ShouldRetryAfterVerification(report, catastrophicFloor: 40));
        Assert.False(VmafRetryPolicy.ShouldRetry(report, retryCount: 0, effectiveQuality: 38));
    }

    [Fact]
    public void A_subtitle_longer_than_the_picture_does_not_make_a_complete_source_look_corrupt()
    {
        var input = Healthy() with
        {
            OriginalDurationSeconds = 1405.112,
            OutputDurationSeconds = 1405.088,
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 1405.112,
            OriginalAudioLastPresentationSeconds = 1405.109,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 1405.088
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Duration"));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Source video timeline"));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Tail integrity"));
    }

    [Fact]
    public void Packet_derived_video_and_audio_spans_keep_an_aligned_long_gop_source_valid()
    {
        // A VFR/long-GOP stream need not begin at container time zero. Compare each stream's
        // packet endpoint against its own first presentation time, not the format duration.
        var input = Healthy() with
        {
            OriginalDurationSeconds = 3600,
            OutputDurationSeconds = 3600,
            OriginalTimestampsMeasured = true,
            OriginalVideoStartSeconds = 0.083,
            OriginalLastPresentationSeconds = 3600.083,
            OriginalAudioStartSeconds = 0.021,
            OriginalAudioLastPresentationSeconds = 3600.021,
            TimestampsMeasured = true,
            OutputVideoStartSeconds = 0.083,
            OutputLastPresentationSeconds = 3600.083
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, VerificationEvaluator.SourceVideoTimelineCheckName));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Tail integrity"));
    }

    [Fact]
    public void Tail_integrity_compares_against_the_source_video_endpoint_when_available()
    {
        var input = Healthy() with
        {
            OriginalDurationSeconds = 3600,
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 3599.96,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 3400
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Source video timeline"));
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Tail integrity"));
        Assert.Contains("source video's", report.Checks.Single(check => check.Name == "Tail integrity").Detail);
    }

    [Fact]
    public void A_sub_two_percent_shortfall_is_within_tolerance()
    {
        // 30s of 3600s is 0.83%, under the 2% tail tolerance — reorder/last-frame slack.
        var input = Healthy() with { TimestampsMeasured = true, OutputLastPresentationSeconds = 3570 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Tail integrity"));
    }

    [Fact]
    public void Duration_drift_within_tolerance_passes()
    {
        // 18s of 3600s is 0.5%, under the 1% default tolerance.
        var input = Healthy() with { OutputDurationSeconds = 3582 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Duration"));
    }

    [Theory]
    [InlineData("1371.370000,1275.899625,95.470375\n1397.020625,1396.853792,0.041708", CheckOutcome.Passed)]
    [InlineData("1371.370000,1275.899625,95.470375\n1397.020625,1396.853792,70.000000", CheckOutcome.Failed)]
    public void Duration_gate_uses_the_final_presented_picture_and_still_rejects_a_long_final_hold(
        string packets, CheckOutcome expected)
    {
        var endpoint = PacketTimestampParser.Parse(packets).LastPresentationSeconds;
        var input = Healthy() with
        {
            OriginalDurationSeconds = 1397.062,
            OutputDurationSeconds = endpoint,
            OriginalAudioLastPresentationSeconds = null,
            OutputLastPresentationSeconds = endpoint,
            TimestampsMeasured = true
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(expected, Outcome(report, "Duration"));
        Assert.Equal(expected == CheckOutcome.Passed, report.Passed);
    }

    [Fact]
    public void Duration_drift_beyond_tolerance_fails()
    {
        // 90s of 3600s is 2.5%, over the 1% default tolerance.
        var input = Healthy() with { OutputDurationSeconds = 3510 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Duration"));
    }

    [Fact]
    public void Unknown_durations_fail_the_duration_check()
    {
        var noOriginal = Healthy() with { OriginalDurationSeconds = null };
        var noOutput = Healthy() with { OutputDurationSeconds = null };

        Assert.Equal(CheckOutcome.Failed, Outcome(
            VerificationEvaluator.Evaluate(noOriginal, VerificationPolicy.Default), "Duration"));
        Assert.Equal(CheckOutcome.Failed, Outcome(
            VerificationEvaluator.Evaluate(noOutput, VerificationPolicy.Default), "Duration"));
    }

    [Fact]
    public void Lost_audio_track_fails_when_retention_is_required()
    {
        var input = Healthy() with { OutputAudioTrackCount = 1 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void Lost_audio_track_passes_when_retention_is_not_required()
    {
        var input = Healthy() with { OutputAudioTrackCount = 1 };
        var policy = VerificationPolicy.Default with { RequireAudioRetained = false };

        var report = VerificationEvaluator.Evaluate(input, policy);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void Audio_tracks_removed_by_the_language_rule_pass_retention()
    {
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 3,
            OutputAudioTrackCount = 1,
            AudioTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void Losing_more_audio_tracks_than_the_language_rule_removed_fails()
    {
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 3,
            OutputAudioTrackCount = 1,
            AudioTracksRemoved = 1
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void Retaining_a_track_the_language_rule_planned_to_remove_fails()
    {
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 3,
            OutputAudioTrackCount = 2,
            AudioTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void A_language_rule_removal_never_excuses_an_output_with_no_audio_at_all()
    {
        // The selection logic guarantees at least one kept track; if the output still has
        // none, something went wrong and the replacement must not proceed.
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 2,
            OutputAudioTrackCount = 0,
            AudioTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void A_language_rule_removal_still_requires_exact_nonzero_audio_when_general_retention_is_disabled()
    {
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 2,
            OutputAudioTrackCount = 0,
            AudioTracksRemoved = 1
        };
        var policy = VerificationPolicy.Default with { RequireAudioRetained = false };

        var report = VerificationEvaluator.Evaluate(input, policy);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio tracks"));
    }

    [Fact]
    public void Lost_subtitles_pass_by_default_but_fail_when_required()
    {
        var input = Healthy() with { OutputSubtitleTrackCount = 0 };

        Assert.Equal(CheckOutcome.Passed, Outcome(
            VerificationEvaluator.Evaluate(input, VerificationPolicy.Default), "Subtitle tracks"));
        Assert.Equal(CheckOutcome.Failed, Outcome(
            VerificationEvaluator.Evaluate(input, VerificationPolicy.Default with { RequireSubtitlesRetained = true }),
            "Subtitle tracks"));
    }

    [Fact]
    public void Output_that_is_not_smaller_fails_the_size_check()
    {
        var input = Healthy() with { OutputSizeBytes = 1_200_000_000 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Size saving"));
    }

    [Fact]
    public void Equal_size_fails_when_reduction_required_but_passes_when_not()
    {
        var input = Healthy() with { OutputSizeBytes = 1_000_000_000 };

        Assert.Equal(CheckOutcome.Failed, Outcome(
            VerificationEvaluator.Evaluate(input, VerificationPolicy.Default), "Size saving"));
        Assert.Equal(CheckOutcome.Passed, Outcome(
            VerificationEvaluator.Evaluate(input, VerificationPolicy.Default with { RequireSizeReduction = false }),
            "Size saving"));
    }

    [Theory]
    [InlineData(900_000_000L, CheckOutcome.Passed)]
    [InlineData(900_000_001L, CheckOutcome.Failed)]
    public void Optional_minimum_useful_saving_is_an_exact_video_reencode_gate(
        long outputBytes, CheckOutcome expected)
    {
        var input = Healthy() with { OutputSizeBytes = outputBytes };
        var policy = VerificationPolicy.Default with { MinimumSizeSavingPercent = 10 };

        Assert.Equal(expected, Outcome(VerificationEvaluator.Evaluate(input, policy), "Size saving"));
        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(
            input, policy with { RequireSizeReduction = false }), "Size saving"));
        Assert.Equal(CheckOutcome.Passed, Outcome(VerificationEvaluator.Evaluate(
            input with { VideoReencoded = false }, policy), "Size saving"));
    }

    [Theory]
    [InlineData(350_000_000L, CheckOutcome.Passed)]
    [InlineData(349_999_999L, CheckOutcome.Failed)]
    public void Optional_maximum_saving_rejects_over_compression_for_video_reencodes(
        long outputBytes, CheckOutcome expected)
    {
        var input = Healthy() with { OutputSizeBytes = outputBytes };
        var policy = VerificationPolicy.Default with { MaximumSizeSavingPercent = 65 };

        Assert.Equal(expected, Outcome(VerificationEvaluator.Evaluate(input, policy), "Compression ceiling"));
        Assert.DoesNotContain(VerificationEvaluator.Evaluate(input,
            policy with { MaximumSizeSavingPercent = null }).Checks, check => check.Name == "Compression ceiling");
        Assert.DoesNotContain(VerificationEvaluator.Evaluate(input,
            policy with { RequireSizeReduction = false }).Checks, check => check.Name == "Compression ceiling");
        Assert.DoesNotContain(VerificationEvaluator.Evaluate(input with { VideoReencoded = false },
            policy).Checks, check => check.Name == "Compression ceiling");
    }

    [Fact]
    public void Empty_output_fails_the_size_check()
    {
        var input = Healthy() with { OutputSizeBytes = 0 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Size saving"));
    }

    private const string AudioFidelityCheck = "Audio fidelity";

    [Fact]
    public void Audio_fidelity_is_absent_when_the_original_audio_shape_is_unknown()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == AudioFidelityCheck);
    }

    [Fact]
    public void Retained_channels_and_sample_rate_pass_audio_fidelity()
    {
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 6, OutputMaxAudioChannels = 6,
            OriginalMaxAudioSampleRate = 48000, OutputMaxAudioSampleRate = 48000
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, AudioFidelityCheck));
    }

    [Fact]
    public void A_silent_downmix_fails_audio_fidelity()
    {
        var input = Healthy() with { OriginalMaxAudioChannels = 6, OutputMaxAudioChannels = 2 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, AudioFidelityCheck));
    }

    [Fact]
    public void An_intentional_downmix_passes_audio_fidelity()
    {
        // Same channel reduction as the silent-downmix case, but the operator asked for it.
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 6,
            OutputMaxAudioChannels = 2,
            AudioDownmixed = true
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, AudioFidelityCheck));
    }

    [Fact]
    public void An_intentional_downmix_that_dropped_all_audio_still_fails()
    {
        // "Intentional" excuses a reduction, not the total loss of audio.
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 6,
            OutputMaxAudioChannels = 0,
            AudioDownmixed = true
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, AudioFidelityCheck));
    }

    [Fact]
    public void A_sample_rate_drop_fails_audio_fidelity()
    {
        var input = Healthy() with
        {
            OriginalMaxAudioChannels = 2, OutputMaxAudioChannels = 2,
            OriginalMaxAudioSampleRate = 48000, OutputMaxAudioSampleRate = 44100
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, AudioFidelityCheck));
    }

    [Fact]
    public void Audio_fidelity_is_skipped_when_retention_is_not_required()
    {
        var input = Healthy() with { OriginalMaxAudioChannels = 6, OutputMaxAudioChannels = 2 };
        var policy = VerificationPolicy.Default with { RequireAudioRetained = false };

        var report = VerificationEvaluator.Evaluate(input, policy);

        Assert.DoesNotContain(report.Checks, check => check.Name == AudioFidelityCheck);
    }

    private const string ColorCheck = "Colour metadata";
    private const string SyncCheck = "A/V sync";

    [Fact]
    public void Colour_metadata_check_is_absent_when_the_original_declares_none()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == ColorCheck);
    }

    [Fact]
    public void Preserved_colour_metadata_passes()
    {
        var input = Healthy() with
        {
            OriginalColorPrimaries = "bt709", OutputColorPrimaries = "bt709",
            OriginalColorTransfer = "bt709", OutputColorTransfer = "bt709",
            OriginalColorSpace = "bt709", OutputColorSpace = "bt709"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
    }

    [Fact]
    public void Standard_definition_smpte170m_is_preserved_without_a_tone_map()
    {
        var input = Healthy() with
        {
            OriginalColorPrimaries = "smpte170m", OutputColorPrimaries = "smpte170m",
            OriginalColorTransfer = "smpte170m", OutputColorTransfer = "smpte170m",
            OriginalColorSpace = "smpte170m", OutputColorSpace = "smpte170m",
            OriginalColorRange = "tv", OutputColorRange = "tv"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
        Assert.Equal("smpte170m", report.Colour?.Expected.Primaries);
        Assert.Equal("tv", report.Colour?.Output.Range);
        Assert.False(report.Colour?.ToneMapped);
        Assert.Contains("expected primaries=smpte170m", report.Checks.Single(check => check.Name == ColorCheck).Detail);
    }

    [Fact]
    public void Sd_videotoolbox_transfer_alias_does_not_count_as_colour_conversion()
    {
        var input = Healthy() with
        {
            OriginalColorPrimaries = "smpte170m", OutputColorPrimaries = "smpte170m",
            OriginalColorTransfer = "smpte170m", OutputColorTransfer = "bt709",
            OriginalColorSpace = "smpte170m", OutputColorSpace = "smpte170m",
            OriginalColorRange = "tv", OutputColorRange = "tv"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
        Assert.Equal("smpte170m", report.Colour?.Expected.Transfer);
        Assert.Equal("bt709", report.Colour?.Output.Transfer);
    }

    [Fact]
    public void A_definite_colour_range_change_fails()
    {
        var input = Healthy() with { OriginalColorRange = "tv", OutputColorRange = "pc" };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ColorCheck));
        Assert.Contains("range", report.Checks.Single(check => check.Name == ColorCheck).Detail);
    }

    [Fact]
    public void Preserved_sd_colour_does_not_hide_an_independent_vmaf_failure()
    {
        var input = Healthy() with
        {
            OriginalColorPrimaries = "smpte170m", OutputColorPrimaries = "smpte170m",
            OriginalColorTransfer = "smpte170m", OutputColorTransfer = "smpte170m",
            OriginalColorSpace = "smpte170m", OutputColorSpace = "smpte170m",
            QualityScores = new QualityScores(89, 85, 70, 40, 0.95)
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
        Assert.Equal(CheckOutcome.Failed, Outcome(report, QualityCheck));
    }

    [Fact]
    public void A_definite_colour_mismatch_fails()
    {
        var input = Healthy() with { OriginalColorPrimaries = "bt709", OutputColorPrimaries = "bt601" };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ColorCheck));
    }

    [Fact]
    public void A_dropped_colour_tag_on_the_output_is_treated_as_benign()
    {
        var input = Healthy() with { OriginalColorPrimaries = "bt709", OutputColorPrimaries = null };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
    }

    [Fact]
    public void Intentional_hdr_to_sdr_accepts_the_expected_rec709_metadata_change()
    {
        var input = Healthy() with
        {
            OriginalIsHdr = true,
            HdrConvertedToSdr = true,
            OutputIsHdr = false,
            OriginalColorPrimaries = "bt2020",
            OutputColorPrimaries = "bt709",
            OriginalColorTransfer = "smpte2084",
            OutputColorTransfer = "bt709",
            OriginalColorSpace = "bt2020nc",
            OutputColorSpace = "bt709"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, ColorCheck));
        Assert.Equal("bt709", report.Colour?.Expected.Primaries);
        Assert.Equal("tv", report.Colour?.Expected.Range);
        Assert.True(report.Colour?.ToneMapped);
    }

    [Fact]
    public void Intentional_hdr_to_sdr_rejects_metadata_that_still_claims_bt2020()
    {
        var input = Healthy() with
        {
            OriginalIsHdr = true,
            HdrConvertedToSdr = true,
            OutputIsHdr = false,
            OriginalColorPrimaries = "bt2020",
            OutputColorPrimaries = "bt2020",
            OriginalColorTransfer = "smpte2084",
            OutputColorTransfer = "bt709",
            OriginalColorSpace = "bt2020nc",
            OutputColorSpace = "bt709"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ColorCheck));
    }

    [Fact]
    public void Intentional_hdr_to_sdr_rejects_full_range_output_tags()
    {
        var input = Healthy() with
        {
            OriginalIsHdr = true,
            HdrConvertedToSdr = true,
            OutputIsHdr = false,
            OriginalColorPrimaries = "bt2020",
            OutputColorPrimaries = "bt709",
            OutputColorTransfer = "bt709",
            OutputColorSpace = "bt709",
            OutputColorRange = "pc"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ColorCheck));
        Assert.Contains("range is pc, expected tv", report.Checks.Single(check => check.Name == ColorCheck).Detail);
    }

    [Fact]
    public void Intentional_hdr_to_sdr_checks_output_even_when_source_colour_tags_are_missing()
    {
        var input = Healthy() with
        {
            OriginalIsHdr = true,
            HdrConvertedToSdr = true,
            OutputIsHdr = false,
            OutputColorPrimaries = "bt2020"
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ColorCheck));
    }

    [Fact]
    public void Aligned_audio_and_video_starts_pass_sync()
    {
        var input = Healthy() with { OutputVideoStartSeconds = 0.0, OutputAudioStartSeconds = 0.02 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, SyncCheck));
    }

    [Fact]
    public void Gross_av_desync_fails()
    {
        var input = Healthy() with { OutputVideoStartSeconds = 0.0, OutputAudioStartSeconds = 1.5 };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, SyncCheck));
    }

    [Fact]
    public void An_inherent_source_av_offset_faithfully_preserved_passes_sync()
    {
        // The source already carries a ~1s audio start delay; the transcode preserves it.
        // That is not a desync the transcode introduced, so the gate must pass.
        var input = Healthy() with
        {
            OriginalVideoStartSeconds = 0.0,
            OriginalAudioStartSeconds = 0.996,
            OutputVideoStartSeconds = 0.0,
            OutputAudioStartSeconds = 0.996,
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, SyncCheck));
    }

    [Fact]
    public void A_transcode_that_shifts_the_av_offset_beyond_tolerance_fails_sync()
    {
        // Source audio/video aligned, but the output pushed them apart — a real regression.
        var input = Healthy() with
        {
            OriginalVideoStartSeconds = 0.0,
            OriginalAudioStartSeconds = 0.0,
            OutputVideoStartSeconds = 0.0,
            OutputAudioStartSeconds = 0.8,
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, SyncCheck));
    }

    [Fact]
    public void A_transcode_that_drops_an_inherent_audio_delay_fails_sync()
    {
        // The source had a 1s audio delay; the output removed it, which would desync playback.
        var input = Healthy() with
        {
            OriginalVideoStartSeconds = 0.0,
            OriginalAudioStartSeconds = 1.0,
            OutputVideoStartSeconds = 0.0,
            OutputAudioStartSeconds = 0.0,
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, SyncCheck));
    }

    [Fact]
    public void A_padded_avi_with_delayed_first_video_packet_passes_sync_timeline_and_duration()
    {
        // A short AVI whose header reports start_time = 0 for both streams while leading padding
        // delays the first real video packet to 2.2s. Transcoding to Matroska writes the true 2.2s
        // video start time; A/V sync must recognize the source's real offset without shrinking the
        // source video span used by Source video timeline and Duration.
        var input = Healthy() with
        {
            OriginalDurationSeconds = 45.0,
            OutputDurationSeconds = 45.0,
            OriginalVideoStartSeconds = 0.0,
            OriginalAudioStartSeconds = 0.0,
            OriginalVideoFirstPacketSeconds = 2.2,
            OriginalAudioFirstPacketSeconds = 0.0,
            OutputVideoStartSeconds = 2.2,
            OutputAudioStartSeconds = 0.0,
            OriginalTimestampsMeasured = true,
            OriginalLastPresentationSeconds = 45.0,
            OriginalAudioLastPresentationSeconds = 45.0,
            TimestampsMeasured = true,
            OutputLastPresentationSeconds = 45.0,
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, SyncCheck));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, VerificationEvaluator.SourceVideoTimelineCheckName));
        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Duration"));
    }

    private const string HdrCheck = "HDR signal";

    [Fact]
    public void Hdr_check_is_absent_for_an_sdr_original()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == HdrCheck);
    }

    [Fact]
    public void Hdr_original_that_keeps_its_hdr_signal_passes()
    {
        var input = Healthy() with { OriginalIsHdr = true, OutputIsHdr = true };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, HdrCheck));
    }

    [Fact]
    public void Hdr_original_that_silently_loses_hdr_fails()
    {
        var input = Healthy() with { OriginalIsHdr = true, OutputIsHdr = false };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, HdrCheck));
    }

    [Fact]
    public void Hdr_original_intentionally_tone_mapped_to_sdr_passes()
    {
        var input = Healthy() with { OriginalIsHdr = true, OutputIsHdr = false, HdrConvertedToSdr = true };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, HdrCheck));
    }

    private static readonly VerificationPolicy QualityGate =
        VerificationPolicy.Default with { QualityGateEnabled = true };

    private const string QualityCheck = "Perceptual quality (VMAF)";

    [Fact]
    public void Quality_gate_is_absent_after_explicit_opt_out()
    {
        var policy = VerificationPolicy.Default with { QualityGateEnabled = false };

        var report = VerificationEvaluator.Evaluate(Healthy(), policy);

        Assert.DoesNotContain(report.Checks, check => check.Name == QualityCheck);
    }

    [Fact]
    public void Quality_gate_is_absent_for_a_remux()
    {
        var input = Healthy() with
        {
            VideoReencoded = false,
            OutputVideoCodec = "h264",
            OutputVideoProfile = "High",
            QualityMeasured = false,
            QualityScores = null
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.DoesNotContain(report.Checks, check => check.Name == QualityCheck);
    }

    [Fact]
    public void Quality_gate_passes_when_vmaf_clears_both_floors()
    {
        var input = Healthy() with
        {
            QualityMeasured = true,
            QualityScores = new QualityScores(
                95.0, 94.5, 55.0, 45.0, 0.99,
                ModelVersion: "vmaf_v0.6.1",
                Preprocessing: "SDR",
                VmafFifthPercentile: 88.0,
                FrameCount: 2400)
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, QualityCheck));
        var detail = Assert.Single(report.Checks, check => check.Name == QualityCheck).Detail;
        Assert.Contains("model vmaf_v0.6.1", detail);
        Assert.Contains("SDR", detail);
    }

    [Fact]
    public void Quality_gate_fails_when_the_low_frame_percentile_drops_below_its_floor()
    {
        // Healthy harmonic mean, but one stretch of frames falls to 70 — under the 80 floor.
        var input = Healthy() with
        {
            QualityMeasured = true,
            QualityScores = new QualityScores(
                94.0, 93.5, 60.0, 44.0, 0.98,
                VmafFifthPercentile: 70.0, FrameCount: 2400)
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, QualityCheck));
    }

    [Fact]
    public void Quality_gate_fails_when_one_frame_crosses_the_catastrophic_floor()
    {
        var input = Healthy() with
        {
            QualityScores = new QualityScores(
                95.0, 94.0, 40.0, 44.0, 0.98,
                VmafFifthPercentile: 88.0, FrameCount: 2400)
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, QualityCheck));
    }

    [Fact]
    public void Quality_gate_fails_when_the_harmonic_mean_is_too_low()
    {
        var input = Healthy() with
        {
            QualityMeasured = true,
            QualityScores = new QualityScores(91.0, 90.0, 85.0, 42.0, 0.97)
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, QualityCheck));
    }

    [Fact]
    public void Quality_gate_fails_closed_when_quality_could_not_be_measured()
    {
        var input = Healthy() with
        {
            QualityMeasured = false,
            QualityError = "libvmaf not available"
        };

        var report = VerificationEvaluator.Evaluate(input, QualityGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, QualityCheck));
    }

    private static readonly VerificationPolicy LoudnessGate =
        VerificationPolicy.Default with { AudioLoudnessGateEnabled = true, MaxLoudnessDriftLufs = 1.0 };

    private const string LoudnessCheck = "Audio loudness (EBU R128)";

    [Fact]
    public void Loudness_gate_is_absent_unless_enabled()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == LoudnessCheck);
    }

    [Fact]
    public void Loudness_within_tolerance_passes()
    {
        var input = Healthy() with
        {
            LoudnessMeasured = true, OriginalLoudnessLufs = -23.0, OutputLoudnessLufs = -23.4
        };

        var report = VerificationEvaluator.Evaluate(input, LoudnessGate);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, LoudnessCheck));
    }

    [Fact]
    public void Loudness_drift_beyond_tolerance_fails()
    {
        var input = Healthy() with
        {
            LoudnessMeasured = true, OriginalLoudnessLufs = -23.0, OutputLoudnessLufs = -19.0
        };

        var report = VerificationEvaluator.Evaluate(input, LoudnessGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, LoudnessCheck));
    }

    [Fact]
    public void Loudness_gate_fails_closed_when_not_measured()
    {
        var input = Healthy() with { LoudnessMeasured = false, LoudnessError = "no audio" };

        var report = VerificationEvaluator.Evaluate(input, LoudnessGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, LoudnessCheck));
    }

    private static readonly VerificationPolicy ClippingGate =
        VerificationPolicy.Default with { AudioClippingGateEnabled = true, MaxTruePeakDbtp = 0.0 };

    private const string ClippingCheck = "Audio clipping (true peak)";

    [Fact]
    public void Known_silence_is_distinct_from_missing_true_peak_evidence()
    {
        var input = Healthy() with { TruePeakMeasured = true, OriginalTruePeakIsSilent = true,
            OutputTruePeakIsSilent = true };
        Assert.True(VerificationEvaluator.Evaluate(input, ClippingGate).Passed);
        var introduced = input with { OutputTruePeakIsSilent = false, OutputTruePeakDbtp = 0.5 };
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(introduced, ClippingGate), ClippingCheck));
        var malformed = input with { OriginalTruePeakDbtp = -1 };
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(malformed, ClippingGate), ClippingCheck));
    }

    [Fact]
    public void Non_finite_true_peak_values_cannot_pass_the_clipping_gate()
    {
        var input = Healthy() with { TruePeakMeasured = true, OriginalTruePeakDbtp = double.NaN, OutputTruePeakDbtp = 0.5 };
        Assert.Equal(CheckOutcome.Failed, Outcome(VerificationEvaluator.Evaluate(input, ClippingGate), ClippingCheck));
    }

    [Fact]
    public void Clipping_gate_is_absent_unless_enabled()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == ClippingCheck);
    }

    [Fact]
    public void True_peak_below_the_ceiling_passes()
    {
        var input = Healthy() with
        {
            TruePeakMeasured = true, OriginalTruePeakDbtp = -3.0, OutputTruePeakDbtp = -1.5
        };

        var report = VerificationEvaluator.Evaluate(input, ClippingGate);

        Assert.True(report.Passed);
        Assert.Equal(CheckOutcome.Passed, Outcome(report, ClippingCheck));
    }

    [Fact]
    public void Introduced_clipping_above_the_ceiling_fails()
    {
        var input = Healthy() with
        {
            TruePeakMeasured = true, OriginalTruePeakDbtp = -2.0, OutputTruePeakDbtp = 0.7
        };

        var report = VerificationEvaluator.Evaluate(input, ClippingGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ClippingCheck));
    }

    [Fact]
    public void Pre_existing_clipping_is_not_blamed_on_the_re_encode()
    {
        var input = Healthy() with
        {
            TruePeakMeasured = true, OriginalTruePeakDbtp = 1.0, OutputTruePeakDbtp = 0.9
        };

        var report = VerificationEvaluator.Evaluate(input, ClippingGate);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, ClippingCheck));
    }

    [Fact]
    public void Clipping_gate_fails_closed_when_not_measured()
    {
        var input = Healthy() with { TruePeakMeasured = false, TruePeakError = "no peak reading" };

        var report = VerificationEvaluator.Evaluate(input, ClippingGate);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, ClippingCheck));
    }

    [Fact]
    public void Planned_subtitle_removal_expects_exactly_the_remaining_tracks()
    {
        var input = Healthy() with
        {
            OriginalSubtitleTrackCount = 3,
            OutputSubtitleTrackCount = 1,
            SubtitleTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Subtitle tracks"));
    }

    [Fact]
    public void Losing_an_extra_subtitle_beyond_the_plan_fails_even_when_retention_is_not_required()
    {
        // The default policy has RequireSubtitlesRetained = false; the planned-removal
        // contract is stricter than the policy — tightened, never relaxed.
        var input = Healthy() with
        {
            OriginalSubtitleTrackCount = 3,
            OutputSubtitleTrackCount = 0,
            SubtitleTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Subtitle tracks"));
    }

    [Fact]
    public void A_planned_removal_of_every_subtitle_verifies_at_zero()
    {
        // Unlike audio, subtitles have no minimum-one floor: an all-foreign set is
        // legitimately removed in full.
        var input = Healthy() with
        {
            OriginalSubtitleTrackCount = 2,
            OutputSubtitleTrackCount = 0,
            SubtitleTracksRemoved = 2
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Subtitle tracks"));
    }

    [Fact]
    public void Planned_subtitle_removal_fails_when_the_wrong_language_survives()
    {
        var input = Healthy() with
        {
            OriginalSubtitleTrackCount = 2,
            OutputSubtitleTrackCount = 1,
            SubtitleTracksRemoved = 1,
            ExpectedSubtitleLanguages = ["eng"],
            OutputSubtitleLanguages = ["fra"]
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Subtitle tracks"));
        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Subtitle languages"));
    }

    [Fact]
    public void Planned_audio_removal_accepts_equivalent_bibliographic_language_aliases()
    {
        var input = Healthy() with
        {
            OriginalAudioTrackCount = 2,
            OutputAudioTrackCount = 1,
            AudioTracksRemoved = 1,
            ExpectedAudioLanguages = ["ger"],
            OutputAudioLanguages = ["deu"]
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Audio languages"));
    }

    [Fact]
    public void An_unknown_retained_language_is_not_guessed_during_verification()
    {
        var input = Healthy() with
        {
            OriginalSubtitleTrackCount = 2,
            OutputSubtitleTrackCount = 1,
            SubtitleTracksRemoved = 1,
            ExpectedSubtitleLanguages = ["und"],
            OutputSubtitleLanguages = [null]
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Passed, Outcome(report, "Subtitle languages"));
    }

    [Fact]
    public void A_track_cleanup_output_must_keep_the_source_container()
    {
        var pass = Healthy() with
        {
            RequireContainerUnchanged = true,
            OriginalContainer = "matroska,webm",
            OutputContainer = "matroska,webm",
            ExpectedAudioCodecs = ["aac", "ac3"],
            OutputAudioCodecs = ["aac", "ac3"]
        };
        var fail = pass with { OutputContainer = "mov,mp4,m4a,3gp,3g2,mj2" };

        Assert.Equal(CheckOutcome.Passed,
            Outcome(VerificationEvaluator.Evaluate(pass, VerificationPolicy.Default), "Container unchanged"));
        Assert.Equal(CheckOutcome.Failed,
            Outcome(VerificationEvaluator.Evaluate(fail, VerificationPolicy.Default), "Container unchanged"));
    }

    [Fact]
    public void A_track_cleanup_output_must_not_reencode_retained_audio()
    {
        var input = Healthy() with
        {
            RequireContainerUnchanged = true,
            OriginalContainer = "matroska,webm",
            OutputContainer = "matroska,webm",
            ExpectedAudioCodecs = ["truehd", "aac"],
            OutputAudioCodecs = ["ac3", "aac"]
        };

        var report = VerificationEvaluator.Evaluate(input, VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, "Audio codecs unchanged"));
    }

    private static readonly DolbyVisionConfiguration ProfileEightOne = new(1, 0, 8, 6,
        RpuPresent: true, EnhancementLayerPresent: false, BaseLayerPresent: true, BaseLayerCompatibilityId: 1);

    // Track cleanup of a Dolby Vision file: the video is copied, so VMAF does not run.
    private static VerificationInput CopiedDolbyVision() => Healthy() with
    {
        VideoReencoded = false,
        ExpectedVideoCodec = null,
        OriginalVideoCodec = "hevc",
        OriginalVideoProfile = "Main 10",
        OutputVideoProfile = "Main 10",
        OriginalPixelFormat = "yuv420p10le",
        OutputPixelFormat = "yuv420p10le",
        OriginalBitsPerRawSample = 10,
        OutputBitsPerRawSample = 10,
        QualityMeasured = false,
        QualityScores = null,
        OriginalIsDolbyVision = true,
        OriginalDolbyVision = ProfileEightOne,
        OutputDolbyVision = ProfileEightOne
    };

    [Fact]
    public void A_copied_dolby_vision_stream_that_keeps_its_configuration_passes()
    {
        var report = VerificationEvaluator.Evaluate(CopiedDolbyVision(), VerificationPolicy.Default);

        Assert.True(report.Passed, string.Join("; ", report.Checks.Where(c => c.Outcome == CheckOutcome.Failed).Select(c => c.Detail)));
        var check = report.Checks.Single(c => c.Name == VerificationEvaluator.DolbyVisionKeptCheckName);
        Assert.Equal("Dolby Vision kept", check.Name);
        Assert.Contains("Profile 8.1", check.Detail);
    }

    [Fact]
    public void A_copied_dolby_vision_stream_that_lost_its_configuration_fails()
    {
        var report = VerificationEvaluator.Evaluate(CopiedDolbyVision() with { OutputDolbyVision = null },
            VerificationPolicy.Default);

        Assert.False(report.Passed);
        Assert.Equal(CheckOutcome.Failed, Outcome(report, VerificationEvaluator.DolbyVisionKeptCheckName));
    }

    public static TheoryData<DolbyVisionConfiguration> AlteredConfigurations() =>
    [
        ProfileEightOne with { VersionMajor = 2 },
        ProfileEightOne with { VersionMinor = 1 },
        ProfileEightOne with { Profile = 5 },
        ProfileEightOne with { Level = 5 },
        ProfileEightOne with { RpuPresent = false },
        ProfileEightOne with { EnhancementLayerPresent = true },
        ProfileEightOne with { BaseLayerPresent = false },
        ProfileEightOne with { BaseLayerCompatibilityId = 4 },
    ];

    [Theory]
    [MemberData(nameof(AlteredConfigurations))]
    public void A_copied_dolby_vision_stream_whose_configuration_changed_fails(DolbyVisionConfiguration output)
    {
        var report = VerificationEvaluator.Evaluate(CopiedDolbyVision() with { OutputDolbyVision = output },
            VerificationPolicy.Default);

        var check = report.Checks.Single(c => c.Name == VerificationEvaluator.DolbyVisionKeptCheckName);
        Assert.Equal(CheckOutcome.Failed, check.Outcome);
        Assert.Contains(ProfileEightOne.Describe(), check.Detail);
        Assert.Contains(output.Describe(), check.Detail);
    }

    [Fact]
    public void A_dolby_vision_source_whose_configuration_cannot_be_read_fails_closed()
    {
        var report = VerificationEvaluator.Evaluate(CopiedDolbyVision() with { OriginalDolbyVision = null },
            VerificationPolicy.Default);

        Assert.Equal(CheckOutcome.Failed, Outcome(report, VerificationEvaluator.DolbyVisionKeptCheckName));
    }

    [Fact]
    public void The_dolby_vision_check_is_absent_for_a_source_without_dolby_vision()
    {
        var report = VerificationEvaluator.Evaluate(CopiedDolbyVision() with
        {
            OriginalIsDolbyVision = false, OriginalDolbyVision = null, OutputDolbyVision = null
        }, VerificationPolicy.Default);

        Assert.True(report.Passed);
        Assert.DoesNotContain(report.Checks, c => c.Name == VerificationEvaluator.DolbyVisionKeptCheckName);
    }

    [Fact]
    public void The_dolby_vision_check_is_absent_when_the_video_was_reencoded()
    {
        // A re-encode only reaches a Dolby Vision source when the library opted in to losing the layer.
        var report = VerificationEvaluator.Evaluate(Healthy() with
        {
            OriginalIsDolbyVision = true, OriginalDolbyVision = ProfileEightOne, OutputDolbyVision = null
        }, VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, c => c.Name == VerificationEvaluator.DolbyVisionKeptCheckName);
    }

    [Fact]
    public void The_container_gate_is_absent_unless_the_job_promised_it()
    {
        var report = VerificationEvaluator.Evaluate(Healthy(), VerificationPolicy.Default);

        Assert.DoesNotContain(report.Checks, check => check.Name == "Container unchanged");
    }
}
