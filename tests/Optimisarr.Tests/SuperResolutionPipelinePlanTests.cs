using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

/// <summary>
/// The plan decides everything before a process starts: where the frame trees go, the exact
/// arguments of the three stages, and the frame count everything downstream is held to. The
/// refusals keep an unsuitable source — HDR, VFR, a hardware encoder — away from a pipeline
/// that would produce a wrong result, and fail with the reason instead of silently running.
/// </summary>
public sealed class SuperResolutionPipelinePlanTests
{
    private static readonly SuperResolutionOptions Options = SuperResolutionOptions.Defaults;

    private static QueueDispatcher.JobWork VideoWork(
        bool variableFrameRate = false,
        bool isHdr = false,
        CropRect? CropTo = null,
        PictureSize? DownscaleTo = null,
        FrameRateDecimation? FrameRate = null) =>
        new(
            Spec: Spec(variableFrameRate) with { CropTo = CropTo, DownscaleTo = DownscaleTo, FrameRate = FrameRate },
            Arguments: ["-version"],
            VideoEncoder: "libx265",
            VideoQuality: new EncoderQuality(20, 20, "Crf", 0),
            IsDisposable: false,
            IsCalibration: false,
            DurationSeconds: 40,
            FrameCount: 960,
            VideoFrameRate: 24,
            MoveOnComplete: false,
            TargetFolder: null,
            MoveOverwrite: false,
            MediaFileId: 42,
            Original: new OriginalSnapshot("/media/source.mkv", 10_000_000, 40, 1, 0, isHdr, isHdr),
            VerificationPolicy: VerificationPolicy.Default,
            VideoQualityStrategy: VideoQualityStrategy.Fixed,
            Placement: WorkPlacement.Anywhere,
            AdaptiveVideoQuality: null,
            AutoReplace: false,
            CpuThreadLimit: 4,
            HardwareDecodeRequested: false,
            HardwareToneMapRequested: false,
            SourcePicture: new PictureSize(640, 360));

    private static TranscodeSpec Spec(bool variableFrameRate = false) => new TranscodeSpec(
            "/media/source.mkv", "/work/42/candidate.mkv",
            VideoCodec: "hevc", Crf: 20, Preset: "slow", TonemapToSdr: false,
            SourceIsVariableFrameRate: variableFrameRate);

    [Fact]
    public void Each_attempt_gets_its_own_scratch_outside_every_media_files_work_folder()
    {
        var first = WorkOutputRoot.ForSuperResolution("/work", 42, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = WorkOutputRoot.ForSuperResolution("/work", 42, Guid.Parse("00000000-0000-0000-0000-000000000002"));

        Assert.NotEqual(first, second);
        Assert.StartsWith("/work/super-resolution/", first);
        Assert.DoesNotContain("/work/42/", first);
    }

    [Fact]
    public void Startup_clears_only_the_super_resolution_scratch_root()
    {
        var work = Directory.CreateTempSubdirectory("optimisarr-sr-scratch-").FullName;
        try
        {
            var stale = WorkOutputRoot.ForSuperResolution(work, 7, Guid.NewGuid());
            Directory.CreateDirectory(Path.Combine(stale, "in-000000"));
            File.WriteAllText(Path.Combine(stale, "in-000000", "f00000000.png"), "stale");
            var candidate = Path.Combine(work, "7", "candidate.mkv");
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            File.WriteAllText(candidate, "kept");

            SuperResolutionScratch.ClearAtStartup(work);

            Assert.False(Directory.Exists(stale));
            Assert.True(File.Exists(candidate));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    [PosixFact]
    public void Startup_never_follows_a_linked_scratch_root_out_of_the_work_folder()
    {
        var work = Directory.CreateTempSubdirectory("optimisarr-sr-linked-").FullName;
        var outside = Directory.CreateTempSubdirectory("optimisarr-sr-outside-").FullName;
        try
        {
            var original = Path.Combine(outside, "original.mkv");
            File.WriteAllText(original, "keep me");
            Directory.CreateDirectory(Path.Combine(outside, "1-abc"));
            Directory.CreateSymbolicLink(WorkOutputRoot.SuperResolutionRoot(work), outside);

            SuperResolutionScratch.ClearAtStartup(work);

            Assert.True(File.Exists(original));
            Assert.True(Directory.Exists(Path.Combine(outside, "1-abc")));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void Upscaled_work_expects_the_upscaled_size_and_always_waits_for_review()
    {
        var work = VideoWork() with { AutoReplace = true, SourcePicture = new PictureSize(1920, 1080) };

        var prepared = QueueDispatcher.PrepareSuperResolutionWork(work, Options with { Scale = 2 }, SuperResolutionQualityCheck.BrokenFramesOnly);

        Assert.Equal(3840, prepared.Original.ExpectedWidth);
        Assert.Equal(2160, prepared.Original.ExpectedHeight);
        // No metric can prove an upscale looks better, so a person approves every replacement.
        Assert.False(prepared.AutoReplace);
        Assert.False(prepared.VerificationPolicy.RequireSizeReduction);
        Assert.True(prepared.BypassSizePreflight);
    }

    [Fact]
    public void An_anamorphic_dvd_is_upscaled_at_its_stored_size_and_must_keep_its_pixel_shape()
    {
        // A PAL widescreen DVD stores 720x576 and is shown at 1024x576. The engine doubles the
        // stored picture; the pixel shape written on the output makes it display at 2048x1152.
        var work = VideoWork() with { SourcePicture = new PictureSize(720, 576) };

        var prepared = QueueDispatcher.PrepareSuperResolutionWork(work, Options with { Scale = 2 }, SuperResolutionQualityCheck.BrokenFramesOnly);

        Assert.Equal(1440, prepared.Original.ExpectedWidth);
        Assert.Equal(1152, prepared.Original.ExpectedHeight);
        Assert.True(prepared.Original.PixelShapeMustMatch);
    }

    [Fact]
    public void Upscaled_work_cannot_move_or_overwrite_a_destination_before_review()
    {
        var work = VideoWork() with
        {
            SourcePicture = new PictureSize(640, 360),
            MoveOnComplete = true,
            TargetFolder = "/existing-destination",
            MoveOverwrite = true,
            AutoReplace = true,
        };

        var prepared = QueueDispatcher.PrepareSuperResolutionWork(work, Options, SuperResolutionQualityCheck.Off);

        Assert.False(prepared.MoveOnComplete);
        Assert.False(prepared.MoveOverwrite);
        Assert.Null(prepared.TargetFolder);
        Assert.False(prepared.AutoReplace);
    }

    [Theory]
    [InlineData("truehd")]
    [InlineData("mlp")]
    [InlineData("pcm_bluray")]
    [InlineData("pcm_dvd")]
    [InlineData("alac")]
    public void Upscale_planning_preserves_audio_in_matroska_despite_library_aac_rules(string sourceAudio)
    {
        var saved = RuleProfileDefaults.For(RuleProfile.ConservativeHevc) with
        {
            TargetContainer = "mp4", VideoAudioCodec = "aac", DownmixToStereo = true,
            NormalizeOpusChannelLayout = true,
        };
        var effective = QueueDispatcher.SuperResolutionRules(saved, enabledForAttempt: true);
        var spec = TranscodeSpecResolver.Resolve(effective, "/source/input.mkv", "input.mkv", "/work/1",
            false, 18, "fast", sourceHasMp4IncompatibleAudio: AudioContainerCompatibility.IsMp4Incompatible(sourceAudio),
            sourceAudioCodecs: [sourceAudio]);

        Assert.Equal(".mkv", Path.GetExtension(spec.OutputPath));
        Assert.Null(spec.AudioEncoder);
        Assert.False(effective.DownmixToStereo);
        Assert.False(effective.NormalizeOpusChannelLayout);
        Assert.Equal("aac", saved.VideoAudioCodec);
    }

    [Fact]
    public void Non_upscale_planning_keeps_the_saved_audio_rules()
    {
        var saved = RuleProfileDefaults.For(RuleProfile.ConservativeHevc);
        Assert.Same(saved, QueueDispatcher.SuperResolutionRules(saved, enabledForAttempt: false));
    }

    [Fact]
    public void Upscaled_work_is_verified_as_copying_its_audio()
    {
        // The encoder copies audio untouched, so verification must not expect a re-encode, a
        // downmix or a filter, and no soundtrack bitrate search runs for it.
        var work = VideoWork() with
        {
            SourcePicture = new PictureSize(1920, 1080),
            AdaptiveSoundtrackQuality = true,
        };
        work = work with { Original = work.Original with { AudioReencoded = true, AudioDownmixed = true, AudioFiltered = true, ExpectedAudioCodec = "aac" } };

        var prepared = QueueDispatcher.PrepareSuperResolutionWork(work, Options, SuperResolutionQualityCheck.BrokenFramesOnly);

        Assert.False(prepared.Original.AudioReencoded);
        Assert.False(prepared.Original.AudioDownmixed);
        Assert.False(prepared.Original.AudioFiltered);
        Assert.Null(prepared.Original.ExpectedAudioCodec);
        Assert.False(prepared.AdaptiveSoundtrackQuality);
    }

    [Fact]
    public void An_hdr_source_is_refused_before_anything_runs()
    {
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(VideoWork(isHdr: true), Options));
    }

    [Fact]
    public void A_picture_too_large_for_any_batch_is_refused_by_size_rather_than_as_missing_space()
    {
        var work = VideoWork() with { SourcePicture = new PictureSize(8192, 4320) };

        var refusal = Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(work, Options with { Scale = 4, NoiseLevel = 0 }));

        Assert.Contains("8192x4320", refusal.Message);
    }

    [Theory]
    [InlineData("/work/a.mkv", 2, 1, true)]
    [InlineData("/work/a.mkv", 2, 2, false)]
    [InlineData("/work/a.mp4", 2, 0, false)]
    public void Lost_attachments_are_named_except_in_mp4_which_cannot_hold_any(string candidate, int source, int kept, bool refused)
    {
        SuperResolutionSource With(int attachments) => new(null, 0, attachments);

        Assert.Equal(refused, QueueDispatcher.MissingAttachments(With(source), With(kept), candidate) is not null);
    }

    [Fact]
    public void A_variable_frame_rate_source_is_refused()
    {
        var work = VideoWork(variableFrameRate: true);
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(work, Options));
    }

    [Theory]
    [InlineData("h264_nvenc")]
    [InlineData("hevc_nvenc")]
    [InlineData("av1_nvenc")]
    public void Nvenc_can_encode_the_upscaled_software_frames(string encoder)
    {
        QueueDispatcher.RefuseUnsuitableSource(VideoWork() with { VideoEncoder = encoder }, Options);
    }

    [Theory]
    [InlineData("hevc_qsv")]
    [InlineData("hevc_vaapi")]
    [InlineData("hevc_videotoolbox")]
    public void An_unqualified_hardware_encoder_is_refused(string encoder)
    {
        var work = VideoWork() with { VideoEncoder = encoder };
        var problem = Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(work, Options));
        Assert.Contains(encoder, problem.Message);
    }

    [Fact]
    public void An_invalid_engine_configuration_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(VideoWork(), Options with { Scale = 9 }));
    }

    [Fact]
    public void Library_geometry_rules_are_refused_instead_of_being_silently_ignored()
    {
        // The spec these rules produce is what a super-resolution job would have to contradict:
        // the engine upscales every frame, so a crop, a downscale or a frame-rate cap either
        // applies before it (changing what it sees) or is dropped (changing what was promised).
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(
                VideoWork(CropTo: new CropRect(640, 360, 0, 0)), Options));
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(
                VideoWork(DownscaleTo: new PictureSize(360, 180)), Options));
        Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(
                VideoWork(FrameRate: new FrameRateDecimation(60, 30, 2)), Options));
    }

    [Fact]
    public void An_sdr_cfr_source_with_a_software_encoder_passes_the_refusal_gate()
    {
        QueueDispatcher.RefuseUnsuitableSource(VideoWork(), Options);
        Assert.True(true); // reaching here is the assertion: nothing threw
    }

    [Fact]
    public void A_source_without_probed_dimensions_is_refused()
    {
        // The candidate's expected size is the promise verification holds the output to. A
        // source whose dimensions the inventory never captured gives no honest expectation,
        // and guessing one would turn the dimension gate into either a rubber stamp or a
        // false accusation.
        var work = VideoWork() with { SourcePicture = null };
        var problem = Assert.Throws<InvalidOperationException>(() =>
            QueueDispatcher.RefuseUnsuitableSource(work, Options));
        Assert.Contains("dimensions", problem.Message, StringComparison.OrdinalIgnoreCase);
    }
}
