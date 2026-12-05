using Optimisarr.Core.Verification;

namespace Optimisarr.Core.Queue;

/// <summary>
/// Decides whether a failed hardware-decode transcode is worth retrying with software
/// decode. Hardware decoders are codec/profile-specific: a source the GPU cannot decode
/// fails fast at initialisation, where the universal software decoder would succeed.
/// Matching is pure string inspection over ffmpeg's stderr tail so it can be unit tested,
/// and deliberately scoped to decode/hwaccel setup failures so an unrelated late failure
/// (e.g. the disk filling mid-encode) is not retried needlessly.
/// </summary>
public static class HardwareDecodeFallback
{
    private static readonly string[] Signatures =
    [
        "hwaccel",
        "failed setup for format",
        "impossible to convert between the formats",
        "error while opening decoder",
        "no decoder surfaces left",
        "fixed pool of hardware frames",
        "device creation failed",
        "no device available for decoder",
        "device setup failed for decoder",
        "decoder not found",
        "no usable decoder",
        "init_hw_device",
        "cuvidcreatedecoder",
    ];

    /// <summary>
    /// True when <paramref name="ffmpegStderr"/> looks like a hardware decode/hwaccel setup
    /// failure that a software-decode retry could recover from.
    /// </summary>
    public const string DecodeHealthCheckName = "Decode health";
    private const string VmafCheckName = "Perceptual quality (VMAF)";
    public const string SourceVideoTimelineCheckName = VerificationEvaluator.SourceVideoTimelineCheckName;

    /// <summary>
    /// A candidate-only retry cannot repair a gate measured on the unchanged original. Keep this
    /// decision separate from the corruption signature so the operator can see which source check
    /// prevented an otherwise plausible software-decode retry.
    /// </summary>
    public static string? SourceFailureBlockingRetry(VerificationReport report) =>
        report.Checks.FirstOrDefault(check => check.Outcome == CheckOutcome.Failed
            && check.Name == SourceVideoTimelineCheckName)?.Name;

    /// <summary>
    /// The context note carried by the second verification, so the report says why the encode
    /// was repeated rather than leaving two encodes and one result to be reconciled by hand.
    /// </summary>
    public const string SoftwareDecodeRetryReason =
        "Re-encoded with software decode: the hardware-decoded output failed verification with the "
        + "signature of decoder corruption (frames scoring near zero, or decode errors), which the "
        + "encoder cannot fix at any quality.";

    /// <summary>
    /// Context note when a remote worker's GPU refused to decode the source (for example NVDEC
    /// rejecting a 720x576 H.264 stream with cuvidCreateDecoder invalid argument) and the server
    /// replans the next attempt with software decode.
    /// </summary>
    public const string WorkerHardwareDecodeRetryReason =
        "Re-encoded with software decode: the worker's GPU could not decode this source.";

    /// <summary>
    /// True when a hardware-decoded output failed verification in the way a corrupt decode fails,
    /// not the way a merely weak encode fails: the output has decode errors, or single frames score
    /// below the catastrophic floor. Intel QSV was observed to decode certain H.264 streams into
    /// broken frames on two different hosts while software decode of the same stream was clean; a
    /// higher-quality retry of a corrupt decode only wastes a second encode, so this is asked first.
    /// A weak encode whose worst frame is still above the floor keeps the higher-quality retry.
    /// </summary>
    public static bool ShouldRetryAfterVerification(VerificationReport report, double catastrophicFloor)
    {
        if (report.Passed || SourceFailureBlockingRetry(report) is not null)
        {
            return false;
        }

        var failed = report.Checks
            .Where(check => check.Outcome == CheckOutcome.Failed)
            .Select(check => check.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (failed.Contains(DecodeHealthCheckName))
        {
            return true;
        }

        return failed.Contains(VmafCheckName)
            && report.Vmaf is { Measured: true, Scores.VmafMin: { } lowestFrame }
            && lowestFrame < catastrophicFloor;
    }

    public static bool ShouldRetryInSoftware(string? ffmpegStderr, IReadOnlyList<string>? encodeArguments = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegStderr))
        {
            return false;
        }

        foreach (var signature in Signatures)
        {
            if (ffmpegStderr.Contains(signature, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var usedXerror = encodeArguments is null
            || encodeArguments.Contains("-xerror", StringComparer.Ordinal);
        return usedXerror && IsCopiedAudioTimestampAbort(ffmpegStderr);
    }

    // QSV/VA-API hardware decode passes -xerror so a GPU decode failure stops immediately.
    // That flag also turns a single backward DTS packet in a copied audio stream ([aost#.../copy])
    // into a fatal muxer abort instead of FFmpeg's normal timestamp repair. Software decode omits
    // -xerror while keeping the hardware encoder, and verification still checks the output.
    private static bool IsCopiedAudioTimestampAbort(string ffmpegStderr) =>
        ffmpegStderr.Split('\n').Any(line =>
            line.Contains("aost#", StringComparison.OrdinalIgnoreCase)
            && line.Contains("/copy", StringComparison.OrdinalIgnoreCase)
            && line.Contains("Non-monotonic DTS", StringComparison.OrdinalIgnoreCase)
            && line.Contains("Error submitting a packet to the muxer", StringComparison.OrdinalIgnoreCase));
}
