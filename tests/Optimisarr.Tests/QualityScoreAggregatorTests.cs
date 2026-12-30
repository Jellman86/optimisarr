using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class QualityScoreAggregatorTests
{
    [Fact]
    public void Combines_windows_with_conservative_tail_scores()
    {
        var result = QualityScoreAggregator.Combine([
            QualityResult.Ok(Scores(mean: 94, harmonic: 93, minimum: 50, fifth: 88, frames: 100)),
            QualityResult.Ok(Scores(mean: 90, harmonic: 88, minimum: 42, fifth: 75, frames: 200)),
            QualityResult.Ok(Scores(mean: 92, harmonic: 91, minimum: 47, fifth: 82, frames: 100))
        ], "Three 40-second samples (early, middle and late)");

        Assert.True(result.Measured);
        Assert.Equal(91.5, result.Scores!.VmafMean);
        Assert.Equal(42, result.Scores.VmafMin);
        Assert.Equal(75, result.Scores.VmafFifthPercentile);
        Assert.Equal(400, result.Scores.FrameCount);
        Assert.Equal(
            "SDR; Three 40-second samples (early, middle and late)",
            result.Scores.Preprocessing);
    }

    [Fact]
    public void Propagates_a_failed_window()
    {
        var result = QualityScoreAggregator.Combine([
            QualityResult.Ok(Scores(94, 93, 50, 88, 100)),
            QualityResult.Failed("middle sample failed")
        ], "samples");

        Assert.False(result.Measured);
        Assert.Equal("middle sample failed", result.Error);
    }

    [Fact]
    public void Preserves_preprocessing_description_when_windows_mix_exact_seek_and_sequential_fallback()
    {
        var exactSeek = Scores(95, 94, 80, 90, 959) with
        {
            Preprocessing = "SDR · 23.976 fps, frames paired by number, exact-timestamp seek"
        };
        var sequential = Scores(93, 92, 78, 88, 959) with
        {
            Preprocessing = "SDR · 23.976 fps, frames paired by number, sequential decode"
        };

        var result = QualityScoreAggregator.Combine(
            [QualityResult.Ok(exactSeek), QualityResult.Ok(exactSeek), QualityResult.Ok(sequential)],
            "Three 40-second samples (early, middle and late)");

        Assert.True(result.Measured);
        Assert.Equal(
            "SDR · 23.976 fps, frames paired by number, exact-timestamp seek with sequential fallback; Three 40-second samples (early, middle and late)",
            result.Scores!.Preprocessing);
    }

    [Fact]
    public void Preserves_preprocessing_description_when_hardware_exact_seek_falls_back_to_software_sequential()
    {
        var hardwareSeek = Scores(95, 94, 80, 90, 959) with
        {
            Preprocessing = "SDR · QSV decode + CPU VMAF · 23.976 fps, frames paired by number, exact-timestamp seek"
        };
        var softwareSequential = Scores(93, 92, 78, 88, 959) with
        {
            Preprocessing = "SDR · 23.976 fps, frames paired by number, sequential decode"
        };

        var result = QualityScoreAggregator.Combine(
            [QualityResult.Ok(hardwareSeek), QualityResult.Ok(hardwareSeek), QualityResult.Ok(softwareSequential)],
            "Three 40-second samples (early, middle and late)");

        Assert.True(result.Measured);
        Assert.Equal(
            "SDR · QSV decode + CPU VMAF · 23.976 fps, frames paired by number, exact-timestamp seek with software sequential fallback; Three 40-second samples (early, middle and late)",
            result.Scores!.Preprocessing);
    }

    private static QualityScores Scores(double mean, double harmonic, double minimum, double fifth, int frames) =>
        new(mean, harmonic, minimum, null, null, "vmaf_v0.6.1", "SDR", fifth, frames);
}
