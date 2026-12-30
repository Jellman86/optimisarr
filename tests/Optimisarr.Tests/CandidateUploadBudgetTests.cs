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

        var expected = sourceBytes - 1 + CandidateUploadBudget.MinSizeSavingHeadroomBytes;
        Assert.Equal(expected, audio!.MaxBytes);
        Assert.Equal(expected, remux!.MaxBytes);
    }

    [Fact]
    public void Size_gate_off_and_disposable_jobs_permit_bounded_expansion()
    {
        var sourceBytes = 5L * GiB;

        var unconstrained = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            RequireSizeReduction: false));

        var disposable = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            RequireSizeReduction: true,
            IsDisposable: true));

        Assert.NotNull(unconstrained);
        Assert.NotNull(disposable);
        Assert.Equal(CandidateUploadBudgetMode.Expanding, unconstrained.Mode);
        Assert.Equal(CandidateUploadBudgetMode.Expanding, disposable.Mode);
        Assert.Equal(sourceBytes * 4 + CandidateUploadBudget.ExpandingHeadroomBytes, unconstrained.MaxBytes);
        Assert.Equal(unconstrained.MaxBytes, disposable.MaxBytes);
    }

    [Fact]
    public void Expanding_still_image_outputs_retain_the_native_image_floor()
    {
        var image = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 512 * KiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Image));

        Assert.NotNull(image);
        Assert.Equal(CandidateUploadBudgetMode.Expanding, image.Mode);
        Assert.Equal(CandidateUploadBudget.ExpandingImageFloorBytes, image.MaxBytes);
    }

    [Fact]
    public void Remux_and_lossless_outputs_without_size_gate_use_explicit_finite_ceilings()
    {
        var sourceBytes = 40L * GiB;

        var remux = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            RequireSizeReduction: false,
            IsRemux: true));

        var losslessAudio = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 50L * MiB,
            RequireSizeReduction: false,
            Kind: MediaKind.Audio,
            IsLosslessOutput: true));

        Assert.NotNull(remux);
        Assert.Equal(CandidateUploadBudgetMode.Remux, remux.Mode);
        Assert.Equal(sourceBytes * 2 + CandidateUploadBudget.ExpandingHeadroomBytes, remux.MaxBytes);

        Assert.NotNull(losslessAudio);
        Assert.Equal(CandidateUploadBudgetMode.Lossless, losslessAudio.Mode);
        Assert.Equal(50L * MiB * 8 + CandidateUploadBudget.ExpandingHeadroomBytes, losslessAudio.MaxBytes);
    }

    [Theory]
    [InlineData(2, 4)]
    [InlineData(3, 9)]
    [InlineData(4, 16)]
    [InlineData(null, 4)]
    [InlineData(1, 4)]
    [InlineData(8, 16)]
    public void Super_resolution_upscales_scale_budget_quadratically_up_to_the_absolute_ceiling(
        int? requestedScale, long expectedMultiplier)
    {
        var sourceBytes = 2L * GiB;

        var budget = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: sourceBytes,
            RequireSizeReduction: true,
            IsSuperResolution: true,
            SuperResolutionScale: requestedScale));

        Assert.NotNull(budget);
        Assert.Equal(CandidateUploadBudgetMode.SuperResolution, budget.Mode);
        Assert.Equal(sourceBytes * expectedMultiplier + CandidateUploadBudget.ExpandingHeadroomBytes, budget.MaxBytes);
    }

    [Fact]
    public void Huge_sources_and_extreme_expansions_clamp_to_absolute_ceiling_without_overflow()
    {
        var hugeUpscale = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: 100L * GiB,
            RequireSizeReduction: false,
            IsSuperResolution: true,
            SuperResolutionScale: 4));

        var overflowSource = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: long.MaxValue,
            RequireSizeReduction: false,
            IsLosslessOutput: true));

        var hugeSizeSaving = CandidateUploadBudget.Compute(new CandidateUploadContract(
            SourceBytes: long.MaxValue,
            FrozenMaxCandidateBytes: long.MaxValue - 1,
            RequireSizeReduction: true));

        Assert.Equal(CandidateUploadBudget.AbsoluteCeilingBytes, hugeUpscale!.MaxBytes);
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
    public void Free_space_reserve_check_protects_reserve_without_overflow()
    {
        var reserve = 10L * GiB;

        var ok = CandidateUploadBudget.CheckFreeSpace(reserve + MiB, reserve, MiB);
        Assert.True(ok.Allowed);
        Assert.Null(ok.Reason);

        var dipsBelow = CandidateUploadBudget.CheckFreeSpace(reserve + MiB - 1, reserve, MiB);
        Assert.False(dipsBelow.Allowed);
        Assert.NotNull(dipsBelow.Reason);

        var alreadyBelow = CandidateUploadBudget.CheckFreeSpace(reserve - 1, reserve, 0);
        Assert.False(alreadyBelow.Allowed);

        var zeroReserveStillNeedsIncoming = CandidateUploadBudget.CheckFreeSpace(500, 0, 1000);
        Assert.False(zeroReserveStillNeedsIncoming.Allowed);

        var extremeReserveNoOverflow = CandidateUploadBudget.CheckFreeSpace(100L * GiB, long.MaxValue, MiB);
        Assert.False(extremeReserveNoOverflow.Allowed);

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
