using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;

namespace Optimisarr.Tests;

public sealed class TranscodeSpecResolverTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Only_explicit_quality_first_opt_in_allows_lossy_webp_from_a_lossless_source(bool adaptive, bool lossless)
    {
        var rules = Hevc with { TargetImageFormat = "webp", ImageQuality = 80 };
        var spec = TranscodeSpecResolver.Resolve(rules, "/data/photo.png", "photo.png", "/work", false, null, null,
            kind: MediaKind.Image, sourceImageCodec: "png", adaptiveImageQuality: adaptive);
        Assert.Equal(lossless, spec.ImageLossless);
        Assert.Equal(80, spec.ImageQuality);
        Assert.Equal("libwebp", spec.ImageEncoder);
    }

    private static readonly RuleSettings Hevc = RuleProfileDefaults.For(RuleProfile.ConservativeHevc);

    [Fact]
    public void Carries_fresh_subtitle_codecs_into_the_encode_and_fallback_container_plan()
    {
        var spec = TranscodeSpecResolver.Resolve(Hevc, "/data/film.mp4", "film.mp4", "/work",
            false, 23, "medium", sourceHasImageSubtitles: true,
            sourceSubtitleCodecs: ["mov_text", "hdmv_pgs_subtitle"]);
        Assert.EndsWith(".mkv", spec.OutputPath);
        Assert.Equal(["mov_text", "hdmv_pgs_subtitle"], spec.SourceSubtitleCodecs);
        var args = FfmpegCommandBuilder.Build(spec);
        Assert.Contains("-c:s:0", args);
        Assert.DoesNotContain("-c:s:1", args);
    }

    [Theory]
    [InlineData("film.mp4", null, true)]
    [InlineData("film.m4v", "source", true)]
    [InlineData("film.mov", null, true)]
    [InlineData("film.mov", "mp4", true)]
    [InlineData("film.mkv", "mp4", false)]
    [InlineData("film.mp4", "mkv", false)]
    [InlineData("film.avi", "source", false)]
    public void Copies_the_source_tags_only_from_one_mp4_family_file_into_another(string relativePath, string? container, bool copies)
    {
        var spec = TranscodeSpecResolver.Resolve(Hevc with { TargetContainer = container }, "/data/" + relativePath, relativePath, "/work",
            false, 23, "medium");

        Assert.Equal(copies, spec.CopiesSourceMp4Tags);
    }

    [Fact]
    public void Tags_that_cannot_be_copied_are_left_to_ffmpeg_as_before()
    {
        var spec = TranscodeSpecResolver.Resolve(Hevc with { TargetContainer = null }, "/data/film.mp4", "film.mp4", "/work", false, 23, "medium",
            sourceMp4TagsCopyable: false);

        Assert.False(spec.CopiesSourceMp4Tags);
        Assert.Equal("use_metadata_tags", FfmpegCommandBuilder.Build(spec, optimisedMarker: "1.2.3")[^2]);
    }

    [Fact]
    public void A_source_whose_subtitles_force_matroska_does_not_copy_mp4_tags()
    {
        var spec = TranscodeSpecResolver.Resolve(Hevc, "/data/film.mp4", "film.mp4", "/work", false, 23, "medium", sourceHasImageSubtitles: true);

        Assert.EndsWith(".mkv", spec.OutputPath);
        Assert.False(spec.CopiesSourceMp4Tags);
    }

    [Fact]
    public void Carries_the_source_channel_layout_into_an_opus_encode()
    {
        var rules = Hevc with { VideoAudioCodec = "opus" };

        var spec = TranscodeSpecResolver.Resolve(rules, "/data/film.mkv", "film.mkv", "/work",
            false, 23, "medium", sourceAudioChannelLayout: "5.1(side)");

        Assert.Equal("5.1(side)", spec.SourceAudioChannelLayout);
        var args = FfmpegCommandBuilder.Build(spec);
        Assert.Equal("channelmap=channel_layout=5.1", args[Array.IndexOf(args.ToArray(), "-af") + 1]);
    }

    [Fact]
    public void Leaves_the_channel_layout_alone_when_the_library_turns_the_conversion_off()
    {
        var rules = Hevc with { VideoAudioCodec = "opus", NormalizeOpusChannelLayout = false };

        var spec = TranscodeSpecResolver.Resolve(rules, "/data/film.mkv", "film.mkv", "/work",
            false, 23, "medium", sourceAudioChannelLayout: "5.1(side)");

        Assert.False(spec.NormalizeOpusChannelLayout);
        Assert.DoesNotContain("-af", FfmpegCommandBuilder.Build(spec));
    }

    [Fact]
    public void Output_goes_under_the_work_root_with_the_target_container_extension()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/films/Movie/Movie.avi", relativePath: "Movie/Movie.avi",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Equal("/data/films/Movie/Movie.avi", spec.InputPath);
        // The Conservative HEVC profile targets MP4 for broad device compatibility.
        Assert.Equal("/work/Movie/Movie.mp4", spec.OutputPath);
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData(".m4v")]
    [InlineData("mov")]
    public void Falls_back_to_mkv_when_an_mp4_family_target_meets_image_subtitles(string container)
    {
        // MP4 can't store PGS/VobSub, so a source with image subtitles must go to MKV instead.
        var rules = Hevc with { TargetContainer = container };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            kind: MediaKind.Video, sourceHasImageSubtitles: true);

        Assert.Equal("/work/Movie/Movie.mkv", spec.OutputPath);
    }

    [Fact]
    public void Keeps_the_mkv_target_when_image_subtitles_are_already_container_compatible()
    {
        var rules = Hevc with { TargetContainer = "mkv" };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            kind: MediaKind.Video, sourceHasImageSubtitles: true);

        Assert.Equal("/work/Movie/Movie.mkv", spec.OutputPath);
    }

    [Fact]
    public void Removes_audio_tracks_outside_the_kept_languages()
    {
        var rules = Hevc with { KeepAudioLanguages = new[] { "eng" } };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceAudioLanguages: new string?[] { "fra", "eng", "und" });

        Assert.Equal(new[] { 0 }, spec.RemoveAudioStreamIndexes);
    }

    [Fact]
    public void Removes_no_audio_tracks_when_the_source_languages_are_unknown()
    {
        // A file probed before languages were captured has no per-track data; the rule
        // stays a no-op rather than guessing.
        var rules = Hevc with { KeepAudioLanguages = new[] { "eng" } };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceAudioLanguages: null);

        Assert.Null(spec.RemoveAudioStreamIndexes);
    }

    [Fact]
    public void Removes_no_audio_tracks_when_no_languages_are_kept()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceAudioLanguages: new string?[] { "fra", "eng" });

        Assert.Null(spec.RemoveAudioStreamIndexes);
    }

    [Fact]
    public void A_remux_spec_still_removes_audio_tracks_outside_the_kept_languages()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.RemuxCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.avi", relativePath: "Movie/Movie.avi",
            workRoot: "/work", sourceIsHdr: false, crf: null, preset: null,
            sourceAudioLanguages: new string?[] { "eng", "spa" });

        Assert.Null(spec.VideoCodec);
        Assert.Equal(new[] { 1 }, spec.RemoveAudioStreamIndexes);
    }

    [Fact]
    public void Keeps_the_mp4_target_when_there_are_no_image_subtitles()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            kind: MediaKind.Video, sourceHasImageSubtitles: false);

        Assert.Equal("/work/Movie/Movie.mp4", spec.OutputPath);
    }

    [Fact]
    public void Falls_back_to_mkv_when_an_mp4_target_meets_copied_mp4_incompatible_audio()
    {
        // A TrueHD track copied (no audio re-encode) into MP4 aborts the encode, so go to MKV.
        var rules = Hevc with { VideoAudioCodec = null };
        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            kind: MediaKind.Video, sourceHasMp4IncompatibleAudio: true);

        Assert.Equal("/work/Movie/Movie.mkv", spec.OutputPath);
    }

    [Fact]
    public void Keeps_the_mp4_target_when_incompatible_audio_is_being_re_encoded()
    {
        // Re-encoding the audio to AAC makes the output MP4-compatible, so the MP4 target stands.
        var rules = Hevc with { VideoAudioCodec = "aac" };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie/Movie.mkv", relativePath: "Movie/Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            kind: MediaKind.Video, sourceHasMp4IncompatibleAudio: true);

        Assert.Equal("/work/Movie/Movie.mp4", spec.OutputPath);
    }

    [Fact]
    public void An_audio_kind_resolves_to_an_audio_spec_with_the_default_target()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/music/Album/Track.flac", relativePath: "Album/Track.flac",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium", kind: MediaKind.Audio);

        Assert.Equal(MediaKind.Audio, spec.Kind);
        Assert.Equal("/work/Album/Track.m4a", spec.OutputPath);
        Assert.Equal("aac", spec.AudioEncoder);
        Assert.Equal(128, spec.AudioBitrateKbps);
        // The video fields stay empty for an audio job.
        Assert.Null(spec.VideoCodec);
        Assert.Null(spec.Crf);
    }

    [Fact]
    public void An_image_kind_resolves_to_a_jpeg_spec_with_the_default_encoder_and_quality()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/photos/2024/IMG_1.png", relativePath: "2024/IMG_1.png",
            workRoot: "/work", sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Image);

        Assert.Equal(MediaKind.Image, spec.Kind);
        Assert.Equal("/work/2024/IMG_1.jpg", spec.OutputPath);
        Assert.Equal("mjpeg", spec.ImageEncoder);
        Assert.Equal(80, spec.ImageQuality);
        // No downscale by default.
        Assert.Null(spec.ImageScaleFilter);
        // The video and audio fields stay empty for an image job.
        Assert.Null(spec.VideoCodec);
        Assert.Null(spec.AudioEncoder);
    }

    [Fact]
    public void An_image_downscale_override_resolves_a_scale_filter_into_the_spec()
    {
        var rules = Hevc with
        {
            ImageDownscaleMode = ImageDownscaleMode.MaxLongEdge,
            ImageDownscaleValue = 1920
        };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/photos/IMG.png", relativePath: "IMG.png",
            workRoot: "/work", sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Image);

        Assert.NotNull(spec.ImageScaleFilter);
        Assert.Contains("min(iw,1920)", spec.ImageScaleFilter);
    }

    [Fact]
    public void An_audio_target_override_picks_the_right_encoder_container_and_bitrate()
    {
        var rules = Hevc with { TargetAudioCodec = "aac", AudioBitrateKbps = 192 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/music/Album/Track.flac", relativePath: "Album/Track.flac",
            workRoot: "/work", sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Audio);

        Assert.Equal("/work/Album/Track.m4a", spec.OutputPath);
        Assert.Equal("aac", spec.AudioEncoder);
        Assert.Equal(192, spec.AudioBitrateKbps);
    }

    [Fact]
    public void Carries_the_target_codec_crf_and_preset()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 28, preset: "slow");

        Assert.Equal("hevc", spec.VideoCodec);
        Assert.Equal(28, spec.Crf);
        Assert.Equal("slow", spec.Preset);
    }

    [Fact]
    public void Carries_positive_vfr_evidence_into_the_transcode_spec()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23,
            preset: "medium", sourceIsVariableFrameRate: true);

        Assert.True(spec.SourceIsVariableFrameRate);
    }

    [Fact]
    public void A_compatibility_video_job_re_encodes_audio_to_aac_by_default()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Equal("aac", spec.AudioEncoder);
        Assert.Equal(160, spec.AudioBitrateKbps);
    }

    [Fact]
    public void A_video_job_re_encodes_audio_when_the_library_opts_in()
    {
        var rules = Hevc with { VideoAudioCodec = "aac", VideoAudioBitrateKbps = 160 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Equal("hevc", spec.VideoCodec);
        Assert.Equal("aac", spec.AudioEncoder);
        Assert.Equal(160, spec.AudioBitrateKbps);
        // The output container follows the profile's target (MP4 for HEVC), not the audio choice.
        Assert.Equal("/work/a.mp4", spec.OutputPath);
    }

    [Fact]
    public void An_audio_job_downmixes_to_stereo_when_the_library_opts_in()
    {
        var rules = Hevc with { DownmixToStereo = true };

        var spec = TranscodeSpecResolver.Resolve(
            rules, "/data/music/Track.flac", "Track.flac", "/work",
            sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Audio);

        Assert.True(spec.DownmixToStereo);
    }

    [Fact]
    public void An_audio_job_scales_the_stereo_bitrate_budget_for_retained_surround()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, "/data/music/Track.flac", "Track.flac", "/work",
            sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Audio,
            sourceMaxAudioChannels: 6);

        Assert.Equal(384, spec.AudioBitrateKbps);
        Assert.False(spec.DownmixToStereo);
    }

    [Fact]
    public void An_audio_downmix_keeps_the_configured_stereo_bitrate()
    {
        var rules = Hevc with { DownmixToStereo = true };

        var spec = TranscodeSpecResolver.Resolve(
            rules, "/data/music/Track.flac", "Track.flac", "/work",
            sourceIsHdr: false, crf: null, preset: null, kind: MediaKind.Audio,
            sourceMaxAudioChannels: 6);

        Assert.Equal(128, spec.AudioBitrateKbps);
        Assert.True(spec.DownmixToStereo);
    }

    [Fact]
    public void A_video_audio_reencode_scales_its_bitrate_for_retained_surround()
    {
        var rules = Hevc with { VideoAudioCodec = "aac", VideoAudioBitrateKbps = 160 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23,
            preset: "medium", sourceMaxAudioChannels: 6);

        Assert.Equal(480, spec.AudioBitrateKbps);
    }

    [Fact]
    public void A_video_downmix_only_applies_when_its_audio_is_re_encoded()
    {
        // Downmix requires an audio re-encode; with audio copied (no video-audio codec) the
        // flag is not set, so a copied track keeps its layout.
        var copyAudio = TranscodeSpecResolver.Resolve(
            Hevc with { DownmixToStereo = true, VideoAudioCodec = null },
            "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23, preset: "medium");
        Assert.False(copyAudio.DownmixToStereo);

        var reencodeAudio = TranscodeSpecResolver.Resolve(
            Hevc with { DownmixToStereo = true, VideoAudioCodec = "aac" },
            "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: false, crf: 23, preset: "medium");
        Assert.True(reencodeAudio.DownmixToStereo);
    }

    [Fact]
    public void Remux_profile_produces_a_copy_spec_with_no_codec()
    {
        var remux = RuleProfileDefaults.For(RuleProfile.RemuxCleanup);

        var spec = TranscodeSpecResolver.Resolve(
            remux, "/data/a.avi", "a.avi", "/work", sourceIsHdr: false, crf: null, preset: null);

        Assert.Null(spec.VideoCodec);
        Assert.False(spec.TonemapToSdr);
    }

    [Fact]
    public void Tonemaps_only_when_the_source_is_hdr_and_the_rule_says_so()
    {
        var tonemapRules = Hevc with { Hdr = HdrHandling.TonemapToSdr };

        var hdrSpec = TranscodeSpecResolver.Resolve(
            tonemapRules, "/data/a.mkv", "a.mkv", "/work", sourceIsHdr: true, crf: 23, preset: "medium");
        var sdrSpec = TranscodeSpecResolver.Resolve(
            tonemapRules, "/data/b.mkv", "b.mkv", "/work", sourceIsHdr: false, crf: 23, preset: "medium");
        var preserveSpec = TranscodeSpecResolver.Resolve(
            Hevc with { Hdr = HdrHandling.Preserve }, "/data/c.mkv", "c.mkv", "/work", sourceIsHdr: true, crf: 23, preset: "medium");

        Assert.True(hdrSpec.TonemapToSdr);
        Assert.False(sdrSpec.TonemapToSdr);   // not HDR
        Assert.False(preserveSpec.TonemapToSdr); // HDR but rule preserves it
    }

    [Fact]
    public void Null_target_container_keeps_the_source_extension()
    {
        var rules = RuleProfileDefaults.For(RuleProfile.TrackCleanup) with
        {
            KeepAudioLanguages = new[] { "eng" }
        };

        var spec = TranscodeSpecResolver.Resolve(
            rules,
            inputPath: "/data/Movies/Film (2020)/Film.mp4",
            relativePath: "Film (2020)/Film.mp4",
            workRoot: "/work",
            sourceIsHdr: false,
            crf: null,
            preset: null,
            sourceAudioLanguages: new string?[] { "eng", "fra" });

        Assert.Equal("/work/Film (2020)/Film.mp4", spec.OutputPath);
        Assert.Null(spec.VideoCodec);
        Assert.Equal(new[] { 1 }, spec.RemoveAudioStreamIndexes);
    }

    [Fact]
    public void Subtitle_removals_are_resolved_positionally()
    {
        var rules = Hevc with { KeepSubtitleLanguages = new[] { "eng" } };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/in/a.mkv", relativePath: "a.mkv", workRoot: "/work",
            sourceIsHdr: false, crf: 24, preset: null,
            sourceSubtitleLanguages: new string?[] { "eng", "fra", null, "deu" });

        Assert.Equal(new[] { 1, 3 }, spec.RemoveSubtitleStreamIndexes);
    }

    [Fact]
    public void Unknown_subtitle_languages_resolve_to_no_removals()
    {
        var rules = Hevc with { KeepSubtitleLanguages = new[] { "eng" } };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/in/a.mkv", relativePath: "a.mkv", workRoot: "/work",
            sourceIsHdr: false, crf: 24, preset: null,
            sourceSubtitleLanguages: null);

        Assert.Null(spec.RemoveSubtitleStreamIndexes);
    }

    // --- Video downscale ----------------------------------------------------------------------

    [Fact]
    public void A_downscale_height_produces_the_exact_size_the_gate_will_check()
    {
        var rules = Hevc with { VideoDownscaleHeight = 720 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1920, sourceHeight: 1080);

        // 1920x1080 -> 720p is 1280 wide; the resolver hands the builder and the verifier the
        // same number, so neither has to round for itself.
        Assert.Equal(new PictureSize(1280, 720), spec.DownscaleTo);
    }

    [Fact]
    public void A_source_already_at_or_below_the_target_is_not_scaled()
    {
        var rules = Hevc with { VideoDownscaleHeight = 1080 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1280, sourceHeight: 720);

        Assert.Null(spec.DownscaleTo);
    }

    [Fact]
    public void A_remux_never_carries_a_downscale()
    {
        // A copied stream cannot be scaled, so a remux-only profile must not be handed a size it
        // would then fail verification against.
        var rules = Hevc with { TargetVideoCodec = null, VideoDownscaleHeight = 720 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1920, sourceHeight: 1080);

        Assert.Null(spec.DownscaleTo);
    }

    [Fact]
    public void Unknown_source_dimensions_mean_no_downscale()
    {
        // An unprobed source has nothing to compute a width from. Encoding at source size is the
        // honest fallback, and the gate then checks output against source as it always did.
        var rules = Hevc with { VideoDownscaleHeight = 720 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Null(spec.DownscaleTo);
    }

    // --- Black-bar crop -----------------------------------------------------------------------

    [Fact]
    public void A_decided_crop_is_carried_and_the_downscale_is_computed_from_the_cropped_picture()
    {
        // 1920x1080 letterboxed to 1920x800, then downscaled to 720p: the width follows the
        // cropped picture's aspect, 1920 * 720 / 800 = 1728, not the frame's.
        var rules = Hevc with { VideoDownscaleHeight = 720 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1920, sourceHeight: 1080,
            detectedCrop: new CropRect(1920, 800, 0, 140));

        Assert.Equal(new CropRect(1920, 800, 0, 140), spec.CropTo);
        Assert.Equal(new PictureSize(1728, 720), spec.DownscaleTo);
        Assert.Equal(new PictureSize(1728, 720), spec.ExpectedSize);
    }

    [Fact]
    public void A_crop_without_a_downscale_sets_the_expected_size_to_the_crop()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1920, sourceHeight: 1080,
            detectedCrop: new CropRect(1920, 800, 0, 140));

        Assert.Null(spec.DownscaleTo);
        Assert.Equal(new PictureSize(1920, 800), spec.ExpectedSize);
    }

    [Fact]
    public void A_remux_never_carries_a_crop()
    {
        var rules = Hevc with { TargetVideoCodec = null };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Movie.mkv", relativePath: "Movie.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceWidth: 1920, sourceHeight: 1080,
            detectedCrop: new CropRect(1920, 800, 0, 140));

        Assert.Null(spec.CropTo);
        Assert.Null(spec.ExpectedSize);
    }

    // --- Frame-rate cap -----------------------------------------------------------------------

    [Fact]
    public void A_frame_rate_cap_halves_a_faster_source_to_an_exact_target()
    {
        var rules = Hevc with { MaxFrameRate = 30 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Clip.mkv", relativePath: "Clip.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 59.94);

        Assert.NotNull(spec.TargetFrameRate);
        Assert.Equal(29.97, spec.TargetFrameRate.Value, precision: 6);
    }

    [Fact]
    public void A_source_under_the_cap_gets_no_target()
    {
        var rules = Hevc with { MaxFrameRate = 30 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Film.mkv", relativePath: "Film.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 23.976);

        Assert.Null(spec.TargetFrameRate);
    }

    [Fact]
    public void A_remux_never_carries_a_frame_rate_target()
    {
        var rules = Hevc with { TargetVideoCodec = null, MaxFrameRate = 30 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Clip.mkv", relativePath: "Clip.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 60);

        Assert.Null(spec.TargetFrameRate);
    }

    [Fact]
    public void A_variable_frame_rate_source_is_not_capped()
    {
        // The cap is a clean halving, and an irregular stream has no clean half. Its own
        // cadence is kept, and the VFR handling stays in force.
        var rules = Hevc with { MaxFrameRate = 30 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Clip.mkv", relativePath: "Clip.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceIsVariableFrameRate: true, sourceFrameRate: 59.94);

        Assert.Null(spec.FrameRate);
        Assert.Null(spec.TargetFrameRate);
    }

    [Fact]
    public void An_unknown_source_rate_gets_no_target()
    {
        var rules = Hevc with { MaxFrameRate = 30 };

        var spec = TranscodeSpecResolver.Resolve(
            rules, inputPath: "/data/films/Clip.mkv", relativePath: "Clip.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Null(spec.TargetFrameRate);
    }

    // --- Keyframe interval ---------------------------------------------------------------------

    [Fact]
    public void A_keyframe_interval_is_counted_in_frames_of_the_source_rate()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc with { KeyframeIntervalSeconds = 10 }, inputPath: "/data/films/Film.mkv", relativePath: "Film.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 24000.0 / 1001);

        Assert.Equal(240, spec.KeyframeIntervalFrames);
    }

    [Fact]
    public void A_capped_encode_counts_its_keyframe_interval_in_the_frames_it_keeps()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc with { KeyframeIntervalSeconds = 2, MaxFrameRate = 30 }, inputPath: "/data/films/Clip.mkv", relativePath: "Clip.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 60);

        Assert.Equal(60, spec.KeyframeIntervalFrames);
    }

    [Fact]
    public void An_unknown_source_rate_keeps_the_encoder_default_keyframe_interval()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc with { KeyframeIntervalSeconds = 10 }, inputPath: "/data/films/Film.mkv", relativePath: "Film.mkv",
            workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium");

        Assert.Null(spec.KeyframeIntervalFrames);
    }

    [Fact]
    public void A_remux_never_carries_a_keyframe_interval()
    {
        var spec = TranscodeSpecResolver.Resolve(
            Hevc with { TargetVideoCodec = null, KeyframeIntervalSeconds = 10 }, inputPath: "/data/films/Film.mkv",
            relativePath: "Film.mkv", workRoot: "/work", sourceIsHdr: false, crf: 23, preset: "medium",
            sourceFrameRate: 24);

        Assert.Null(spec.KeyframeIntervalFrames);
    }
}
