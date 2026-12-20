using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;

namespace Optimisarr.Tests;

public sealed class FfmpegCommandBuilderTests
{
    [Theory]
    [InlineData("tv", "0")]
    [InlineData("pc", "1")]
    [InlineData("TV", "0")]
    public void H264_nvenc_records_declared_range_in_the_primary_bitstream(string range, string flag)
    {
        var spec = Reencode() with { VideoCodec = "h264", OutputPath = "/work/output.mp4", SourceColorRange = range };
        var args = FfmpegCommandBuilder.Build(spec, videoEncoder: "h264_nvenc");

        Assert.Equal("h264_metadata=video_full_range_flag=" + flag, args[IndexOf(args, "-bsf:v:0") + 1]);
        Assert.Equal(flag == "0" ? "tv" : "pc", args[IndexOf(args, "-color_range:v:0") + 1]);
        Assert.True(IndexOf(args, "-bsf:v:0") > IndexOf(args, "-i"));
        Assert.DoesNotContain("-bsf:v", args);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("unspecified")]
    [InlineData("tv:video_full_range_flag=1")]
    public void H264_nvenc_does_not_guess_or_interpolate_an_unknown_range(string? range)
    {
        var spec = Reencode() with { VideoCodec = "h264", SourceColorRange = range };
        var args = FfmpegCommandBuilder.Build(spec, videoEncoder: "h264_nvenc");

        Assert.DoesNotContain("-bsf:v:0", args);
        Assert.DoesNotContain("-color_range:v:0", args);
    }

    [Theory]
    [InlineData("libx264")]
    [InlineData("hevc_nvenc")]
    [InlineData("av1_nvenc")]
    public void Other_encoders_do_not_receive_the_H264_range_workaround(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { SourceColorRange = "tv" }, videoEncoder: encoder);

        Assert.DoesNotContain("-bsf:v:0", args);
        Assert.DoesNotContain("-color_range:v:0", args);
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("m4v")]
    [InlineData("mov")]
    public void Mp4_video_encodes_keep_negative_leading_pictures(string extension)
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { OutputPath = "/work/output." + extension, InputTimestampOffsetSeconds = 0.391 });
        Assert.Equal("0.391", args[IndexOf(args, "-itsoffset") + 1]);
        Assert.True(IndexOf(args, "-itsoffset") < IndexOf(args, "-i"));
        Assert.DoesNotContain("-use_editlist", args);
    }

    [Fact]
    public void Input_correction_does_not_change_other_containers_remuxes_previews_or_media_types()
    {
        foreach (var spec in new[]
        {
            Reencode() with { OutputPath = "/work/output.mkv" },
            Reencode() with { OutputPath = "/work/output.mp4", VideoCodec = null },
            Reencode() with { OutputPath = "/work/output.mp4", ClipSeconds = 12 },
            Reencode() with { OutputPath = "/work/output.mp4", ClipStartSeconds = 4 },
            Reencode() with { OutputPath = "/work/output.mp4", FrameRate = new(60, 30, 2) },
            AudioReencode() with { OutputPath = "/work/output.mp4" },
            ImageReencode()
        })
            Assert.DoesNotContain("-itsoffset", FfmpegCommandBuilder.Build(spec with { InputTimestampOffsetSeconds = 0.391 }));

        Assert.DoesNotContain("-itsoffset", FfmpegCommandBuilder.Build(Reencode() with { OutputPath = "/work/output.mp4" }));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.04)]
    [InlineData(86401)]
    public void Invalid_input_corrections_cannot_reach_the_encoder(double offset) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FfmpegCommandBuilder.Build(
            Reencode() with { OutputPath = "/work/output.mp4", InputTimestampOffsetSeconds = offset }));

    [Fact]
    public void Tiny_input_correction_uses_ffmpeg_decimal_duration_syntax()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with
            { OutputPath = "/work/output.mp4", InputTimestampOffsetSeconds = 0.000001 });
        Assert.Equal("0.000001", args[IndexOf(args, "-itsoffset") + 1]);
    }

    [Fact]
    public void H264_nvenc_tone_mapping_records_limited_output_instead_of_the_source_range()
    {
        var spec = Reencode() with { VideoCodec = "h264", SourceColorRange = "pc", TonemapToSdr = true };
        var args = FfmpegCommandBuilder.Build(spec, videoEncoder: "h264_nvenc");

        Assert.Equal("h264_metadata=video_full_range_flag=0", args[IndexOf(args, "-bsf:v:0") + 1]);
        Assert.Equal("tv", args[IndexOf(args, "-color_range:v:0") + 1]);
    }

    [Fact]
    public void Copied_video_is_not_retagged_by_the_H264_range_workaround()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { VideoCodec = null, SourceColorRange = "pc" }, videoEncoder: "h264_nvenc");

        Assert.DoesNotContain("-bsf:v:0", args);
        Assert.DoesNotContain("-color_range:v:0", args);
    }

    [Fact]
    public void Every_job_requests_machine_readable_progress_without_human_stats()
    {
        foreach (var spec in new[] { Reencode(), AudioReencode(), ImageReencode() })
        {
            var args = FfmpegCommandBuilder.Build(spec);

            Assert.Equal("pipe:1", args[IndexOf(args, "-progress") + 1]);
            Assert.Contains("-nostats", args);
            Assert.True(IndexOf(args, "-progress") < IndexOf(args, "-i"));
            Assert.True(IndexOf(args, "-nostats") < IndexOf(args, "-i"));
        }
    }

    private static TranscodeSpec AudioReencode() =>
        new(
            InputPath: "/data/music/Track.flac",
            OutputPath: "/work/Track.m4a",
            VideoCodec: null,
            Crf: null,
            Preset: null,
            TonemapToSdr: false,
            Kind: MediaKind.Audio,
            AudioEncoder: "aac",
            AudioBitrateKbps: 128);

    [Fact]
    public void An_audio_job_re_encodes_audio_to_the_target_codec_and_bitrate()
    {
        var args = FfmpegCommandBuilder.Build(AudioReencode());

        var audioCodecIndex = IndexOf(args, "-c:a");
        Assert.Equal("aac", args[audioCodecIndex + 1]);
        var bitrateIndex = IndexOf(args, "-b:a");
        Assert.Equal("128k", args[bitrateIndex + 1]);
        Assert.Equal("/work/Track.m4a", args[^1]);
    }

    [Fact]
    public void An_aac_audio_job_maps_metadata_timed_lyrics_and_cover_art_after_the_audio()
    {
        var args = FfmpegCommandBuilder.Build(AudioReencode());

        // The cover art is copied as it is, so its bytes reach the M4A's covr atom unchanged.
        Assert.Contains(("-map", "0:v?"), MapPairs(args));
        Assert.Equal("copy", args[IndexOf(args, "-c:v") + 1]);
        Assert.Equal("attached_pic", args[IndexOf(args, "-disposition:v") + 1]);
        Assert.True(IndexOf(args, "0:a") < IndexOf(args, "0:v?"));
        Assert.DoesNotContain("-c:v:0", args);
        Assert.DoesNotContain("libx265", args);
        Assert.DoesNotContain("-crf", args);
        var metaMapIndex = IndexOf(args, "-map_metadata");
        Assert.Equal("0", args[metaMapIndex + 1]);
        Assert.Contains("0:s?", args);
        Assert.Equal("mov_text", args[IndexOf(args, "-c:s") + 1]);
    }

    [Fact]
    public void An_mp3_audio_job_normalises_and_marks_cover_art_before_mapping_audio()
    {
        var spec = AudioReencode() with { OutputPath = "/work/Track.mp3", AudioEncoder = "libmp3lame" };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.Equal("mjpeg", args[IndexOf(args, "-c:v:0") + 1]);
        Assert.Equal("attached_pic", args[IndexOf(args, "-disposition:v:0") + 1]);
        Assert.True(IndexOf(args, "0:v?") < IndexOf(args, "0:a"));
        Assert.DoesNotContain("0:s?", args);
    }

    [Fact]
    public void An_opus_audio_job_maps_only_audio()
    {
        var spec = AudioReencode() with { OutputPath = "/work/Track.opus", AudioEncoder = "libopus" };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.DoesNotContain("0:v?", args);
        Assert.DoesNotContain("-c:v:0", args);
        Assert.DoesNotContain("0:s?", args);
    }

    [Fact]
    public void An_audio_job_still_stamps_the_optimisation_marker()
    {
        var args = FfmpegCommandBuilder.Build(AudioReencode() with { OutputPath = "/work/Track.mp3", AudioEncoder = "libmp3lame" },
            optimisedMarker: "0.4.2");

        var metaIndex = IndexOf(args, "-metadata");
        Assert.Equal("optimisarr=0.4.2", args[metaIndex + 1]);
    }

    private static TranscodeSpec ImageReencode(string encoder = "libwebp", int? quality = 80) =>
        new(
            InputPath: "/data/photos/IMG.png",
            OutputPath: "/work/IMG.webp",
            VideoCodec: null,
            Crf: null,
            Preset: null,
            TonemapToSdr: false,
            Kind: MediaKind.Image,
            ImageEncoder: encoder,
            ImageQuality: quality);

    [Fact]
    public void An_image_job_re_encodes_to_the_target_encoder_with_quality_and_preserves_metadata()
    {
        var args = FfmpegCommandBuilder.Build(ImageReencode());

        var codecIndex = IndexOf(args, "-c:v");
        Assert.Equal("libwebp", args[codecIndex + 1]);
        var qualityIndex = IndexOf(args, "-quality");
        Assert.Equal("80", args[qualityIndex + 1]);
        // EXIF/ICC and other metadata are carried over from the source image.
        var metaMapIndex = IndexOf(args, "-map_metadata");
        Assert.Equal("0", args[metaMapIndex + 1]);
        Assert.Equal("/work/IMG.webp", args[^1]);
        // An image job has no audio/subtitle stream handling.
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain("-c:s", args);
    }

    [Fact]
    public void An_image_job_stamps_the_optimisation_marker()
    {
        var args = FfmpegCommandBuilder.Build(ImageReencode(), optimisedMarker: "0.4.2");

        var metaIndex = IndexOf(args, "-metadata");
        Assert.Equal("optimisarr=0.4.2", args[metaIndex + 1]);
    }

    [Fact]
    public void A_jpeg_image_job_maps_quality_onto_mjpeg_qv_scale()
    {
        // mjpeg uses -q:v 2 (best) … 31 (worst); our 0–100 quality (higher better) inverts onto it.
        var args = FfmpegCommandBuilder.Build(ImageReencode(encoder: "mjpeg", quality: 100));

        Assert.Equal("mjpeg", args[IndexOf(args, "-c:v") + 1]);
        Assert.Equal("2", args[IndexOf(args, "-q:v") + 1]);
        Assert.DoesNotContain("-quality", args);
    }

    [Fact]
    public void A_lossless_webp_image_job_uses_the_lossless_encoder_mode()
    {
        var args = FfmpegCommandBuilder.Build(ImageReencode() with { ImageLossless = true });

        Assert.Equal("1", args[IndexOf(args, "-lossless") + 1]);
    }

    [Fact]
    public void Image_encoding_for_an_unknown_encoder_still_throws()
    {
        Assert.Throws<NotSupportedException>(() =>
            FfmpegCommandBuilder.Build(ImageReencode(encoder: "libjxl")));
        Assert.Throws<NotSupportedException>(() =>
            FfmpegCommandBuilder.Build(ImageReencode(encoder: "libaom-av1")));
    }

    [Fact]
    public void An_image_job_applies_a_downscale_filter_before_the_encoder()
    {
        var spec = ImageReencode() with
        {
            ImageScaleFilter = "scale=w='if(gt(iw,ih),min(iw,1920),-2)':h='if(gt(iw,ih),-2,min(ih,1920))':flags=lanczos"
        };

        var args = FfmpegCommandBuilder.Build(spec);

        var vfIndex = IndexOf(args, "-vf");
        Assert.Contains("scale=", args[vfIndex + 1]);
        // The filter must precede the codec selection.
        Assert.True(vfIndex < IndexOf(args, "-c:v"));
    }

    [Fact]
    public void Advanced_encoder_options_reach_the_built_command()
    {
        // The policy decides what each family understands; this proves the resolved arguments
        // actually land in the argument array a job runs, after the quality and effort they modify.
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            Tuning = new EncoderTuning(ContentTune.Animation, MaxBitrateKbps: 6000,
                StrongerAdaptiveQuantisation: true)
        });

        Assert.Equal("animation", args[IndexOf(args, "-tune") + 1]);
        Assert.Equal("6000k", args[IndexOf(args, "-maxrate") + 1]);
        Assert.Equal("12000k", args[IndexOf(args, "-bufsize") + 1]);
        Assert.Equal("aq-mode=3", args[IndexOf(args, "-x265-params") + 1]);
        Assert.True(IndexOf(args, "-crf") < IndexOf(args, "-tune"));
    }

    [Fact]
    public void A_job_with_no_advanced_options_builds_exactly_the_command_it_always_did()
    {
        // The guarantee that matters for everyone who never opens Advanced options.
        Assert.Equal(
            FfmpegCommandBuilder.Build(Reencode()),
            FfmpegCommandBuilder.Build(Reencode() with { Tuning = EncoderTuning.None }));
    }

    [Fact]
    public void A_downscale_emits_an_exact_scale_filter_first_in_the_video_chain()
    {
        // Explicit width and height, never -2: the same PictureSize feeds the verification gate,
        // so the filter and the gate cannot disagree about rounding. First in the chain because a
        // hardware upload has to come after any software filter, and scaling before a tone-map
        // does the expensive colour work on fewer pixels.
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: true) with
        {
            DownscaleTo = new PictureSize(1280, 720)
        });

        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.StartsWith("scale=1280:720", chain);
        Assert.Contains("tonemap", chain);
        Assert.True(chain.IndexOf("scale=1280:720", StringComparison.Ordinal)
            < chain.IndexOf("tonemap", StringComparison.Ordinal));
    }

    [Fact]
    public void No_downscale_leaves_the_command_exactly_as_it_was()
    {
        Assert.Equal(
            FfmpegCommandBuilder.Build(Reencode()),
            FfmpegCommandBuilder.Build(Reencode() with { DownscaleTo = null }));
        Assert.DoesNotContain("-filter:v:0", FfmpegCommandBuilder.Build(Reencode()));
    }

    [Fact]
    public void A_downscale_on_a_remux_is_ignored_because_nothing_is_re_encoded()
    {
        // A copied stream cannot be scaled. The resolver never produces this pair, but the builder
        // refusing it too means a remux can never silently become a re-encode.
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: null) with
        {
            DownscaleTo = new PictureSize(1280, 720)
        });

        Assert.DoesNotContain("-filter:v:0", args);
        Assert.Equal("copy", args[IndexOf(args, "-c") + 1]);
    }

    [Fact]
    public void A_crop_is_emitted_before_the_downscale()
    {
        // The downscale was computed from the cropped size, and scaling bars only to cut them
        // away afterwards would waste the work and blur the edge.
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            CropTo = new CropRect(1920, 800, 0, 140),
            DownscaleTo = new PictureSize(1280, 534)
        });

        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.StartsWith("crop=1920:800:0:140,scale=1280:534", chain);
    }

    [Fact]
    public void A_crop_on_a_remux_is_ignored_because_nothing_is_re_encoded()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: null) with
        {
            CropTo = new CropRect(1920, 800, 0, 140)
        });

        Assert.DoesNotContain("-filter:v:0", args);
    }

    [Fact]
    public void The_expected_size_is_the_crop_unless_a_downscale_follows_it()
    {
        // What the verification gate will hold the output to.
        var crop = new CropRect(1920, 800, 0, 140);

        Assert.Equal(new PictureSize(1920, 800), (Reencode() with { CropTo = crop }).ExpectedSize);
        Assert.Equal(
            new PictureSize(1280, 534),
            (Reencode() with { CropTo = crop, DownscaleTo = new PictureSize(1280, 534) }).ExpectedSize);
        Assert.Null(Reencode().ExpectedSize);
    }

    [Fact]
    public void A_frame_rate_target_emits_an_fps_filter_after_the_geometry_and_before_the_tone_map()
    {
        // Geometry first so the fps filter sees the final frame size; before the tone-map so the
        // expensive colour work runs on the frames that survive rather than the ones dropped.
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: true) with
        {
            DownscaleTo = new PictureSize(1280, 720),
            FrameRate = new FrameRateDecimation(60, 30, 2)
        });

        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.Contains(@"select=not(mod(round(t*60)\,2))", chain);
        Assert.True(chain.IndexOf("scale=", StringComparison.Ordinal) < chain.IndexOf("select=", StringComparison.Ordinal));
        Assert.True(chain.IndexOf("select=", StringComparison.Ordinal) < chain.IndexOf("tonemap", StringComparison.Ordinal));
    }

    [Fact]
    public void A_frame_rate_target_takes_over_cadence_from_the_vfr_handling()
    {
        // -fps_mode vfr preserves a source's irregular timing. An fps filter defines a regular
        // cadence instead; keeping both would ask the encoder to preserve timing the filter has
        // already replaced. The filter owns cadence, so the VFR flags are not emitted.
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            SourceIsVariableFrameRate = true,
            FrameRate = new FrameRateDecimation(60, 30, 2)
        });

        Assert.DoesNotContain("-fps_mode", args);
        Assert.DoesNotContain("-enc_time_base:v:0", args);
        Assert.Contains("select=", args[IndexOf(args, "-filter:v:0") + 1]);
    }

    [Fact]
    public void Without_a_frame_rate_target_the_vfr_handling_is_unchanged()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { SourceIsVariableFrameRate = true });

        Assert.Equal("passthrough", args[IndexOf(args, "-fps_mode") + 1]);
        Assert.DoesNotContain("-filter:v:0", args);
    }

    [Fact]
    public void A_frame_rate_target_on_a_remux_is_ignored()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: null) with { FrameRate = new FrameRateDecimation(60, 30, 2) });

        Assert.DoesNotContain("-filter:v:0", args);
    }

    // --- VideoToolbox (a macOS sidecar's hardware encoder) ----------------------------------

    [Fact]
    public void Videotoolbox_receives_its_own_quality_control_on_its_own_scale()
    {
        // Apple's encoders take -q:v on a 1–100 scale where higher is better, the inverse of CRF.
        // The policy keeps the operator-facing number on the CRF scale (with hardware headroom);
        // this is where it becomes the encoder's vocabulary. 20 on the CRF scale lands at 60.
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 20, preset: null), videoEncoder: "hevc_videotoolbox");

        Assert.Equal("hevc_videotoolbox", args[IndexOf(args, "-c:v:0") + 1]);
        Assert.Equal("60", args[IndexOf(args, "-q:v") + 1]);
        Assert.DoesNotContain("-crf", args);
        Assert.DoesNotContain("-cq", args);
        Assert.DoesNotContain("-global_quality", args);
    }

    [Fact]
    public void Videotoolbox_quality_stays_inside_the_encoder_range_at_the_extremes()
    {
        var best = FfmpegCommandBuilder.Build(Reencode(crf: 0, preset: null), videoEncoder: "hevc_videotoolbox");
        var worst = FfmpegCommandBuilder.Build(Reencode(crf: 51, preset: null), videoEncoder: "hevc_videotoolbox");

        Assert.Equal("100", best[IndexOf(best, "-q:v") + 1]);
        Assert.Equal("1", worst[IndexOf(worst, "-q:v") + 1]);
    }

    [Fact]
    public void Videotoolbox_never_receives_a_preset_a_device_or_tuning_it_cannot_read()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(preset: "medium") with
            {
                Tuning = new EncoderTuning(ContentTune.Animation, MaxBitrateKbps: 8000, MinBitrateKbps: null, StrongerAdaptiveQuantisation: true)
            },
            videoEncoder: "hevc_videotoolbox",
            hardwareDecode: true);

        Assert.DoesNotContain("-preset", args);
        Assert.DoesNotContain("-tune", args);
        Assert.DoesNotContain("-maxrate", args);
        Assert.DoesNotContain("-init_hw_device", args);
        Assert.DoesNotContain("-vaapi_device", args);
        // Its decoder is the one hardware option it does take, and only as a plain -hwaccel: no
        // device, no pinned output format, no upload filter.
        Assert.DoesNotContain("-hwaccel_output_format", args);
        Assert.DoesNotContain("hwupload", string.Join(" ", args));
    }

    private static TranscodeSpec Reencode(
        string? videoCodec = "hevc",
        int? crf = 23,
        string? preset = "medium",
        bool tonemap = false) =>
        new(
            InputPath: "/data/films/Movie.mkv",
            OutputPath: "/work/Movie.opt.mkv",
            VideoCodec: videoCodec,
            Crf: crf,
            Preset: preset,
            TonemapToSdr: tonemap);

    private static int IndexOf(IReadOnlyList<string> args, string value) =>
        ((List<string>)args).IndexOf(value);

    [Fact]
    public void Passes_input_and_output_paths_as_separate_arguments()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        // The path is its own argument (never interpolated into a shell string).
        var inputIndex = IndexOf(args, "-i");
        Assert.Equal("/data/films/Movie.mkv", args[inputIndex + 1]);
        Assert.Equal("/work/Movie.opt.mkv", args[^1]);
    }

    [Fact]
    public void Always_overwrites_its_own_work_output_and_maps_all_streams()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.Contains("-y", args);
        var mapIndex = IndexOf(args, "-map");
        Assert.Equal("0", args[mapIndex + 1]);
    }

    [Fact]
    public void Adds_global_thread_limit_when_configured()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(), threads: 2);

        var threadsIndex = IndexOf(args, "-threads");
        Assert.Equal("2", args[threadsIndex + 1]);
        Assert.True(threadsIndex < IndexOf(args, "-i"));
    }

    [Fact]
    public void Omits_thread_limit_when_zero_or_negative()
    {
        Assert.DoesNotContain("-threads", FfmpegCommandBuilder.Build(Reencode(), threads: 0));
        Assert.DoesNotContain("-threads", FfmpegCommandBuilder.Build(Reencode(), threads: -1));
    }

    [Theory]
    [InlineData("hevc", "libx265")]
    [InlineData("h264", "libx264")]
    [InlineData("av1", "libsvtav1")]
    public void Maps_target_codec_to_the_expected_encoder(string codec, string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: codec));

        var vIndex = IndexOf(args, "-c:v:0");
        Assert.Equal(encoder, args[vIndex + 1]);
    }

    [Fact]
    public void Uses_selected_video_encoder_when_provided()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: "hevc"), videoEncoder: "hevc_nvenc");

        var vIndex = IndexOf(args, "-c:v:0");
        Assert.Equal("hevc_nvenc", args[vIndex + 1]);
    }

    [Fact]
    public void Re_encode_copies_all_streams_and_encodes_only_the_primary_video()
    {
        // Embedded cover art is an extra mjpeg/png video stream; encoding it through a hardware
        // encoder fails and aborts the job. The baseline "-c copy" keeps every stream (cover art,
        // attachments, data) and only v:0 (the real video) is re-encoded.
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: "hevc"));

        var cIndex = IndexOf(args, "-c");
        Assert.Equal("copy", args[cIndex + 1]);
        Assert.Equal("libx265", args[IndexOf(args, "-c:v:0") + 1]);
        // The blanket "-c:v" (all video) is never used, which is what would catch the cover art.
        Assert.DoesNotContain("-c:v", args);
    }

    [Fact]
    public void Nvenc_uses_constant_quality_cq_not_crf()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: "hevc_nvenc");

        // NVENC ignores -crf; it takes -cq for constant quality with a zero target bitrate and
        // an explicit high -maxrate so the driver does not apply its hidden default bitrate cap.
        Assert.DoesNotContain("-crf", args);
        Assert.Equal("24", args[IndexOf(args, "-cq") + 1]);
        Assert.Equal("0", args[IndexOf(args, "-b:v") + 1]);
        Assert.Equal("vbr", args[IndexOf(args, "-rc") + 1]);
        Assert.Equal("500000k", args[IndexOf(args, "-maxrate") + 1]);
        Assert.Single(args, arg => arg == "-maxrate");
        // With hardware decode off, NVENC needs no explicit device initialisation.
        Assert.DoesNotContain("-vaapi_device", args);
        Assert.DoesNotContain("-init_hw_device", args);
    }

    [Theory]
    [InlineData("h264_nvenc")]
    [InlineData("hevc_nvenc")]
    [InlineData("av1_nvenc")]
    public void Nvenc_with_explicit_max_bitrate_emits_only_the_operator_cap(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 17) with
            {
                Tuning = new EncoderTuning(ContentTune.None, MaxBitrateKbps: 8000, MinBitrateKbps: null, StrongerAdaptiveQuantisation: false)
            },
            videoEncoder: encoder);

        Assert.Single(args, arg => arg == "-maxrate");
        Assert.Equal("8000k", args[IndexOf(args, "-maxrate") + 1]);
        Assert.Equal("16000k", args[IndexOf(args, "-bufsize") + 1]);
    }

    [Theory]
    [InlineData("hevc_vaapi", false, "p010le")]
    [InlineData("av1_vaapi", false, "p010le")]
    [InlineData("hevc_vaapi", true, "nv12")]
    public void Vaapi_preserves_ten_bit_uploads_unless_tone_mapping_to_eight_bit(string encoder, bool tonemap, string pixelFormat)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: tonemap) with { SourceBitDepth = 10 }, videoEncoder: encoder);
        Assert.Contains($"format={pixelFormat},hwupload", args[IndexOf(args, "-filter:v:0") + 1]);
    }

    [Fact]
    public void Vaapi_inits_the_device_before_input_and_uses_qp_and_hwupload()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24, preset: "slow"), videoEncoder: "hevc_vaapi");

        // The VAAPI device must be declared before -i.
        var deviceIndex = IndexOf(args, "-vaapi_device");
        Assert.Equal("/dev/dri/renderD128", args[deviceIndex + 1]);
        Assert.True(deviceIndex < IndexOf(args, "-i"));

        // Frames are uploaded to the GPU before the encoder.
        var vfIndex = IndexOf(args, "-filter:v:0");
        Assert.Contains("format=nv12,hwupload", args[vfIndex + 1]);

        // VAAPI uses CQP/-qp, never -crf, and has no -preset.
        Assert.DoesNotContain("-crf", args);
        Assert.Equal("CQP", args[IndexOf(args, "-rc_mode") + 1]);
        Assert.Equal("24", args[IndexOf(args, "-qp") + 1]);
        Assert.DoesNotContain("-preset", args);
    }

    [Theory]
    [InlineData(24, "96")]
    [InlineData(0, "1")]
    [InlineData(51, "204")]
    public void Av1_vaapi_sets_quality_on_its_own_0_to_255_scale_because_it_has_no_qp_option(int crf, string expected)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: crf), videoEncoder: "av1_vaapi");

        Assert.Equal("CQP", args[IndexOf(args, "-rc_mode") + 1]);
        Assert.Equal(expected, args[IndexOf(args, "-global_quality") + 1]);
        Assert.DoesNotContain("-qp", args);
        Assert.DoesNotContain("-crf", args);
    }

    [Fact]
    public void Amf_decodes_in_software_even_when_hardware_decoding_is_on()
    {
        // AMF takes system-memory frames; a decoder that left them on another GPU API would not feed it.
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: "hevc_amf", hardwareDecode: true);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.DoesNotContain("-hwaccel_output_format", args);
    }

    [Fact]
    public void Amf_uses_cqp_quality_without_a_device_init_or_hwupload()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with { Preset = null }, videoEncoder: "hevc_amf");

        // AMF on Windows initialises its device implicitly from the first AMD adapter ffmpeg finds,
        // so there is no -init_hw_device and the encoder consumes system-memory frames directly.
        Assert.DoesNotContain("-init_hw_device", args);
        Assert.DoesNotContain("-vaapi_device", args);
        Assert.DoesNotContain("-hwaccel", args);
        Assert.DoesNotContain("-filter:v:0", args);

        // Constant quantisation: the same QP on I and P frames, never -crf.
        Assert.DoesNotContain("-crf", args);
        Assert.Equal("cqp", args[IndexOf(args, "-rc") + 1]);
        Assert.Equal("24", args[IndexOf(args, "-qp_i") + 1]);
        Assert.Equal("24", args[IndexOf(args, "-qp_p") + 1]);
        Assert.Equal("hevc_amf", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Vaapi_combines_tonemap_then_hwupload_in_one_filter_chain()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: true), videoEncoder: "hevc_vaapi");

        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        // Tone-map to SDR happens in software, then the result is uploaded to the GPU.
        Assert.True(chain.IndexOf("tonemap", StringComparison.Ordinal)
            < chain.IndexOf("hwupload", StringComparison.Ordinal));
    }

    [Fact]
    public void Qsv_inits_the_device_and_uses_global_quality()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: "hevc_qsv");

        var initIndex = IndexOf(args, "-init_hw_device");
        Assert.Equal("qsv=hw", args[initIndex + 1]);
        Assert.True(initIndex < IndexOf(args, "-i"));

        var vfIndex = IndexOf(args, "-filter:v:0");
        Assert.Contains("format=qsv", args[vfIndex + 1]);

        Assert.DoesNotContain("-crf", args);
        Assert.Equal("24", args[IndexOf(args, "-global_quality") + 1]);
    }

    [Fact]
    public void Qsv_hardware_decode_adds_hwaccel_before_input_and_drops_the_upload_filter()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_qsv", hardwareDecode: true);

        // Decode happens on the GPU: -hwaccel qsv with qsv output frames, before -i.
        var hwaccelIndex = IndexOf(args, "-hwaccel");
        Assert.Equal("qsv", args[hwaccelIndex + 1]);
        Assert.Equal("qsv", args[IndexOf(args, "-hwaccel_output_format") + 1]);
        Assert.True(hwaccelIndex < IndexOf(args, "-i"));

        // Frames already live on the GPU, so there is no upload filter at all.
        Assert.DoesNotContain("-filter:v:0", args);
        // The encoder is still QSV with its constant-quality knob.
        Assert.Equal("hevc_qsv", args[IndexOf(args, "-c:v:0") + 1]);
        Assert.Equal("24", args[IndexOf(args, "-global_quality") + 1]);
    }

    [Theory]
    [InlineData("hevc_qsv")]
    [InlineData("hevc_vaapi")]
    [InlineData("av1_qsv")]
    [InlineData("av1_vaapi")]
    public void Intel_GPU_decode_reserves_extra_surfaces_and_fails_on_decode_errors(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: encoder, hardwareDecode: true);
        Assert.Contains("-xerror", args);
        Assert.True(IndexOf(args, "-extra_hw_frames") < IndexOf(args, "-i"));
        Assert.Equal("16", args[IndexOf(args, "-extra_hw_frames") + 1]);
        var softwareDecode = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: encoder);
        Assert.DoesNotContain("-extra_hw_frames", softwareDecode);
        Assert.DoesNotContain("-xerror", softwareDecode);
    }

    [Fact]
    public void Videotoolbox_hardware_decode_adds_hwaccel_but_leaves_frames_in_system_memory()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_videotoolbox", hardwareDecode: true);

        // Decoded by VideoToolbox, before -i; no output format, so ffmpeg downloads the frames
        // and every software filter still works. That is the whole reason the option is safe.
        var hwaccelIndex = IndexOf(args, "-hwaccel");
        Assert.Equal("videotoolbox", args[hwaccelIndex + 1]);
        Assert.True(hwaccelIndex < IndexOf(args, "-i"));
        Assert.DoesNotContain("-hwaccel_output_format", args);
        Assert.Equal("hevc_videotoolbox", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Videotoolbox_without_hardware_decode_names_no_hwaccel()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_videotoolbox", hardwareDecode: false);

        Assert.DoesNotContain("-hwaccel", args);
    }

    [Fact]
    public void Nvenc_hardware_decode_uses_nvdec_and_keeps_frames_in_cuda_memory()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_nvenc", hardwareDecode: true);

        var hwaccelIndex = IndexOf(args, "-hwaccel");
        Assert.Equal("cuda", args[hwaccelIndex + 1]);
        Assert.Equal("cuda", args[IndexOf(args, "-hwaccel_output_format") + 1]);
        Assert.True(hwaccelIndex < IndexOf(args, "-i"));

        Assert.DoesNotContain("-filter:v:0", args);
        Assert.Equal("hevc_nvenc", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Nvenc_hardware_decode_off_keeps_software_decoding()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_nvenc", hardwareDecode: false);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.DoesNotContain("-hwaccel_output_format", args);
        Assert.Equal("hevc_nvenc", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Vaapi_hardware_decode_adds_hwaccel_before_input_and_drops_the_upload_filter()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_vaapi", hardwareDecode: true);

        var hwaccelIndex = IndexOf(args, "-hwaccel");
        Assert.Equal("vaapi", args[hwaccelIndex + 1]);
        Assert.Equal("vaapi", args[IndexOf(args, "-hwaccel_output_format") + 1]);
        Assert.True(hwaccelIndex < IndexOf(args, "-i"));
        Assert.True(IndexOf(args, "-vaapi_device") < IndexOf(args, "-i"));

        Assert.DoesNotContain("-filter:v:0", args);
        Assert.Equal("hevc_vaapi", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Hardware_decode_is_skipped_when_tone_mapping_so_the_software_filter_still_gets_frames()
    {
        // The tone-map runs in software and needs frames in system memory, so the source must
        // be software-decoded and re-uploaded — hardware decode cannot apply here.
        var args = FfmpegCommandBuilder.Build(
            Reencode(tonemap: true), videoEncoder: "hevc_qsv", hardwareDecode: true);

        Assert.DoesNotContain("-hwaccel", args);
        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.Contains("tonemap", chain);
        Assert.Contains("hwupload", chain);
    }

    [Fact]
    public void Qsv_hardware_tone_mapping_keeps_hdr_frames_on_the_gpu_and_outputs_rec709()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(tonemap: true),
            videoEncoder: "hevc_qsv",
            hardwareDecode: true,
            hardwareToneMap: true);

        Assert.Equal("qsv", args[IndexOf(args, "-hwaccel") + 1]);
        Assert.Equal("qsv", args[IndexOf(args, "-hwaccel_output_format") + 1]);
        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.Contains("vpp_qsv=tonemap=1", chain);
        Assert.Contains("format=nv12", chain);
        Assert.Contains("out_color_matrix=bt709", chain);
        Assert.Contains("out_color_primaries=bt709", chain);
        Assert.Contains("out_color_transfer=bt709", chain);
        Assert.DoesNotContain("zscale", chain);
        Assert.DoesNotContain("hwupload", chain);
    }

    [Fact]
    public void Vaapi_hardware_tone_mapping_keeps_hdr_frames_on_the_gpu_and_outputs_rec709()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(tonemap: true),
            videoEncoder: "hevc_vaapi",
            hardwareDecode: true,
            hardwareToneMap: true);

        Assert.Equal("vaapi", args[IndexOf(args, "-hwaccel") + 1]);
        Assert.Equal("vaapi", args[IndexOf(args, "-hwaccel_output_format") + 1]);
        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.Contains("tonemap_vaapi=", chain);
        Assert.Contains("format=nv12", chain);
        Assert.Contains("matrix=bt709", chain);
        Assert.Contains("primaries=bt709", chain);
        Assert.Contains("transfer=bt709", chain);
        Assert.DoesNotContain("zscale", chain);
        Assert.DoesNotContain("hwupload", chain);
    }

    [Theory]
    [InlineData("hevc_qsv", false)]
    [InlineData("hevc_nvenc", true)]
    [InlineData("libx265", true)]
    public void Unsupported_hardware_tone_map_requests_keep_the_software_filter(
        string encoder,
        bool hardwareDecode)
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(tonemap: true),
            videoEncoder: encoder,
            hardwareDecode: hardwareDecode,
            hardwareToneMap: true);

        var chain = args[IndexOf(args, "-filter:v:0") + 1];
        Assert.Contains(HdrToneMap.Filter, chain);
        Assert.DoesNotContain("vpp_qsv", chain);
        Assert.DoesNotContain("tonemap_vaapi", chain);
    }

    [Fact]
    public void Hardware_decode_is_ignored_for_a_software_encoder()
    {
        // A CPU encoder has no GPU device, so the flag is a no-op even when requested.
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: "hevc"), hardwareDecode: true);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.Equal("libx265", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Hardware_decode_off_keeps_the_qsv_upload_filter()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(crf: 24), videoEncoder: "hevc_qsv", hardwareDecode: false);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.Contains("format=qsv", args[IndexOf(args, "-filter:v:0") + 1]);
    }

    [Fact]
    public void Limits_output_to_the_clip_window_when_set()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { ClipSeconds = 60 });

        // -t is an output option, before the output path.
        var clipIndex = IndexOf(args, "-t");
        Assert.Equal("60", args[clipIndex + 1]);
        Assert.True(clipIndex < args.Count - 1);
    }

    [Fact]
    public void Omits_the_clip_window_by_default()
    {
        Assert.DoesNotContain("-t", FfmpegCommandBuilder.Build(Reencode()));
        Assert.DoesNotContain("-ss", FfmpegCommandBuilder.Build(Reencode()));
    }

    [Fact]
    public void Video_clip_uses_a_bounded_input_seek_and_an_exact_output_seek()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { ClipSeconds = 60, ClipStartSeconds = 1800 });

        var inputIndex = IndexOf(args, "-i");
        var seekIndexes = args
            .Select((value, index) => (value, index))
            .Where(item => item.value == "-ss")
            .Select(item => item.index)
            .ToList();

        Assert.Equal(2, seekIndexes.Count);
        Assert.Equal("1790", args[seekIndexes[0] + 1]);
        Assert.True(seekIndexes[0] < inputIndex);
        Assert.Equal("10", args[seekIndexes[1] + 1]);
        Assert.True(seekIndexes[1] > inputIndex);
    }

    [Fact]
    public void Video_clip_near_the_start_uses_only_an_exact_output_seek()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { ClipSeconds = 12, ClipStartSeconds = 5 });

        var seekIndex = IndexOf(args, "-ss");
        Assert.Equal("5", args[seekIndex + 1]);
        Assert.True(seekIndex > IndexOf(args, "-i"));
        Assert.Equal(1, args.Count(value => value == "-ss"));
    }

    [Fact]
    public void Audio_clip_keeps_accurate_input_seeking_for_its_re_encoded_stream()
    {
        var args = FfmpegCommandBuilder.Build(AudioReencode() with
        {
            ClipSeconds = 15,
            ClipStartSeconds = 30
        });

        var seekIndex = IndexOf(args, "-ss");
        Assert.Equal("30", args[seekIndex + 1]);
        Assert.True(seekIndex < IndexOf(args, "-i"));
        Assert.Equal(1, args.Count(value => value == "-ss"));
    }

    [Fact]
    public void Applies_crf_and_preset_when_re_encoding()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 28, preset: "slow"));

        var crfIndex = IndexOf(args, "-crf");
        Assert.Equal("28", args[crfIndex + 1]);
        var presetIndex = IndexOf(args, "-preset");
        Assert.Equal("slow", args[presetIndex + 1]);
    }

    [Fact]
    public void Copies_audio_and_subtitles_when_re_encoding_video()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        var audioIndex = IndexOf(args, "-c:a");
        Assert.Equal("copy", args[audioIndex + 1]);
        var subIndex = IndexOf(args, "-c:s");
        Assert.Equal("copy", args[subIndex + 1]);
    }

    [Fact]
    public void Video_only_clip_maps_and_encodes_only_the_primary_video()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            ClipSeconds = 12,
            ClipStartSeconds = 281,
            VideoOnly = true
        });

        Assert.Contains(("-map", "0:v:0"), MapPairs(args));
        Assert.DoesNotContain(("-map", "0"), MapPairs(args));
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain("-c:s", args);
        Assert.DoesNotContain("-0:t", args);
        Assert.DoesNotContain("-0:d", args);
        Assert.Equal("libx265", args[IndexOf(args, "-c:v:0") + 1]);
    }

    [Fact]
    public void Excludes_the_removed_audio_tracks_from_a_video_re_encode()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode() with { RemoveAudioStreamIndexes = new[] { 1, 3 } });

        Assert.Contains(("-map", "-0:a:1"), MapPairs(args));
        Assert.Contains(("-map", "-0:a:3"), MapPairs(args));
        // The exclusions follow the blanket "-map 0" so they actually remove those streams.
        Assert.True(IndexOf(args, "0") < ((List<string>)args).IndexOf("-0:a:1"));
    }

    [Fact]
    public void Excludes_the_removed_audio_tracks_from_a_remux()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: null, crf: null, preset: null) with { RemoveAudioStreamIndexes = new[] { 0 } });

        Assert.Contains(("-map", "-0:a:0"), MapPairs(args));
        // Still a pure stream copy: the kept tracks are not re-encoded.
        Assert.Equal("copy", args[IndexOf(args, "-c") + 1]);
    }

    [Fact]
    public void Removes_no_audio_tracks_by_default()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.DoesNotContain(args, argument => argument.StartsWith("-0:a:"));
    }

    [Fact]
    public void Excludes_the_removed_subtitle_tracks_alongside_audio()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: null, crf: null, preset: null) with
            {
                RemoveAudioStreamIndexes = new[] { 1 },
                RemoveSubtitleStreamIndexes = new[] { 0, 2 }
            });

        Assert.Contains(("-map", "-0:a:1"), MapPairs(args));
        Assert.Contains(("-map", "-0:s:0"), MapPairs(args));
        Assert.Contains(("-map", "-0:s:2"), MapPairs(args));
        // Still a pure stream copy: the kept tracks are not re-encoded.
        Assert.Equal("copy", args[IndexOf(args, "-c") + 1]);
        // The exclusions follow the blanket "-map 0" so they actually remove those streams.
        Assert.True(IndexOf(args, "0") < ((List<string>)args).IndexOf("-0:s:0"));
    }

    [Fact]
    public void Removes_no_subtitle_tracks_by_default()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.DoesNotContain(args, argument => argument.StartsWith("-0:s:"));
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData(null)]
    public void Matroska_converts_only_kept_mov_text_tracks_with_output_relative_indexes(string? videoCodec)
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            VideoCodec = videoCodec, OutputPath = "/work/film.mkv",
            SourceSubtitleCodecs = ["mov_text", "ass", "mov_text", "hdmv_pgs_subtitle", null],
            RemoveSubtitleStreamIndexes = [0],
        });
        Assert.Equal("ass", args[IndexOf(args, "-c:s:1") + 1]);
        Assert.DoesNotContain("-c:s:0", args);
        Assert.DoesNotContain("-c:s:2", args);
        Assert.DoesNotContain("-c:s:3", args);
        Assert.Equal("copy", args[IndexOf(args, "-c") + 1]);
    }

    [Fact]
    public void Video_only_candidates_do_not_include_subtitle_conversion()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with
        { VideoOnly = true, SourceSubtitleCodecs = ["mov_text"] });
        Assert.DoesNotContain("-c:s:0", args);
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".m4v")]
    [InlineData(".mov")]
    public void Converts_subtitles_to_mov_text_for_mp4_family_video_outputs(string extension)
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { OutputPath = $"/work/Movie.opt{extension}" });

        var subIndex = IndexOf(args, "-c:s");
        Assert.Equal("mov_text", args[subIndex + 1]);
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".m4v")]
    [InlineData(".mov")]
    public void Drops_attachment_and_data_streams_for_mp4_family_video_outputs(string extension)
    {
        // A Matroska source can carry a font/cover attachment (codec "none") or a data stream.
        // MP4/MOV cannot mux those: ffmpeg reports "Could not find tag for codec none" and aborts
        // the whole job before writing a frame. They must be excluded so the file still transcodes.
        var args = FfmpegCommandBuilder.Build(Reencode() with { OutputPath = $"/work/Movie.opt{extension}" });

        Assert.Contains(("-map", "-0:t"), MapPairs(args));
        Assert.Contains(("-map", "-0:d"), MapPairs(args));
        // The exclusions follow the blanket "-map 0" so they actually remove those streams.
        Assert.True(IndexOf(args, "0") < ((List<string>)args).IndexOf("-0:t"));
    }

    [Fact]
    public void Keeps_attachment_and_data_streams_for_a_software_matroska_video_output()
    {
        // A CPU encode to Matroska can hold attachments and data streams, so the copy keeps them.
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.DoesNotContain("-0:t", args);
        Assert.DoesNotContain("-0:d", args);
    }

    [Fact]
    public void Drops_data_streams_for_a_hardware_matroska_re_encode_but_keeps_attachments()
    {
        // A hardware encoder can abort on a data stream even in Matroska, so drop those; the font
        // attachment is fine and stays.
        var args = FfmpegCommandBuilder.Build(Reencode(), videoEncoder: "hevc_qsv");

        Assert.Contains(("-map", "-0:d"), MapPairs(args));
        Assert.DoesNotContain("-0:t", args);
    }

    [Theory]
    [InlineData("/work/Movie.opt.mkv")]
    [InlineData("/work/Movie.opt.mp4")]
    public void Av1_nvenc_excludes_attached_pictures_without_dropping_the_primary_video(string outputPath)
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: "av1") with { OutputPath = outputPath }, videoEncoder: "av1_nvenc");

        Assert.Contains(("-map", "0"), MapPairs(args));
        Assert.Contains(("-map", "-0:v:disp:attached_pic"), MapPairs(args));
        Assert.Equal("av1_nvenc", args[IndexOf(args, "-c:v:0") + 1]);
        Assert.True(IndexOf(args, "0") < ((List<string>)args).IndexOf("-0:v:disp:attached_pic"));
    }

    [Fact]
    public void A_video_remux_keeps_attached_pictures_in_matroska()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: null));

        Assert.DoesNotContain(("-map", "-0:v:disp:attached_pic"), MapPairs(args));
    }

    [Fact]
    public void Av1_nvenc_does_not_pass_through_timestamps_for_a_constant_frame_rate_source()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: "av1"), videoEncoder: "av1_nvenc");

        Assert.DoesNotContain("-fps_mode", args);
    }

    [Fact]
    public void Av1_nvenc_preserves_a_known_variable_frame_rate_source()
    {
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: "av1") with { SourceIsVariableFrameRate = true }, videoEncoder: "av1_nvenc");

        Assert.Equal("passthrough", args[IndexOf(args, "-fps_mode") + 1]);
        Assert.Equal("demux", args[IndexOf(args, "-enc_time_base:v:0") + 1]);
    }

    [Fact]
    public void Regenerates_timestamps_for_a_video_job_before_the_input()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        // -fflags +genpts is a demuxer flag: it must precede -i to apply to the source.
        var index = IndexOf(args, "-fflags");
        Assert.True(index >= 0);
        Assert.Equal("+genpts", args[index + 1]);
        Assert.True(index < IndexOf(args, "-i"));
    }

    [Fact]
    public void Regenerates_timestamps_for_a_remux_too_but_not_for_an_audio_job()
    {
        Assert.Contains("+genpts", FfmpegCommandBuilder.Build(Reencode(videoCodec: null)));
        Assert.DoesNotContain("-fflags", FfmpegCommandBuilder.Build(AudioReencode()));
    }

    [Fact]
    public void A_source_whose_demuxer_timing_is_kept_is_not_given_regenerated_timestamps()
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with { RegeneratePresentationTimestamps = false });

        Assert.DoesNotContain("+genpts", args);
        Assert.DoesNotContain("-fflags", args);
    }

    [Fact]
    public void Drops_attachment_and_data_streams_for_an_mp4_remux()
    {
        // A remux from .mkv to .mp4 hits the same wall, so the exclusion must apply there too.
        var args = FfmpegCommandBuilder.Build(
            Reencode(videoCodec: null) with { OutputPath = "/work/Movie.opt.mp4" });

        Assert.Contains(("-map", "-0:t"), MapPairs(args));
        Assert.Contains(("-map", "-0:d"), MapPairs(args));
    }

    // Pairs each "-map" with the argument that follows it, so a negative-mapping exclusion can be
    // asserted unambiguously (there are several "-map" arguments in a command).
    private static IEnumerable<(string, string)> MapPairs(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == "-map")
            {
                yield return (args[i], args[i + 1]);
            }
        }
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".mkv")]
    public void Preserves_variable_timing_when_the_source_was_identified_as_vfr(string extension)
    {
        var args = FfmpegCommandBuilder.Build(Reencode() with
        {
            OutputPath = $"/work/Movie.opt{extension}",
            SourceIsVariableFrameRate = true
        });

        var index = IndexOf(args, "-fps_mode");
        Assert.Equal("passthrough", args[index + 1]);
        Assert.Equal("demux", args[IndexOf(args, "-enc_time_base:v:0") + 1]);
    }

    [Theory]
    [InlineData("libx265", ".mp4")]
    [InlineData("hevc_qsv", ".mp4")]
    [InlineData("hevc_qsv", ".mkv")]
    [InlineData("hevc_nvenc", ".mp4")]
    [InlineData("hevc_vaapi", ".mkv")]
    [InlineData("hevc_videotoolbox", ".mp4")]
    public void Constant_rate_passthrough_preserves_source_timestamp_precision(string encoder, string extension)
    {
        // This used to assert the opposite, and that is what let the bug through. FFmpeg's default
        // frame-rate handling drops frames whose timestamps collide, and it does that on sources
        // ffprobe is perfectly happy to call constant: a VC-1 WEBRip declaring 25/1 for both
        // avg_frame_rate and r_frame_rate lost eight frames in its first two hundred seconds.
        //
        // The dangerous source is the one that looks regular and is not, so the rule cannot be
        // conditional on having noticed.
        var args = FfmpegCommandBuilder.Build(
            Reencode() with { OutputPath = $"/work/Movie.opt{extension}" }, videoEncoder: encoder);

        Assert.Equal("passthrough", args[IndexOf(args, "-fps_mode") + 1]);
        // Constant fractional-rate Matroska can have finer timestamps than the encoder default.
        // Passthrough alone collapses timestamps or fails muxing instead of preserving the cadence.
        Assert.Contains("-enc_time_base:v:0", args);
        Assert.Equal("demux", args[IndexOf(args, "-enc_time_base:v:0") + 1]);
    }

    [Fact]
    public void Dropping_frames_is_what_made_an_encode_unmeasurable()
    {
        // Recorded here because the cost was not obvious. Once the candidate has fewer frames than
        // the source, frame N of one is no longer frame N of the other, and every windowed VMAF
        // comparison comes apart: the same pair measured 9.4 against the source and 81 against a
        // reference cut the same lossy way. Whole seasons failed verification on quality that was
        // never the problem, and the frames were gone from the library besides.
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.Contains("-fps_mode", args);
        Assert.Equal("passthrough", args[IndexOf(args, "-fps_mode") + 1]);
    }

    [Fact]
    public void Does_not_force_cfr_on_a_remux_only_job()
    {
        // A remux copies the video stream untouched, so frame timing is never rewritten.
        Assert.DoesNotContain("-fps_mode",
            FfmpegCommandBuilder.Build(Reencode(videoCodec: null) with
            {
                OutputPath = "/work/Movie.opt.mp4",
                SourceIsVariableFrameRate = true
            }));
    }

    [Fact]
    public void Remux_only_copies_all_streams_and_never_re_encodes()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: null));

        Assert.DoesNotContain("-c:v", args);
        Assert.DoesNotContain("-crf", args);
        var cIndex = IndexOf(args, "-c");
        Assert.Equal("copy", args[cIndex + 1]);
    }

    [Fact]
    public void Adds_a_tonemap_filter_when_converting_hdr_to_sdr()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: true));

        var vfIndex = IndexOf(args, "-filter:v:0");
        Assert.True(vfIndex >= 0);
        Assert.Contains("tonemap", args[vfIndex + 1]);
    }

    [Fact]
    public void Does_not_add_a_tonemap_filter_otherwise()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(tonemap: false));

        Assert.DoesNotContain("-filter:v:0", args);
    }

    [Fact]
    public void Stamps_the_optimisation_marker_into_the_output_metadata()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(), optimisedMarker: "0.4.2");

        var metaIndex = IndexOf(args, "-metadata");
        Assert.True(metaIndex >= 0);
        Assert.Equal("optimisarr=0.4.2", args[metaIndex + 1]);
        // The marker is an output option, before the output path.
        Assert.True(metaIndex < args.Count - 1);
    }

    [Fact]
    public void Stamps_the_marker_on_a_remux_too()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: null), optimisedMarker: "0.4.2");

        var metaIndex = IndexOf(args, "-metadata");
        Assert.Equal("optimisarr=0.4.2", args[metaIndex + 1]);
    }

    [Fact]
    public void Adds_the_mp4_flag_so_custom_tags_round_trip_for_mp4_outputs()
    {
        var spec = Reencode() with { OutputPath = "/work/Movie.opt.mp4" };

        var args = FfmpegCommandBuilder.Build(spec, optimisedMarker: "0.4.2");

        var flagsIndex = IndexOf(args, "-movflags");
        Assert.True(flagsIndex >= 0);
        Assert.Equal("use_metadata_tags", args[flagsIndex + 1]);
    }

    // FFmpeg writes an MP4 video's tags as the iTunes atoms it knows, a MOV's as a few QuickTime text
    // atoms, and with use_metadata_tags all as QuickTime keys without the cover art. The source's own
    // tags and cover art are written into the new file after the encode instead (#598).
    [Theory]
    [InlineData("hevc", ".mp4")]
    [InlineData(null, ".mov")]
    public void Leaves_the_tags_of_an_mp4_video_from_an_mp4_source_to_be_written_after_the_encode(string? codec, string extension)
    {
        var spec = Reencode(videoCodec: codec) with
        {
            InputPath = "/data/films/Movie" + extension, OutputPath = "/work/Movie" + extension, CopiesSourceMp4Tags = true,
        };

        var args = FfmpegCommandBuilder.Build(spec, optimisedMarker: "0.4.2");

        Assert.True(FfmpegCommandBuilder.CopiesSourceMp4TagsAfterEncode(spec));
        Assert.DoesNotContain("-movflags", args);
        Assert.DoesNotContain("optimisarr=0.4.2", args);
        // The cover art is copied with the tags, so it never reaches the encoder as the first video stream.
        Assert.Equal("-0:v:disp:attached_pic", args[IndexOf(args, "-0:d") + 2]);
        Assert.Single(args, arg => arg == "-0:v:disp:attached_pic");
    }

    [Fact]
    public void A_picture_only_comparison_keeps_its_own_mapping_and_no_tags_are_copied_into_it()
    {
        var spec = Reencode() with { OutputPath = "/work/Movie.mp4", CopiesSourceMp4Tags = true, VideoOnly = true };

        Assert.False(FfmpegCommandBuilder.CopiesSourceMp4TagsAfterEncode(spec));
        Assert.DoesNotContain("-0:v:disp:attached_pic", FfmpegCommandBuilder.Build(spec));
    }

    // With use_metadata_tags FFmpeg writes every tag of an M4A as QuickTime keys, which most music
    // software cannot read, and drops its cover art; Optimisarr writes the marker after the encode (#593).
    [Theory]
    [InlineData(".m4a")]
    [InlineData(".m4b")]
    public void Leaves_the_tags_of_mp4_audio_outputs_as_the_itunes_atoms_ffmpeg_writes(string extension)
    {
        var spec = AudioReencode() with { OutputPath = $"/work/Track{extension}" };

        var args = FfmpegCommandBuilder.Build(spec, optimisedMarker: "0.4.2");

        Assert.DoesNotContain("-movflags", args);
        Assert.DoesNotContain("optimisarr=0.4.2", args);
    }

    [Fact]
    public void Does_not_add_the_mp4_flag_for_a_matroska_output()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(), optimisedMarker: "0.4.2");

        Assert.DoesNotContain("-movflags", args);
    }

    [Fact]
    public void Omits_the_marker_when_none_is_given()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.DoesNotContain("-metadata", args);
    }

    [Fact]
    public void Re_encodes_a_videos_audio_when_an_audio_encoder_is_set()
    {
        var spec = Reencode() with { AudioEncoder = "aac", AudioBitrateKbps = 160 };

        var args = FfmpegCommandBuilder.Build(spec);

        var audioIndex = IndexOf(args, "-c:a");
        Assert.Equal("aac", args[audioIndex + 1]);
        var bitrateIndex = IndexOf(args, "-b:a");
        Assert.Equal("160k", args[bitrateIndex + 1]);
        // Video is still re-encoded and subtitles copied.
        Assert.Equal("libx265", args[IndexOf(args, "-c:v:0") + 1]);
        Assert.Equal("copy", args[IndexOf(args, "-c:s") + 1]);
    }

    [Fact]
    public void Re_encodes_the_audio_of_a_remux_only_job_when_requested()
    {
        var spec = Reencode(videoCodec: null) with { AudioEncoder = "aac", AudioBitrateKbps = 160 };

        var args = FfmpegCommandBuilder.Build(spec);

        // Video and subtitles still copy via the blanket "-c copy"; only audio is overridden.
        Assert.Equal("copy", args[IndexOf(args, "-c") + 1]);
        Assert.DoesNotContain("-c:v", args);
        var audioIndex = IndexOf(args, "-c:a");
        Assert.Equal("aac", args[audioIndex + 1]);
        Assert.Equal("160k", args[IndexOf(args, "-b:a") + 1]);
    }

    [Fact]
    public void Copies_audio_with_no_bitrate_when_no_audio_encoder_is_set()
    {
        var args = FfmpegCommandBuilder.Build(Reencode());

        Assert.Equal("copy", args[IndexOf(args, "-c:a") + 1]);
        Assert.DoesNotContain("-b:a", args);
    }

    [Fact]
    public void Downmixes_an_audio_job_to_stereo_when_requested()
    {
        var spec = AudioReencode() with { DownmixToStereo = true };

        var args = FfmpegCommandBuilder.Build(spec);

        var acIndex = IndexOf(args, "-ac");
        Assert.Equal("2", args[acIndex + 1]);
    }

    [Fact]
    public void Downmixes_a_videos_re_encoded_audio_to_stereo_when_requested()
    {
        var spec = Reencode() with { AudioEncoder = "aac", AudioBitrateKbps = 160, DownmixToStereo = true };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.Equal("aac", args[IndexOf(args, "-c:a") + 1]);
        Assert.Equal("2", args[IndexOf(args, "-ac") + 1]);
    }

    [Fact]
    public void Does_not_downmix_when_not_requested()
    {
        Assert.DoesNotContain("-ac", FfmpegCommandBuilder.Build(AudioReencode()));
        Assert.DoesNotContain("-ac", FfmpegCommandBuilder.Build(Reencode()));
    }

    [Fact]
    public void BuildCommand_InjectsChannelMap_ForOpusWith51Side()
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = "5.1(side)"
        };

        var args = FfmpegCommandBuilder.Build(spec);

        var filterIndex = IndexOf(args, "-af");
        Assert.True(filterIndex > 0);
        Assert.Equal("channelmap=channel_layout=5.1", args[filterIndex + 1]);
        // The filter belongs to the output, after the input it applies to.
        Assert.True(filterIndex > IndexOf(args, "-i"));
    }

    [Fact]
    public void BuildCommand_InjectsChannelMap_ForAVideoJobWith51Side()
    {
        var spec = Reencode() with { AudioEncoder = "libopus", SourceAudioChannelLayout = "5.1(side)" };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.Equal("libopus", args[IndexOf(args, "-c:a") + 1]);
        Assert.Equal("channelmap=channel_layout=5.1", args[IndexOf(args, "-af") + 1]);
    }

    [Theory]
    [InlineData("5.1")]
    [InlineData("stereo")]
    [InlineData("mono")]
    [InlineData("7.1")]
    public void BuildCommand_DoesNotInjectChannelMap_ForALayoutOpusEncodesAsItIs(string layout)
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = layout
        };

        Assert.DoesNotContain("-af", FfmpegCommandBuilder.Build(spec));
    }

    [Theory]
    [InlineData("aac")]
    [InlineData("libmp3lame")]
    public void BuildCommand_DoesNotInjectChannelMap_ForANonOpusEncoder(string encoder)
    {
        var spec = AudioReencode() with { AudioEncoder = encoder, SourceAudioChannelLayout = "5.1(side)" };

        Assert.DoesNotContain("-af", FfmpegCommandBuilder.Build(spec));
    }

    [Fact]
    public void BuildCommand_DoesNotInjectChannelMap_WhenTheLibraryTurnsTheConversionOff()
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = "5.1(side)",
            NormalizeOpusChannelLayout = false
        };

        Assert.DoesNotContain("-af", FfmpegCommandBuilder.Build(spec));
    }

    [Fact]
    public void BuildCommand_DoesNotInjectChannelMap_ForAStereoDownmix()
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = "5.1(side)",
            DownmixToStereo = true
        };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.DoesNotContain("-af", args);
        Assert.Equal("2", args[IndexOf(args, "-ac") + 1]);
    }

    [Fact]
    public void BuildCommand_KeepsAnExplicitAudioFilterInsteadOfOverridingIt()
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = "5.1(side)",
            AudioFilter = "loudnorm=I=-16"
        };

        var args = FfmpegCommandBuilder.Build(spec);

        Assert.Equal("loudnorm=I=-16", args[IndexOf(args, "-af") + 1]);
    }

    [Fact]
    public void TheAppliedAudioFilter_MatchesTheFilterTheCommandCarries()
    {
        var spec = AudioReencode() with
        {
            OutputPath = "/work/Track.opus",
            AudioEncoder = "libopus",
            SourceAudioChannelLayout = "5.1(side)"
        };

        var args = FfmpegCommandBuilder.Build(spec);
        var resolution = FfmpegCommandBuilder.ResolveAudioFilter(spec);

        Assert.Equal("channelmap=channel_layout=5.1", resolution.Chain);
        Assert.Equal("channelmap=channel_layout=5.1", args[IndexOf(args, "-af") + 1]);
        Assert.Equal(AudioChannelLayoutOutcome.Normalised, resolution.Layout.Outcome);
    }

    [Fact]
    public void Deinterlacing_comes_before_the_crop_and_scale_and_keeps_the_source_frame_rate()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with
        {
            Deinterlace = true,
            CropTo = new CropRect(720, 400, 0, 88),
            DownscaleTo = new PictureSize(640, 356),
        });

        var chain = args[args.ToList().IndexOf("-filter:v:0") + 1];
        Assert.StartsWith("bwdif=mode=send_frame:parity=auto:deint=interlaced,crop=", chain);
    }

    [Theory]
    [InlineData("hevc_nvenc")]
    [InlineData("hevc_qsv")]
    [InlineData("hevc_vaapi")]
    public void Deinterlacing_decodes_in_software_because_the_filter_needs_frames_in_memory(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with { Deinterlace = true }, videoEncoder: encoder, hardwareDecode: true);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.Contains(VideoFieldOrder.DeinterlaceFilter, args[args.ToList().IndexOf("-filter:v:0") + 1]);
    }

    [Theory]
    [InlineData("hevc_vaapi")]
    [InlineData("hevc_qsv")]
    public void Deinterlacing_uses_the_software_tone_map_because_a_hardware_one_needs_gpu_surfaces(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24, tonemap: true) with { Deinterlace = true }, videoEncoder: encoder, hardwareDecode: true, hardwareToneMap: true);

        var chain = args[args.ToList().IndexOf("-filter:v:0") + 1];
        Assert.DoesNotContain("tonemap_vaapi", chain);
        Assert.DoesNotContain("vpp_qsv", chain);
        Assert.StartsWith(VideoFieldOrder.DeinterlaceFilter, chain);
    }

    [Fact]
    public void Noise_is_reduced_after_deinterlacing_and_before_the_crop_and_scale()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with
        {
            Deinterlace = true,
            Denoise = NoiseReduction.Light,
            CropTo = new CropRect(720, 400, 0, 88),
            DownscaleTo = new PictureSize(640, 356),
        });

        var chain = args[args.ToList().IndexOf("-filter:v:0") + 1];
        Assert.StartsWith($"{VideoFieldOrder.DeinterlaceFilter},{NoiseReductionFilter.For(NoiseReduction.Light)},crop=", chain);
    }

    [Theory]
    [InlineData("hevc_nvenc")]
    [InlineData("hevc_qsv")]
    [InlineData("hevc_vaapi")]
    public void Noise_reduction_decodes_in_software_because_the_filter_needs_frames_in_memory(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with { Denoise = NoiseReduction.Strong }, videoEncoder: encoder, hardwareDecode: true);

        Assert.DoesNotContain("-hwaccel", args);
        Assert.StartsWith(NoiseReductionFilter.For(NoiseReduction.Strong)!, args[args.ToList().IndexOf("-filter:v:0") + 1]);
    }

    [Fact]
    public void Noise_reduction_uses_the_software_tone_map_because_a_hardware_one_needs_gpu_surfaces()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24, tonemap: true) with { Denoise = NoiseReduction.Light },
            videoEncoder: "hevc_vaapi", hardwareDecode: true, hardwareToneMap: true);

        Assert.DoesNotContain("tonemap_vaapi", args[args.ToList().IndexOf("-filter:v:0") + 1]);
    }

    [Fact]
    public void Without_the_choice_no_noise_filter_is_added() =>
        Assert.DoesNotContain(FfmpegCommandBuilder.Build(Reencode(crf: 24)), argument => argument.Contains("hqdn3d"));

    [Fact]
    public void Without_the_choice_no_deinterlace_filter_is_added() =>
        Assert.DoesNotContain(FfmpegCommandBuilder.Build(Reencode(crf: 24)), argument => argument.Contains("bwdif"));

    // --- Keyframe interval ---------------------------------------------------------------------

    [Theory]
    [InlineData("libx264")]
    [InlineData("libx265")]
    [InlineData("libsvtav1")]
    [InlineData("hevc_nvenc")]
    [InlineData("av1_nvenc")]
    [InlineData("hevc_qsv")]
    [InlineData("av1_qsv")]
    [InlineData("hevc_vaapi")]
    [InlineData("hevc_videotoolbox")]
    [InlineData("h264_videotoolbox")]
    [InlineData("hevc_amf")]
    [InlineData("h264_amf")]
    public void A_keyframe_interval_reaches_every_encoder_family_as_its_gop_length(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with { KeyframeIntervalFrames = 240 }, videoEncoder: encoder).ToList();

        Assert.Equal("240", args[args.IndexOf("-g") + 1]);
        Assert.Single(args, argument => argument == "-g");
        Assert.True(args.IndexOf("-g") > args.IndexOf("-c:v:0"), "an output option of the re-encoded stream");
    }

    [Theory]
    [InlineData("libx264")]
    [InlineData("libx265")]
    [InlineData("libsvtav1")]
    [InlineData("hevc_nvenc")]
    [InlineData("hevc_qsv")]
    [InlineData("hevc_vaapi")]
    [InlineData("hevc_amf")]
    public void The_encoder_default_sends_no_gop_length_and_no_minimum(string encoder)
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: encoder);

        Assert.DoesNotContain("-g", args);
        Assert.DoesNotContain("-keyint_min", args);
    }

    [Theory]
    [InlineData("hevc_videotoolbox")]
    [InlineData("h264_videotoolbox")]
    public void VideoToolbox_left_at_the_encoder_default_keeps_keyframes_250_frames_apart(string encoder)
    {
        // FFmpeg hands VideoToolbox its generic GOP of 12 frames, two keyframes a second, which
        // made Mac output far larger than the other encoders' at the same quality (#612).
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24), videoEncoder: encoder).ToList();

        Assert.Equal("250", args[args.IndexOf("-g") + 1]);
        Assert.Single(args, argument => argument == "-g");
        Assert.DoesNotContain("-keyint_min", args);
        Assert.True(args.IndexOf("-g") > args.IndexOf("-c:v:0"), "an output option of the re-encoded stream");
    }

    [Fact]
    public void A_library_keyframe_interval_replaces_the_videotoolbox_default()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(crf: 24) with { KeyframeIntervalFrames = 48 }, videoEncoder: "hevc_videotoolbox").ToList();

        Assert.Equal("48", args[args.IndexOf("-g") + 1]);
        Assert.Single(args, argument => argument == "-g");
    }

    [Fact]
    public void The_software_fallback_of_a_videotoolbox_encode_keeps_the_encoder_default()
    {
        // The default belongs to VideoToolbox; x265's own default is already long.
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: "hevc", crf: 24));

        Assert.DoesNotContain("-g", args);
    }

    [Fact]
    public void A_keyframe_interval_never_sets_a_minimum_or_touches_scene_cut_detection()
    {
        var args = FfmpegCommandBuilder.Build(Reencode(videoCodec: "hevc", crf: 24) with { KeyframeIntervalFrames = 240 });

        Assert.DoesNotContain("-keyint_min", args);
        Assert.DoesNotContain("-sc_threshold", args);
        Assert.DoesNotContain(args, argument => argument.Contains("keyint", StringComparison.Ordinal));
    }

    [Fact]
    public void A_remux_has_no_encoder_to_give_a_keyframe_interval() =>
        Assert.DoesNotContain("-g", FfmpegCommandBuilder.Build(Reencode(videoCodec: null) with { KeyframeIntervalFrames = 240 }));

    [Fact]
    public void A_remux_on_videotoolbox_has_no_encoder_to_give_a_keyframe_interval() =>
        Assert.DoesNotContain("-g", FfmpegCommandBuilder.Build(Reencode(videoCodec: null), videoEncoder: "hevc_videotoolbox"));
}
