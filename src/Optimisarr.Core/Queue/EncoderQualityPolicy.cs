namespace Optimisarr.Core.Queue;

/// <summary>The operator-facing quality and the encoder-specific value actually passed to FFmpeg.</summary>
public sealed record EncoderQuality(int Requested, int Effective, string Mode, int RetryCount);

/// <summary>
/// Maps Optimisarr's software-oriented quality number onto each encoder family's own control.
/// FFmpeg and oneVPL document these as different codec-specific modes, so equal numbers must not be
/// presented as equivalent. Hardware encoders receive conservative headroom; a VMAF quality retry
/// moves one further step toward quality without changing the library's saved preference.
/// </summary>
public static class EncoderQualityPolicy
{
    public const int HardwareHeadroom = 4;
    private const int RetryStep = 3;

    public static EncoderQuality Resolve(string? encoder, int requested, int retryCount)
    {
        var boundedRequested = Math.Clamp(requested, 0, 51);
        var boundedRetry = Math.Max(0, retryCount);
        var (mode, headroom) = Family(encoder) switch
        {
            "qsv" => ("ICQ", HardwareHeadroom),
            "nvenc" => ("CQ", HardwareHeadroom),
            // Kept on the CRF scale; FfmpegCommandBuilder translates it onto AV1's 0-255 index.
            "av1_vaapi" => ("AV1-Q", HardwareHeadroom),
            "vaapi" => ("QP", HardwareHeadroom),
            "amf" => ("CQP", HardwareHeadroom),
            // Kept on the CRF scale; FfmpegCommandBuilder translates it onto Apple's 1–100 control.
            "videotoolbox" => ("VT-Q", HardwareHeadroom),
            _ => ("CRF", 0)
        };
        var effective = Math.Max(0, boundedRequested - headroom - (boundedRetry * RetryStep));
        return new EncoderQuality(boundedRequested, effective, mode, boundedRetry);
    }

    /// <summary>
    /// Rehydrates a persisted per-title effective value and applies the same one-step recovery
    /// direction as a fixed-quality retry, for each quality retry since the value was selected. A
    /// value selected during the current retry was proved by its own samples and is used as it is.
    /// This prevents a retry from discarding (or accidentally lowering) the selected quality.
    /// </summary>
    /// <param name="selectedAtRetry">The job's quality retry count when the value was selected.</param>
    public static EncoderQuality ResolveAdaptive(
        string? encoder,
        int requested,
        int selectedEffective,
        int retryCount,
        int selectedAtRetry = 0)
    {
        var baseline = Resolve(encoder, requested, retryCount: 0);
        var boundedRetry = Math.Max(0, retryCount);
        var stepsSinceSelection = Math.Max(0, boundedRetry - Math.Max(0, selectedAtRetry));
        return baseline with
        {
            Effective = Math.Max(0, Math.Clamp(selectedEffective, 0, 51) - (stepsSinceSelection * RetryStep)),
            RetryCount = boundedRetry
        };
    }

    private static string Family(string? encoder)
    {
        if (string.IsNullOrWhiteSpace(encoder))
        {
            return "cpu";
        }

        return encoder.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase) ? "qsv"
            : encoder.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase) ? "nvenc"
            : string.Equals(encoder, "av1_vaapi", StringComparison.OrdinalIgnoreCase) ? "av1_vaapi"
            : encoder.EndsWith("_vaapi", StringComparison.OrdinalIgnoreCase) ? "vaapi"
            : encoder.EndsWith("_amf", StringComparison.OrdinalIgnoreCase) ? "amf"
            : encoder.EndsWith("_videotoolbox", StringComparison.OrdinalIgnoreCase) ? "videotoolbox"
            : "cpu";
    }
}
