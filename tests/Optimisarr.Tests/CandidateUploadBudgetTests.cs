using Optimisarr.Core.Domain;
using Optimisarr.Core.Workers;

namespace Optimisarr.Tests;

public sealed class CandidateUploadBudgetTests
{
    private const long KiB = 1024;
    private const long MiB = 1024 * KiB;
    private const long GiB = 1024 * MiB;

    [Fact]
    public void Size_saving_video_reencode_bounds_to_size_gate_plus_clamped_headroom()
    {
        var small = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 4096,
            FrozenMaxCandidateBytes: 4095,
            RequireSizeReduction: true));

        Assert.NotNull(small);
        Assert.Equal(CandidateUploadBudgetMode.SizeSaving, small.Mode);
        Assert.Equal(4095 + CandidateUploadBudget.MinSizeSavingHeadroomBytes, small.MaxBytes);

        var medium = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 2L * GiB,
            FrozenMaxCandidateBytes: 2L * GiB - 1,
            RequireSizeReduction: true));

        Assert.NotNull(medium);
        Assert.Equal(CandidateUploadBudgetMode.SizeSaving, medium.Mode);
        Assert.Equal(2L * GiB - 1 + (2L * GiB) / 100, medium.MaxBytes);

        var large = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 100L * GiB,
            FrozenMaxCandidateBytes: 100L * GiB - 1,
            RequireSizeReduction: true));

        Assert.NotNull(large);
        Assert.Equal(CandidateUploadBudgetMode.SizeSaving, large.Mode);
        Assert.Equal(100L * GiB - 1 + CandidateUploadBudget.MaxSizeSavingHeadroomBytes, large.MaxBytes);
        Assert.True(large.MaxBytes < CandidateUploadBudget.AbsoluteCeilingBytes);
    }

    [Fact]
    public void Size_saving_respects_configured_minimum_saving_target_even_without_frozen_max()
    {
        var sourceBytes = 10L * GiB;
        var expectedLimit = (long)Math.Floor(sourceBytes * 0.85m);

        var frozen = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: expectedLimit,
            RequireSizeReduction: true,
            MinimumSizeSavingPercent: 15));

        var derived = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: null,
            RequireSizeReduction: true,
            MinimumSizeSavingPercent: 15));

        Assert.NotNull(frozen);
        Assert.NotNull(derived);
        Assert.Equal(expectedLimit + CandidateUploadBudget.MaxSizeSavingHeadroomBytes, frozen.MaxBytes);
        Assert.Equal(frozen.MaxBytes, derived.MaxBytes);
    }

    [Fact]
    public void Size_saving_ignores_minimum_saving_percent_for_non_video_or_remux_matching_verification_gate()
    {
        var sourceBytes = 200L * MiB;

        var audio = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: null,
            RequireSizeReduction: true,
            Kind: MediaKind.Audio,
            MinimumSizeSavingPercent: 50));

        var remux = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: null,
            RequireSizeReduction: true,
            Kind: MediaKind.Video,
            IsRemux: true,
            MinimumSizeSavingPercent: 50));

        var image = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: null,
            RequireSizeReduction: true,
            Kind: MediaKind.Image,
            MinimumSizeSavingPercent: 50));

        // Even if an earlier claim froze a tight limit using MinimumSizeSavingPercent, a
        // non-video-reencode budget must never be tighter than what verification accepts (source - 1).
        var audioWithTightFrozen = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: sourceBytes / 2,
            RequireSizeReduction: true,
            Kind: MediaKind.Audio,
            MinimumSizeSavingPercent: 50));

        var imageWithTightFrozen = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            FrozenMaxCandidateBytes: sourceBytes / 2,
            RequireSizeReduction: true,
            Kind: MediaKind.Image,
            MinimumSizeSavingPercent: 50));

        var expected = sourceBytes - 1 + CandidateUploadBudget.MinSizeSavingHeadroomBytes;
        Assert.Equal(expected, audio!.MaxBytes);
        Assert.Equal(expected, remux!.MaxBytes);
        Assert.Equal(expected, image!.MaxBytes);
        Assert.Equal(expected, audioWithTightFrozen!.MaxBytes);
        Assert.Equal(expected, imageWithTightFrozen!.MaxBytes);
        Assert.True(expected < CandidateUploadBudget.AbsoluteCeilingBytes);
    }

    [Fact]
    public void Size_gate_off_video_permits_high_expansion_compatibility_encodes_bounded_by_duration_and_resolution()
    {
        // Reproduces Opus Blocking #2: a 60s 1080p AV1 film-grain source (~30 MiB) re-encoded to
        // x264 at CRF 20 (~7.8x = 234 MiB) or CRF 16 (~24x = 720 MiB) must comfortably fit while
        // still rejecting multi-hundred-gigabyte runaway uploads.
        var av1SourceBytes = 30L * MiB;
        var budget = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: av1SourceBytes,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 60,
            Width: 1920,
            Height: 1080));

        Assert.NotNull(budget);
        Assert.Equal(CandidateUploadBudgetMode.Unconstrained, budget.Mode);
        Assert.Equal(
            av1SourceBytes + 60L * CandidateUploadBudget.Video1080pCeilingBytesPerSecond + CandidateUploadBudget.ExpandingHeadroomBytes,
            budget.MaxBytes);
        Assert.True(budget.MaxBytes > av1SourceBytes * 24);
        Assert.True(budget.MaxBytes < 4L * GiB);
    }

    [Fact]
    public void Size_gate_off_video_factors_frame_rate_for_high_bitrate_1080p60_and_1080p24_clips()
    {
        // 10s 1080p60 CRF 10 synthetic master (~25.3 MiB/s -> ~253 MiB): frame rate scales 60/30 = 2x
        // over the 50 MiB/s 1080p30 baseline -> 100 MiB/s, giving ~4x headroom.
        var clip1080p60 = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 10L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10,
            Width: 1920,
            Height: 1080,
            FrameRate: 60));

        Assert.NotNull(clip1080p60);
        Assert.Equal(
            10L * MiB + 10L * (2 * CandidateUploadBudget.Video1080pCeilingBytesPerSecond) + CandidateUploadBudget.ExpandingHeadroomBytes,
            clip1080p60.MaxBytes);
        Assert.True(clip1080p60.MaxBytes > 253L * MiB * 3);

        // Even when FrameRate is unknown on a 1080p60 CRF 10 clip, the 50 MiB/s 1080p baseline fits comfortably.
        var unknownFps1080p60 = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 10L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10,
            Width: 1920,
            Height: 1080));
        Assert.True(unknownFps1080p60!.MaxBytes > 253L * MiB * 2);

        // 10s 1080p24 CRF 0 synthetic master (~28.2 MiB/s -> ~282 MiB): max(24/30, 1) = 1.0 -> 50 MiB/s.
        var clip1080p24Crf0 = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 10L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10,
            Width: 1920,
            Height: 1080,
            FrameRate: 24));

        Assert.NotNull(clip1080p24Crf0);
        Assert.Equal(
            10L * MiB + 10L * CandidateUploadBudget.Video1080pCeilingBytesPerSecond + CandidateUploadBudget.ExpandingHeadroomBytes,
            clip1080p24Crf0.MaxBytes);
        Assert.True(clip1080p24Crf0.MaxBytes > 282L * MiB * 1.9);

        // 4K60 scales linearly by pixel ratio (4x) and frame rate (2x) -> 400 MiB/s (<= 500 MiB/s cap);
        // 8K60 clamps to MaxVideoCeilingBytesPerSecond (500 MiB/s).
        var clip4k60 = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 20L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10,
            Width: 3840,
            Height: 2160,
            FrameRate: 60));
        Assert.Equal(
            20L * MiB + 10L * 400L * MiB + CandidateUploadBudget.ExpandingHeadroomBytes,
            clip4k60!.MaxBytes);

        var clip8k60 = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 20L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10,
            Width: 7680,
            Height: 4320,
            FrameRate: 60));
        Assert.Equal(
            20L * MiB + 10L * CandidateUploadBudget.MaxVideoCeilingBytesPerSecond + CandidateUploadBudget.ExpandingHeadroomBytes,
            clip8k60!.MaxBytes);
    }

    [Fact]
    public void Size_gate_off_falls_back_to_absolute_ceiling_when_duration_or_image_dimensions_are_unknown()
    {
        var unknownVideo = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 50L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video));

        var unknownAudio = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 10L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Audio));

        var unknownImage = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 1L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Image));

        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, unknownVideo!.MaxBytes);
        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, unknownAudio!.MaxBytes);
        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, unknownImage!.MaxBytes);
    }

    [Fact]
    public void Size_gate_off_audio_and_still_images_bound_cleanly_when_metadata_is_known()
    {
        var audio = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 20L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Audio,
            DurationSeconds: 180));

        Assert.NotNull(audio);
        Assert.Equal(CandidateUploadBudgetMode.Unconstrained, audio.Mode);
        Assert.Equal(
            20L * MiB + 180L * CandidateUploadBudget.AudioCeilingBytesPerSecond + CandidateUploadBudget.ExpandingHeadroomBytes,
            audio.MaxBytes);

        var smallImage = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 512 * KiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Image,
            Width: 1920,
            Height: 1080));

        Assert.NotNull(smallImage);
        Assert.Equal(CandidateUploadBudget.ExpandingImageFloorBytes, smallImage.MaxBytes);

        var large26MpImage = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 5L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Image,
            Width: 6240,
            Height: 4160));

        Assert.NotNull(large26MpImage);
        Assert.Equal(6240L * 4160 * 16 + CandidateUploadBudget.ExpandingHeadroomBytes, large26MpImage.MaxBytes);
    }

    [Fact]
    public void Disposable_jobs_use_unconstrained_mode_with_duration_bounds()
    {
        var preview = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 5L * MiB,
            RequireSizeReduction: true,
            IsDisposable: true,
            Kind: MediaKind.Video,
            DurationSeconds: 20,
            Width: 1920,
            Height: 1080));

        Assert.NotNull(preview);
        Assert.Equal(CandidateUploadBudgetMode.Unconstrained, preview.Mode);
        Assert.Equal(
            5L * MiB + 20L * CandidateUploadBudget.Video1080pCeilingBytesPerSecond + CandidateUploadBudget.ExpandingHeadroomBytes,
            preview.MaxBytes);
    }

    [Fact]
    public void Huge_sources_and_long_4k_videos_clamp_to_absolute_ceiling_without_overflow()
    {
        var long4k = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 100L * GiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 10_000,
            Width: 3840,
            Height: 2160));

        var overflowSource = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: long.MaxValue,
            RequireSizeReduction: false,
            Kind: MediaKind.Video,
            DurationSeconds: 60,
            Width: 1920,
            Height: 1080));

        var hugeSizeSaving = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: long.MaxValue,
            FrozenMaxCandidateBytes: long.MaxValue - 1,
            RequireSizeReduction: true));

        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, long4k!.MaxBytes);
        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, overflowSource!.MaxBytes);
        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, hugeSizeSaving!.MaxBytes);
    }

    [Fact]
    public void Zero_missing_or_negative_sizes_fail_closed_unless_a_valid_frozen_limit_exists()
    {
        Assert.Null(CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes: 0, RequireSizeReduction: true)));
        Assert.Null(CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes: 0, RequireSizeReduction: false)));
        Assert.Null(CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes: -1, RequireSizeReduction: true)));
        Assert.Null(CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes: 1024, FrozenMaxCandidateBytes: -1, RequireSizeReduction: true)));
        Assert.Null(CandidateUploadBudget.Compute(new CandidateUploadContract(SourceBytes: 0, FrozenMaxCandidateBytes: 0, RequireSizeReduction: true)));

        // A 1-byte source legitimately has a frozen max candidate size of 0 bytes (source - 1).
        var oneByteSource = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 1, FrozenMaxCandidateBytes: 0, RequireSizeReduction: true));
        Assert.NotNull(oneByteSource);
        Assert.Equal(CandidateUploadBudget.MinSizeSavingHeadroomBytes, oneByteSource.MaxBytes);

        // Missing source size with a positive server-frozen limit still produces a tight bounded budget.
        var frozenOnly = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 0, FrozenMaxCandidateBytes: 5L * MiB, RequireSizeReduction: true));
        Assert.NotNull(frozenOnly);
        Assert.Equal(5L * MiB + CandidateUploadBudget.MinSizeSavingHeadroomBytes, frozenOnly.MaxBytes);
    }

    [Fact]
    public void CanAppend_rejects_negative_overflowing_and_over_budget_writes()
    {
        Assert.True(CandidateUploadBudget.CanAppend(0, 100, 100));
        Assert.True(CandidateUploadBudget.CanAppend(100, 0, 100));
        Assert.False(CandidateUploadBudget.CanAppend(100, 1, 100));
        Assert.False(CandidateUploadBudget.CanAppend(long.MaxValue, 1, long.MaxValue));
        Assert.False(CandidateUploadBudget.CanAppend(10, long.MaxValue, long.MaxValue));
        Assert.False(CandidateUploadBudget.CanAppend(-1, 10, 100));
        Assert.False(CandidateUploadBudget.CanAppend(10, -1, 100));
        Assert.False(CandidateUploadBudget.CanAppend(10, 10, -1));
    }

    [Fact]
    public void Free_space_reserve_check_protects_reserve_and_credits_reclaimable_partial_without_overflow()
    {
        var reserve = 10L * GiB;

        var ok = CandidateUploadBudget.CheckFreeSpace(reserve + MiB, reserve, MiB);
        Assert.True(ok.Allowed);
        Assert.Null(ok.Reason);

        var dipsBelow = CandidateUploadBudget.CheckFreeSpace(reserve + MiB - 1, reserve, MiB);
        Assert.False(dipsBelow.Allowed);
        Assert.NotNull(dipsBelow.Reason);

        // Single-shot retry replacing its own unsealed 500 MiB partial succeeds even when
        // current free space sits 200 MiB below reserve before deletion.
        var credited = CandidateUploadBudget.CheckFreeSpace(
            reserve - 200L * MiB,
            reserve,
            incomingBytes: 100L * MiB,
            reclaimableBytes: 500L * MiB);
        Assert.True(credited.Allowed);

        var creditedStillTooTight = CandidateUploadBudget.CheckFreeSpace(
            reserve - 200L * MiB,
            reserve,
            incomingBytes: 400L * MiB,
            reclaimableBytes: 500L * MiB);
        Assert.False(creditedStillTooTight.Allowed);

        var alreadyBelow = CandidateUploadBudget.CheckFreeSpace(reserve - 1, reserve, 0);
        Assert.False(alreadyBelow.Allowed);

        var zeroReserveStillNeedsIncoming = CandidateUploadBudget.CheckFreeSpace(500, 0, 1000);
        Assert.False(zeroReserveStillNeedsIncoming.Allowed);

        var extremeReserveNoOverflow = CandidateUploadBudget.CheckFreeSpace(100L * GiB, long.MaxValue, MiB);
        Assert.False(extremeReserveNoOverflow.Allowed);

        var extremeReclaimNoOverflow = CandidateUploadBudget.CheckFreeSpace(long.MaxValue - 10, reserve, MiB, reclaimableBytes: 1000);
        Assert.True(extremeReclaimNoOverflow.Allowed);

        var unknownFreeSpace = CandidateUploadBudget.CheckFreeSpace(null, reserve, MiB);
        Assert.True(unknownFreeSpace.Allowed);
    }

    [Fact]
    public void Idle_read_timeout_resolves_to_bounded_range()
    {
        Assert.Equal(CandidateUploadBudget.DefaultIdleReadTimeout, CandidateUploadBudget.ResolveIdleReadTimeout(null));
        Assert.Equal(CandidateUploadBudget.DefaultIdleReadTimeout, CandidateUploadBudget.ResolveIdleReadTimeout(TimeSpan.Zero));
        Assert.Equal(CandidateUploadBudget.DefaultIdleReadTimeout, CandidateUploadBudget.ResolveIdleReadTimeout(TimeSpan.FromSeconds(-5)));
        Assert.Equal(CandidateUploadBudget.MinIdleReadTimeout, CandidateUploadBudget.ResolveIdleReadTimeout(TimeSpan.FromMilliseconds(10)));
        Assert.Equal(CandidateUploadBudget.MaxIdleReadTimeout, CandidateUploadBudget.ResolveIdleReadTimeout(TimeSpan.FromHours(1)));
        Assert.Equal(TimeSpan.FromSeconds(30), CandidateUploadBudget.ResolveIdleReadTimeout(TimeSpan.FromSeconds(30)));
    }
}
