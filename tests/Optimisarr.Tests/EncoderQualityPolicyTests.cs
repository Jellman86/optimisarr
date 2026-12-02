using Optimisarr.Core.Queue;

namespace Optimisarr.Tests;

public sealed class EncoderQualityPolicyTests
{
    [Theory]
    [InlineData("libx265", 24, 24, "CRF")]
    [InlineData("hevc_qsv", 24, 20, "ICQ")]
    [InlineData("hevc_nvenc", 24, 20, "CQ")]
    [InlineData("hevc_vaapi", 24, 20, "QP")]
    // av1_vaapi has no QP; the command builder turns this number into its 0-255 quantiser index.
    [InlineData("av1_vaapi", 24, 20, "AV1-Q")]
    [InlineData("hevc_amf", 24, 20, "CQP")]
    // VideoToolbox stays on the CRF scale here; the command builder owns the translation to the
    // encoder's own 1–100 control, the same division of labour as -cq and -global_quality.
    [InlineData("hevc_videotoolbox", 24, 20, "VT-Q")]
    public void Hardware_encoders_receive_conservative_quality_headroom(
        string encoder, int requested, int expected, string mode)
    {
        var quality = EncoderQualityPolicy.Resolve(encoder, requested, retryCount: 0);

        Assert.Equal(requested, quality.Requested);
        Assert.Equal(expected, quality.Effective);
        Assert.Equal(mode, quality.Mode);
    }

    [Fact]
    public void A_quality_retry_raises_quality_without_leaving_the_valid_range()
    {
        Assert.Equal(17, EncoderQualityPolicy.Resolve("hevc_qsv", 24, retryCount: 1).Effective);
        Assert.Equal(0, EncoderQualityPolicy.Resolve("hevc_qsv", 2, retryCount: 4).Effective);
    }

    [Fact]
    public void Adaptive_retry_stays_anchored_to_the_selected_effective_value()
    {
        var quality = EncoderQualityPolicy.ResolveAdaptive(
            "hevc_qsv",
            requested: 24,
            selectedEffective: 27,
            retryCount: 1);

        Assert.Equal(24, quality.Effective);
        Assert.Equal("ICQ", quality.Mode);
        Assert.Equal(1, quality.RetryCount);
    }
}
