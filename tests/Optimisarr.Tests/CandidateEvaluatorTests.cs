using Optimisarr.Core.Domain;
using Optimisarr.Core.Rules;

namespace Optimisarr.Tests;

public sealed class CandidateEvaluatorTests
{
    private static readonly RuleSettings Hevc = RuleProfileDefaults.For(RuleProfile.ConservativeHevc);

    private static MediaProperties File(
        string? videoCodec = "h264",
        string? container = "matroska,webm",
        int? width = 1920,
        int? height = 1080,
        long sizeBytes = 4L * 1024 * 1024 * 1024,
        bool isHdr = false,
        string relativePath = "Movies/Example (2020)/Example.mkv",
        string? optimisedMarker = null,
        MediaKind kind = MediaKind.Video,
        string? audioCodec = null,
        double? durationSeconds = null,
        bool isDolbyVision = false,
        string? pixelFormat = "yuv420p",
        int? bitsPerRawSample = 8) =>
        new(container, videoCodec, width, height, sizeBytes, isHdr, relativePath, optimisedMarker, kind,
            audioCodec, DurationSeconds: durationSeconds, IsDolbyVision: isDolbyVision,
            PixelFormat: pixelFormat, BitsPerRawSample: bitsPerRawSample);

    private static MediaProperties AudioFile(
        string audioCodec,
        long sizeBytes = 40L * 1024 * 1024,
        int? audioBitrateKbps = null,
        int attachedPictureCount = 0,
        int subtitleTrackCount = 0,
        int maxAudioChannels = 2,
        string relativePath = "Music/Album/Track.flac") =>
        new(null, null, null, null, sizeBytes, false, relativePath, null,
            MediaKind.Audio, audioCodec, audioBitrateKbps, AttachedPictureCount: attachedPictureCount,
            SubtitleTrackCount: subtitleTrackCount, MaxAudioChannels: maxAudioChannels);

    // An image's still-picture codec is captured as the file's VideoCodec by the probe.
    private static MediaProperties ImageFile(
        string imageCodec,
        long sizeBytes = 4L * 1024 * 1024,
        int? frameCount = null,
        string? pixelFormat = null,
        int? bitsPerRawSample = null) =>
        new("image2", imageCodec, 4000, 3000, sizeBytes, false, "Photos/2024/IMG_0001.jpg", null,
            MediaKind.Image, FrameCount: frameCount, PixelFormat: pixelFormat,
            BitsPerRawSample: bitsPerRawSample);

    [Fact]
    public void A_lossless_audio_file_is_eligible_for_re_encode_to_aac()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("flac"), Hevc);

        Assert.True(decision.IsEligible);
        Assert.Contains("flac", decision.Reason);
        Assert.Contains("aac", decision.Reason);
    }

    [Fact]
    public void A_lossy_audio_file_is_left_untouched_by_default()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("mp3", audioBitrateKbps: 320), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("lossy", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_high_bitrate_lossy_file_is_eligible_when_lossy_re_encode_is_opted_in()
    {
        var rules = Hevc with { ReencodeLossyAudio = true };

        // 320 kbps MP3 is well above the 128 kbps AAC target, so conversion genuinely saves space.
        var decision = CandidateEvaluator.Evaluate(AudioFile("mp3", audioBitrateKbps: 320), rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("320", decision.Reason);
        Assert.Contains("aac", decision.Reason);
    }

    [Fact]
    public void A_lossy_file_near_the_target_bitrate_is_left_untouched_even_when_opted_in()
    {
        var rules = Hevc with { ReencodeLossyAudio = true };

        // 128 kbps MP3 against a 128 kbps Opus target: re-encoding would only add loss for no saving.
        var decision = CandidateEvaluator.Evaluate(AudioFile("mp3", audioBitrateKbps: 128), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("save space", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_lossy_file_with_unknown_bitrate_is_left_untouched_even_when_opted_in()
    {
        var rules = Hevc with { ReencodeLossyAudio = true };

        var decision = CandidateEvaluator.Evaluate(AudioFile("mp3", audioBitrateKbps: null), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("bitrate unknown", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_lossless_file_is_eligible_even_without_a_known_bitrate()
    {
        // Lossless eligibility never depends on the bitrate threshold, opted in or not.
        var rules = Hevc with { ReencodeLossyAudio = true };

        var decision = CandidateEvaluator.Evaluate(AudioFile("flac", audioBitrateKbps: null), rules);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void An_audio_file_already_in_aac_is_skipped()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("aac"), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Already", decision.Reason);
    }

    [Fact]
    public void An_opus_target_rejects_attached_cover_art_before_queueing()
    {
        var rules = Hevc with { TargetAudioCodec = "opus" };

        var decision = CandidateEvaluator.Evaluate(
            AudioFile("flac", attachedPictureCount: 1), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AAC or MP3", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    // The M4A's covr atom takes the source's pictures once FFmpeg writes iTunes atoms (#593).
    [Fact]
    public void An_aac_target_accepts_attached_cover_art()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("flac", attachedPictureCount: 2), Hevc);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Aac_target_accepts_timed_lyrics_when_the_source_has_no_artwork()
    {
        var decision = CandidateEvaluator.Evaluate(
            AudioFile("flac", subtitleTrackCount: 1), Hevc);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Mp3_target_accepts_attached_cover_art()
    {
        var rules = Hevc with { TargetAudioCodec = "mp3" };

        var decision = CandidateEvaluator.Evaluate(
            AudioFile("flac", attachedPictureCount: 1), rules);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Mp3_target_rejects_timed_lyrics_before_queueing()
    {
        var rules = Hevc with { TargetAudioCodec = "mp3" };

        var decision = CandidateEvaluator.Evaluate(
            AudioFile("flac", subtitleTrackCount: 1), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("timed lyrics", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Multichannel_mp3_is_rejected_without_an_explicit_downmix()
    {
        var rules = Hevc with { TargetAudioCodec = "mp3" };

        var decision = CandidateEvaluator.Evaluate(AudioFile("flac", maxAudioChannels: 6), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("6-channel", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Multichannel_mp3_is_eligible_with_an_explicit_stereo_downmix()
    {
        var rules = Hevc with { TargetAudioCodec = "mp3", DownmixToStereo = true };

        var decision = CandidateEvaluator.Evaluate(AudioFile("flac", maxAudioChannels: 6), rules);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Lossy_surround_reencode_uses_the_channel_aware_bitrate_for_saving_decisions()
    {
        var rules = Hevc with { ReencodeLossyAudio = true, AudioBitrateKbps = 128 };

        var decision = CandidateEvaluator.Evaluate(
            AudioFile("ac3", audioBitrateKbps: 384, maxAudioChannels: 6), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("384 kbps target", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly RuleSettings TrimsOnly = Hevc with { TrimAudioSilence = true, TrimSilenceWithoutConverting = true };

    [Fact]
    public void A_lossy_file_that_is_not_converted_is_trimmed_only_when_the_library_asks()
    {
        var mp3 = AudioFile("mp3", audioBitrateKbps: 128, relativePath: "Music/Album/Track.mp3");

        var trimmed = CandidateEvaluator.Evaluate(mp3, TrimsOnly);
        var leftAlone = CandidateEvaluator.Evaluate(mp3, TrimsOnly with { TrimSilenceWithoutConverting = false });
        var notTrimming = CandidateEvaluator.Evaluate(mp3, TrimsOnly with { TrimAudioSilence = false });

        Assert.True(trimmed.IsEligible);
        Assert.True(trimmed.TrimsOnly);
        Assert.Contains("Trims silence only", trimmed.Reason);
        Assert.False(leftAlone.IsEligible);
        Assert.False(notTrimming.IsEligible);
    }

    [Fact]
    public void A_file_that_is_converted_is_not_a_trim_only_job()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("flac"), TrimsOnly);

        Assert.True(decision.IsEligible);
        Assert.False(decision.TrimsOnly);
        Assert.Null(CandidateEvaluator.TrimOnlyPlanFor(AudioFile("flac"), TrimsOnly));
    }

    [Fact]
    public void Every_reason_a_file_is_not_converted_can_lead_to_a_trim_only_job()
    {
        var already = AudioFile("opus", audioBitrateKbps: 256, relativePath: "Music/Album/Track.opus");
        var lossyLeftAlone = AudioFile("opus", audioBitrateKbps: 320, relativePath: "Music/Album/Track.opus");
        var artBlocksConversion = AudioFile("flac", attachedPictureCount: 1);
        var tooSmallToSave = AudioFile("mp3", sizeBytes: 3L * 1024 * 1024, audioBitrateKbps: 320, relativePath: "Music/Album/Track.mp3");

        Assert.True(CandidateEvaluator.Evaluate(already, TrimsOnly with { TargetAudioCodec = "opus" }).TrimsOnly);
        Assert.True(CandidateEvaluator.Evaluate(artBlocksConversion, TrimsOnly with { TargetAudioCodec = "opus" }).TrimsOnly);
        Assert.All([lossyLeftAlone, tooSmallToSave],
            media => Assert.True(CandidateEvaluator.Evaluate(media, TrimsOnly).TrimsOnly));
        // An M4A already in the target codec is not converted, and is not trimmed without converting either.
        var m4a = CandidateEvaluator.Evaluate(AudioFile("aac", audioBitrateKbps: 256, relativePath: "Music/Album/Track.m4a"), TrimsOnly);
        Assert.False(m4a.IsEligible);
        Assert.EndsWith("M4A files are not yet trimmed without converting: it has not been proved that their audio and tags come through a trim unchanged.", m4a.Reason);
        Assert.Equal(new Optimisarr.Core.Queue.AudioTrimOnlyPlan(Optimisarr.Core.Queue.AudioTrimOnlyMethod.LosslessReencode, "flac", "flac"),
            CandidateEvaluator.TrimOnlyPlanFor(artBlocksConversion, TrimsOnly with { TargetAudioCodec = "opus" }));
    }

    [Fact]
    public void A_file_that_cannot_be_trimmed_without_converting_says_both_why_it_is_not_converted_and_not_trimmed()
    {
        var decision = CandidateEvaluator.Evaluate(
            AudioFile("vorbis", audioBitrateKbps: 128, relativePath: "Music/Album/Track.ogg"), TrimsOnly);

        Assert.False(decision.IsEligible);
        Assert.False(decision.TrimsOnly);
        Assert.Contains("lossy", decision.Reason);
        Assert.Contains("cannot be trimmed without converting", decision.Reason);
    }

    [Fact]
    public void A_file_with_no_audio_or_one_excluded_by_the_library_is_never_trimmed()
    {
        var noAudio = new MediaProperties(null, null, null, null, 40L * 1024 * 1024, false, "Music/Track.mp3", Kind: MediaKind.Audio);
        var excluded = TrimsOnly with { SkipSourceCodecs = ["mp3"] };
        var mp3 = AudioFile("mp3", audioBitrateKbps: 128, relativePath: "Music/Album/Track.mp3");

        Assert.False(CandidateEvaluator.Evaluate(noAudio, TrimsOnly).IsEligible);
        Assert.False(CandidateEvaluator.Evaluate(mp3, excluded).IsEligible);
        Assert.False(CandidateEvaluator.Evaluate(mp3 with { OptimisedMarker = "v1" }, TrimsOnly).IsEligible);
    }

    [Fact]
    public void A_tiny_audio_file_is_below_the_minimum_size()
    {
        var decision = CandidateEvaluator.Evaluate(AudioFile("flac", sizeBytes: 1024 * 1024), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("minimum size", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_lossless_image_is_not_silently_converted_to_lossy_jpeg()
    {
        var decision = CandidateEvaluator.Evaluate(ImageFile("png", pixelFormat: "rgb24", bitsPerRawSample: 8), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("lossy", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_animated_image_is_left_untouched()
    {
        // A multi-frame GIF is really a short video; the still pipeline would flatten it.
        var decision = CandidateEvaluator.Evaluate(ImageFile("gif", frameCount: 36), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Animated", decision.Reason);
    }

    [Fact]
    public void A_single_frame_lossless_image_is_eligible_for_lossless_webp()
    {
        var rules = Hevc with { TargetImageFormat = "webp" };
        var decision = CandidateEvaluator.Evaluate(
            ImageFile("png", frameCount: 1, pixelFormat: "rgba", bitsPerRawSample: 8), rules);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void An_animated_capable_image_with_unknown_frame_count_is_left_untouched()
    {
        var rules = Hevc with { ReencodeLossyImages = true };

        var decision = CandidateEvaluator.Evaluate(ImageFile("webp", frameCount: null), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("frame count", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("rgba", 8, "alpha")]
    [InlineData("rgb48be", 16, "bit depth")]
    public void Jpeg_conversion_rejects_structural_image_loss_even_with_lossy_opt_in(
        string pixelFormat, int bitsPerRawSample, string expectedReason)
    {
        var rules = Hevc with { ReencodeLossyImages = true };

        var decision = CandidateEvaluator.Evaluate(
            ImageFile("png", pixelFormat: pixelFormat, bitsPerRawSample: bitsPerRawSample), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains(expectedReason, decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Webp_conversion_rejects_a_high_bit_depth_source()
    {
        var rules = Hevc with { TargetImageFormat = "webp" };

        var decision = CandidateEvaluator.Evaluate(
            ImageFile("png", frameCount: 1, pixelFormat: "rgb48be", bitsPerRawSample: 16), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("bit depth", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tiff_is_left_untouched_when_page_count_cannot_be_proven()
    {
        var rules = Hevc with { TargetImageFormat = "webp" };

        var decision = CandidateEvaluator.Evaluate(ImageFile("tiff", pixelFormat: "rgb24"), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("multi-page", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_lossy_image_is_left_untouched_by_default()
    {
        // A WebP source is lossy and not the (JPEG) target, so re-encoding it risks generational
        // loss; the conservative default leaves it alone.
        var decision = CandidateEvaluator.Evaluate(ImageFile("webp", frameCount: 1), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("left untouched", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_lossy_image_is_eligible_once_the_library_opts_into_re_encoding_it()
    {
        var rules = Hevc with { ReencodeLossyImages = true };

        var decision = CandidateEvaluator.Evaluate(
            ImageFile("webp", frameCount: 1, pixelFormat: "yuv420p", bitsPerRawSample: 8), rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("jpeg", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_image_already_in_the_target_format_is_skipped()
    {
        // ffprobe reports a .jpg still as the "mjpeg" codec; the default target is JPEG.
        var decision = CandidateEvaluator.Evaluate(ImageFile("mjpeg"), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Already", decision.Reason);
    }

    [Fact]
    public void A_tiny_image_is_below_the_minimum_size()
    {
        var decision = CandidateEvaluator.Evaluate(ImageFile("png", sizeBytes: 16 * 1024), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("minimum size", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_tagged_by_optimisarr_is_skipped_even_when_otherwise_eligible()
    {
        // h264 into an HEVC library would normally be eligible; the embedded mark wins.
        var decision = CandidateEvaluator.Evaluate(File(videoCodec: "h264", optimisedMarker: "0.4.2"), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Already optimised", decision.Reason);
    }

    [Fact]
    public void Reencode_to_target_codec_is_eligible()
    {
        var decision = CandidateEvaluator.Evaluate(File(videoCodec: "h264"), Hevc);

        Assert.True(decision.IsEligible);
        Assert.Contains("h264", decision.Reason);
        Assert.Contains("hevc", decision.Reason);
    }

    [Fact]
    public void H264_target_skips_a_ten_bit_source_before_transcoding()
    {
        var h264 = RuleProfileDefaults.For(RuleProfile.CompatibilityH264);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "hevc", pixelFormat: "yuv420p10le", bitsPerRawSample: 10),
            h264);

        Assert.False(decision.IsEligible);
        Assert.Contains("limited to 8-bit", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("10-bit", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HEVC", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AV1", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void H264_target_keeps_an_eight_bit_source_eligible()
    {
        var h264 = RuleProfileDefaults.For(RuleProfile.CompatibilityH264);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "hevc", pixelFormat: "yuv420p", bitsPerRawSample: 8),
            h264);

        Assert.True(decision.IsEligible);
    }

    [Theory]
    [InlineData("h264")]
    [InlineData("avc")]
    [InlineData("x264")]
    public void Custom_h264_aliases_cannot_bypass_the_ten_bit_guard(string targetCodec)
    {
        var custom = Hevc with { TargetVideoCodec = targetCodec };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "hevc", pixelFormat: "yuv420p10le", bitsPerRawSample: 10),
            custom);

        Assert.False(decision.IsEligible);
        Assert.Contains("limited to 8-bit", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void H264_target_skips_a_source_whose_bit_depth_cannot_be_proven()
    {
        var h264 = RuleProfileDefaults.For(RuleProfile.CompatibilityH264);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "hevc", pixelFormat: null, bitsPerRawSample: null),
            h264);

        Assert.False(decision.IsEligible);
        Assert.Contains("bit depth could not be confirmed", decision.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("re-probe", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    // ~1.6 Mbps for 1080p ≈ 0.8 bits per pixel-second — well below the HEVC profile's 1.0 floor.
    // 570 MB over 2842 s = 1.61 Mbps; the file is already so compressed a re-encode won't beat it.
    private static MediaProperties AlreadyEfficientH264() =>
        File(videoCodec: "h264", width: 1920, height: 1080, sizeBytes: 570_000_000L, durationSeconds: 2842);

    [Fact]
    public void An_already_efficiently_encoded_source_is_skipped_before_transcoding()
    {
        var decision = CandidateEvaluator.Evaluate(AlreadyEfficientH264(), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("efficiently encoded", decision.Reason);
    }

    [Fact]
    public void A_healthy_bitrate_source_is_still_eligible()
    {
        // ~8 Mbps for 1080p (a typical Blu-ray h264) is well above the floor — re-encoding saves space.
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", width: 1920, height: 1080, sizeBytes: 2_800_000_000L, durationSeconds: 2842),
            Hevc);

        Assert.True(decision.IsEligible);
        Assert.Contains("hevc", decision.Reason);
    }

    [Fact]
    public void A_source_with_unknown_duration_is_left_eligible_so_the_size_gate_decides()
    {
        // Without a duration the bitrate cannot be measured; stay conservative and let the encode run,
        // where the size-saving verification gate is the backstop.
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", sizeBytes: 570_000_000L, durationSeconds: null), Hevc);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void A_profile_with_no_efficiency_floor_does_not_skip_a_low_bitrate_source()
    {
        // AV1 is efficient enough to shrink even a low-bitrate source, so its profile sets no floor.
        var av1 = RuleProfileDefaults.For(RuleProfile.ExperimentalAv1);

        var decision = CandidateEvaluator.Evaluate(AlreadyEfficientH264(), av1);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void File_already_in_target_codec_is_skipped()
    {
        var decision = CandidateEvaluator.Evaluate(File(videoCodec: "hevc"), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Already", decision.Reason);
    }

    [Fact]
    public void An_oversized_same_codec_file_is_eligible_when_the_library_opts_in_by_size()
    {
        // Target is HEVC and the file is already HEVC, but it is a 30 GB remux and the library opted
        // in to re-encoding same-codec files above 20 GB — so it should be picked up to shrink.
        var rules = Hevc with { ReencodeSameCodecAboveBytes = 20L * 1024 * 1024 * 1024 };
        var huge = File(videoCodec: "hevc", sizeBytes: 30L * 1024 * 1024 * 1024);

        var decision = CandidateEvaluator.Evaluate(huge, rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("re-encoding to shrink", decision.Reason);
    }

    [Fact]
    public void A_same_codec_file_below_the_opt_in_threshold_is_still_skipped()
    {
        // Opted in above 20 GB, but this HEVC file is only 5 GB — left untouched.
        var rules = Hevc with { ReencodeSameCodecAboveBytes = 20L * 1024 * 1024 * 1024 };
        var small = File(videoCodec: "hevc", sizeBytes: 5L * 1024 * 1024 * 1024);

        var decision = CandidateEvaluator.Evaluate(small, rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("Already", decision.Reason);
    }

    [Fact]
    public void File_without_a_video_stream_is_skipped()
    {
        var decision = CandidateEvaluator.Evaluate(File(videoCodec: null), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("video", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void File_below_minimum_size_is_skipped()
    {
        var decision = CandidateEvaluator.Evaluate(File(sizeBytes: 10 * 1024 * 1024), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("minimum size", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hdr_file_is_skipped_when_profile_excludes_hdr()
    {
        var decision = CandidateEvaluator.Evaluate(File(isHdr: true), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("HDR", decision.Reason);
    }

    [Fact]
    public void Hdr_file_is_eligible_when_profile_allows_hdr()
    {
        var av1 = RuleProfileDefaults.For(RuleProfile.ExperimentalAv1);

        var decision = CandidateEvaluator.Evaluate(File(videoCodec: "h264", isHdr: true), av1);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Dolby_vision_file_is_left_untouched_by_default_even_when_hdr_is_allowed()
    {
        // The AV1 profile allows HDR, so only the Dolby Vision guard can stop this — a re-encode
        // would drop the DV layer and a Profile 5 source comes out green/pink.
        var av1 = RuleProfileDefaults.For(RuleProfile.ExperimentalAv1);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", isHdr: true, isDolbyVision: true), av1);

        Assert.False(decision.IsEligible);
        Assert.Contains("Dolby Vision", decision.Reason);
    }

    [Fact]
    public void Dolby_vision_file_is_eligible_when_the_library_opts_in()
    {
        var av1 = RuleProfileDefaults.For(RuleProfile.ExperimentalAv1) with { OptimiseDolbyVision = true };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", isHdr: true, isDolbyVision: true), av1);

        Assert.True(decision.IsEligible);
    }

    [Theory]
    [InlineData(RuleProfile.ConservativeHevc)]
    [InlineData(RuleProfile.CompatibilityH264)]
    [InlineData(RuleProfile.ExperimentalAv1)]
    public void A_video_with_embedded_cover_art_is_not_re_encoded(RuleProfile profile)
    {
        // A re-encode drops the cover art or copies it in as an ordinary video track, and the
        // artwork check then refuses the result (#598). Skipping first saves the encode and keeps
        // the file out of automatic exclusion.
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264") with { AttachedPictureCount = 1 }, RuleProfileDefaults.For(profile));

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason);
    }

    [Theory]
    [InlineData("Movies/Example.mp4", RuleProfile.ConservativeHevc)]
    [InlineData("Movies/Example.mov", RuleProfile.CompatibilityH264)]
    public void An_mp4_family_video_with_cover_art_is_re_encoded_into_mp4(string relativePath, RuleProfile profile)
    {
        // Its tags and cover art are copied in as the source's own boxes, and verified as those (#598).
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "mpeg4", container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: relativePath) with { AttachedPictureCount = 1 },
            RuleProfileDefaults.For(profile));

        Assert.True(decision.IsEligible, decision.Reason);
    }

    [Fact]
    public void An_mp4_video_whose_tags_cannot_be_copied_keeps_its_cover_art_by_being_skipped()
    {
        var media = File(videoCodec: "mpeg4", container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: "Movies/Example.mp4")
            with { AttachedPictureCount = 2, Mp4TagRefusal = "it has 2 pictures marked as cover art but only 1 in its tags, such as chapter pictures, and only those can be kept" };

        var decision = CandidateEvaluator.Evaluate(media, RuleProfileDefaults.For(RuleProfile.ConservativeHevc));

        Assert.False(decision.IsEligible);
        Assert.Equal("Embedded cover art — it has 2 pictures marked as cover art but only 1 in its tags, such as chapter pictures, "
            + "and only those can be kept, so the file is left untouched (#598)", decision.Reason);
    }

    [Fact]
    public void An_mp4_video_without_cover_art_is_re_encoded_even_when_its_tags_cannot_be_copied() =>
        // Its tags are written by FFmpeg as before #598.
        Assert.True(CandidateEvaluator.Evaluate(
            File(videoCodec: "mpeg4", container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: "Movies/Example.mp4") with { Mp4TagRefusal = "its tags can't be read exactly (x)" },
            RuleProfileDefaults.For(RuleProfile.ConservativeHevc)).IsEligible);

    [Fact]
    public void A_mov_with_cover_art_whose_copied_audio_forces_matroska_is_skipped()
    {
        // The resolver writes copied TrueHD into Matroska, which cannot keep the cover (#598 review).
        var media = File(videoCodec: "mpeg4", container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: "Movies/Example.mov")
            with { AttachedPictureCount = 1, AudioCodecSummary = "truehd" };

        var copyingAudio = RuleProfileDefaults.For(RuleProfile.ConservativeHevc) with { VideoAudioCodec = null };

        var decision = CandidateEvaluator.Evaluate(media, copyingAudio);

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason);
        // Converting the audio keeps MP4, and the cover with it.
        Assert.True(CandidateEvaluator.Evaluate(media, RuleProfileDefaults.For(RuleProfile.ConservativeHevc)).IsEligible);
    }

    [Fact]
    public void An_mp4_video_with_cover_art_is_not_re_encoded_into_matroska()
    {
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: "Movies/Example.mp4") with { AttachedPictureCount = 1 },
            RuleProfileDefaults.For(RuleProfile.ExperimentalAv1));

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason);
    }

    [Fact]
    public void Track_cleanup_keeps_the_cover_art_of_an_mp4()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with { KeepSubtitleLanguages = new[] { "eng" } };
        var media = File(container: "mov,mp4,m4a,3gp,3g2,mj2", relativePath: "Movies/Example.m4v")
            with { SubtitleLanguages = new string?[] { "fra" }, AttachedPictureCount = 2 };

        Assert.True(CandidateEvaluator.Evaluate(media, rules).IsEligible);
    }

    [Fact]
    public void Track_cleanup_skips_a_video_with_embedded_cover_art()
    {
        // A stream copy drops an MP4's cover art or turns a Matroska cover into an ordinary video
        // track, so the artwork check would refuse the rewrite (#598).
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with { KeepSubtitleLanguages = new[] { "eng" } };
        var media = File() with { SubtitleLanguages = new string?[] { "fra" }, AttachedPictureCount = 1 };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason);
        Assert.DoesNotContain("re-encode", decision.Reason);
    }

    [Fact]
    public void A_remux_skips_a_video_with_embedded_cover_art()
    {
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "avi") with { AttachedPictureCount = 1 },
            RuleProfileDefaults.For(RuleProfile.RemuxCleanup));

        Assert.False(decision.IsEligible);
        Assert.Contains("cover art", decision.Reason);
    }

    [Fact]
    public void A_remux_with_nothing_to_do_keeps_that_reason_for_a_video_with_cover_art()
    {
        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "matroska,webm") with { AttachedPictureCount = 1 },
            RuleProfileDefaults.For(RuleProfile.RemuxCleanup));

        Assert.Contains("Already in the target container", decision.Reason);
    }

    [Fact]
    public void File_above_resolution_limit_is_skipped()
    {
        var rules = Hevc with { MaxHeight = 1080 };

        var decision = CandidateEvaluator.Evaluate(File(height: 2160), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("2160", decision.Reason);
    }

    [Fact]
    public void File_under_an_excluded_path_is_skipped()
    {
        var rules = Hevc with { ExcludePathSegments = new[] { "Extras" } };

        var decision = CandidateEvaluator.Evaluate(File(relativePath: "Movies/Example/Extras/clip.mkv"), rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("Extras", decision.Reason);
    }

    [Theory]
    [InlineData("Music/Live/Demos/Track.flac", "demos")]
    [InlineData("Music/Demos/Track.mp3", "Demos")]
    public void Music_under_an_excluded_path_is_neither_converted_nor_trimmed(string path, string excluded)
    {
        var track = AudioFile(Path.GetExtension(path)[1..], audioBitrateKbps: 320, relativePath: path);
        var rules = TrimsOnly with { ReencodeLossyAudio = true };
        Assert.True(CandidateEvaluator.Evaluate(track, rules).IsEligible);
        Assert.True(CandidateEvaluator.Evaluate(track, rules with { ReencodeLossyAudio = false }).IsEligible);

        foreach (var converts in new[] { true, false })
        {
            var decision = CandidateEvaluator.Evaluate(track,
                rules with { ReencodeLossyAudio = converts, ExcludePathSegments = ["Interviews", excluded] });

            Assert.False(decision.IsEligible);
            Assert.Equal($"Path excluded by rule: \"{excluded}\"", decision.Reason);
        }
    }

    [Fact]
    public void An_image_under_an_excluded_path_is_skipped()
    {
        var rules = Hevc with { TargetImageFormat = "webp" };
        var picture = ImageFile("png", frameCount: 1, pixelFormat: "rgb24", bitsPerRawSample: 8);
        Assert.True(CandidateEvaluator.Evaluate(picture, rules).IsEligible);

        var decision = CandidateEvaluator.Evaluate(picture, rules with { ExcludePathSegments = ["photos/2024"] });

        Assert.False(decision.IsEligible);
        Assert.Equal("Path excluded by rule: \"photos/2024\"", decision.Reason);
    }

    [Fact]
    public void Path_exclusion_is_checked_before_codec()
    {
        // An already-target file under an excluded path should report the path reason,
        // because exclusions are the operator's explicit intent.
        var rules = Hevc with { ExcludePathSegments = new[] { "Extras" } };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "hevc", relativePath: "Movies/Extras/clip.mkv"),
            rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("Extras", decision.Reason);
    }

    [Fact]
    public void Remux_profile_is_eligible_for_a_non_matroska_container()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "avi"),
            remux);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void Remux_profile_skips_a_file_already_in_a_clean_container()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup);

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "matroska,webm"),
            remux);

        Assert.False(decision.IsEligible);
        Assert.Contains("container", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Remux_profile_is_eligible_for_a_clean_container_with_removable_audio_languages()
    {
        // The container is already right, but the kept-languages rule would strip a track —
        // exactly the cleanup this profile exists for.
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "matroska,webm") with
            {
                AudioLanguages = new string?[] { "eng", "fra" }
            },
            remux);

        Assert.True(decision.IsEligible);
        Assert.Contains("audio track", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Remux_profile_still_skips_a_clean_container_when_no_track_is_removable()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "matroska,webm") with
            {
                AudioLanguages = new string?[] { "eng", "und" }
            },
            remux);

        Assert.False(decision.IsEligible);
    }

    [Fact]
    public void Remux_profile_stays_conservative_when_track_languages_are_unknown()
    {
        // A file probed before languages were captured reports null; a clean container must
        // not become eligible on data we don't have.
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var decision = CandidateEvaluator.Evaluate(
            File(videoCodec: "h264", container: "matroska,webm"),
            remux);

        Assert.False(decision.IsEligible);
    }

    [Fact]
    public void Remux_cleanup_offers_a_container_clean_file_with_removable_subtitles()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File() with
        {
            SubtitleLanguages = new string?[] { "eng", "fra" }
        };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("1 subtitle track(s) (fra)", decision.Reason);
    }

    [Fact]
    public void Track_cleanup_counts_subtitle_removals_toward_eligibility()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File() with { SubtitleLanguages = new string?[] { "fra", "spa" } };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("2 subtitle track(s) (fra, spa)", decision.Reason);
    }

    [Fact]
    public void Track_cleanup_names_both_kinds_of_removals_in_one_reason()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" },
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File() with
        {
            AudioLanguages = new string?[] { "eng", "fra", "deu" },
            SubtitleLanguages = new string?[] { "spa" }
        };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.True(decision.IsEligible);
        Assert.Contains("2 audio track(s) (fra, deu) + 1 subtitle track(s) (spa)", decision.Reason);
    }

    [Fact]
    public void Track_cleanup_skips_everything_when_no_kept_languages_are_configured()
    {
        var media = File() with { AudioLanguages = new string?[] { "eng", "fra" } };
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup);

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("nothing to remove", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Track_cleanup_is_eligible_only_when_tracks_are_removable()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var removable = File() with { AudioLanguages = new string?[] { "eng", "fra" } };
        var clean = File() with { AudioLanguages = new string?[] { "eng" } };

        var eligible = CandidateEvaluator.Evaluate(removable, rules);
        Assert.True(eligible.IsEligible);
        Assert.Contains("1 audio track(s) (fra)", eligible.Reason);
        Assert.False(CandidateEvaluator.Evaluate(clean, rules).IsEligible);
    }

    [Fact]
    public void Track_cleanup_stays_conservative_when_languages_were_never_captured()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };
        var media = File() with { AudioLanguages = null };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.False(decision.IsEligible);
        Assert.Contains("re-probe", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Track_cleanup_never_sends_audio_or_images_to_their_encode_pipelines()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        Assert.False(CandidateEvaluator.Evaluate(AudioFile("flac"), rules).IsEligible);
        Assert.False(CandidateEvaluator.Evaluate(
            ImageFile("png", frameCount: 1, pixelFormat: "rgb24"), rules).IsEligible);
    }

    [Fact]
    public void Track_cleanup_can_stream_copy_dolby_vision_without_the_reencode_opt_in()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File(isHdr: true, isDolbyVision: true) with
        {
            SubtitleLanguages = new string?[] { "eng", "fra" }
        };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.True(decision.IsEligible);
    }

    [Theory]
    [InlineData("Movies/Example (2020)/Example.mp4")]
    [InlineData("Movies/Example (2020)/Example.M4V")]
    [InlineData("Movies/Example (2020)/Example.mov")]
    public void Track_cleanup_leaves_dolby_vision_in_an_mp4_family_file_untouched(string relativePath)
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File(container: "mov,mp4,m4a,3gp,3g2,mj2", isHdr: true, isDolbyVision: true, relativePath: relativePath) with
        {
            SubtitleLanguages = new string?[] { "eng", "fra" }
        };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.False(decision.IsEligible);
        Assert.StartsWith("Dolby Vision", decision.Reason);
        Assert.Contains("MP4", decision.Reason);
    }

    [Fact]
    public void A_dolby_vision_mp4_with_nothing_to_remove_keeps_that_reason()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with { KeepSubtitleLanguages = new[] { "eng" } };
        var media = File(container: "mov,mp4,m4a,3gp,3g2,mj2", isHdr: true, isDolbyVision: true,
            relativePath: "Movies/Example (2020)/Example.mp4") with { SubtitleLanguages = new string?[] { "eng" } };

        var decision = CandidateEvaluator.Evaluate(media, rules);

        Assert.False(decision.IsEligible);
        Assert.StartsWith("No removable tracks", decision.Reason);
    }

    [Theory]
    [InlineData("Movies/Example (2020)/Example.mp4", "mov,mp4,m4a,3gp,3g2,mj2", false)]
    [InlineData("Movies/Example (2020)/Example.m4v", "mov,mp4,m4a,3gp,3g2,mj2", false)]
    [InlineData("Movies/Example (2020)/Example.mov", "mov,mp4,m4a,3gp,3g2,mj2", false)]
    [InlineData("Movies/Example (2020)/Example.mkv", "matroska,webm", true)]
    [InlineData("Movies/Example (2020)/Example.ts", "mpegts", true)]
    public void A_same_as_source_remux_refuses_dolby_vision_only_where_the_copy_stays_mp4(string relativePath, string container, bool eligible)
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            TargetContainer = "source",
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File(container: container, isHdr: true, isDolbyVision: true, relativePath: relativePath) with
        {
            SubtitleLanguages = new string?[] { "eng", "fra" }
        };

        var decision = CandidateEvaluator.Evaluate(media, remux);

        if (eligible) Assert.False(decision.Reason.StartsWith("Dolby Vision", StringComparison.Ordinal), decision.Reason);
        else Assert.StartsWith("Dolby Vision", decision.Reason);
    }

    [Fact]
    public void A_remux_into_mp4_leaves_dolby_vision_untouched()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with { TargetContainer = "mp4" };

        var decision = CandidateEvaluator.Evaluate(File(isHdr: true, isDolbyVision: true), remux);

        Assert.False(decision.IsEligible);
        Assert.StartsWith("Dolby Vision", decision.Reason);
    }

    [Fact]
    public void A_remux_of_dolby_vision_into_matroska_stays_eligible()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup);

        var decision = CandidateEvaluator.Evaluate(
            File(container: "mov,mp4,m4a,3gp,3g2,mj2", isHdr: true, isDolbyVision: true,
                relativePath: "Movies/Example (2020)/Example.mp4"),
            remux);

        Assert.True(decision.IsEligible);
    }

    [Fact]
    public void An_mp4_without_dolby_vision_still_gets_track_cleanup()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepSubtitleLanguages = new[] { "eng" }
        };
        var media = File(container: "mov,mp4,m4a,3gp,3g2,mj2", isHdr: true,
            relativePath: "Movies/Example (2020)/Example.mp4") with
        {
            SubtitleLanguages = new string?[] { "eng", "fra" }
        };

        Assert.True(CandidateEvaluator.Evaluate(media, rules).IsEligible);
    }

    [Theory]
    [InlineData("tt")]
    [InlineData("bb")]
    [InlineData("tb")]
    [InlineData("bt")]
    public void An_interlaced_source_is_not_re_encoded(string fieldOrder)
    {
        var decision = CandidateEvaluator.Evaluate(InterlaceCandidate(fieldOrder), Hevc);

        Assert.False(decision.IsEligible);
        Assert.Contains("Interlaced", decision.Reason);
        Assert.Contains(fieldOrder, decision.Reason);
    }

    [Theory]
    [InlineData("progressive")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void A_source_not_reported_as_interlaced_stays_eligible(string? fieldOrder) =>
        Assert.True(CandidateEvaluator.Evaluate(InterlaceCandidate(fieldOrder), Hevc).IsEligible);

    [Fact]
    public void Track_cleanup_of_an_interlaced_source_stays_available_because_it_copies_the_video()
    {
        var rules = Hevc with { TargetVideoCodec = null, KeepAudioLanguages = ["eng"] };

        var decision = CandidateEvaluator.Evaluate(InterlaceCandidate("tt") with { AudioLanguages = ["eng", "fra"] }, rules);

        Assert.DoesNotContain("Interlaced", decision.Reason);
    }

    private static MediaProperties InterlaceCandidate(string? fieldOrder) => File() with { FieldOrder = fieldOrder };

    [Theory]
    [InlineData("tt")]
    [InlineData("tb")]
    public void A_library_that_deinterlaces_takes_an_interlaced_source(string fieldOrder) =>
        Assert.True(CandidateEvaluator.Evaluate(InterlaceCandidate(fieldOrder), Hevc with { DeinterlaceVideo = true }).IsEligible);

    [Theory]
    [InlineData(true, "tt", true)]
    [InlineData(true, "bt", true)]
    [InlineData(true, "progressive", false)]
    [InlineData(true, "unknown", false)]
    [InlineData(true, null, false)]
    [InlineData(false, "tt", false)]
    public void Only_a_reported_interlaced_source_in_an_opted_in_library_is_deinterlaced(bool optedIn, string? fieldOrder, bool expected) =>
        Assert.Equal(expected, VideoFieldOrder.Deinterlaces(optedIn, fieldOrder));
}
