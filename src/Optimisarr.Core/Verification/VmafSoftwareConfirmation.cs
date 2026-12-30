namespace Optimisarr.Core.Verification;

/// <summary>
/// Requires an authoritative sequential software confirmation before a hardware-decoded or
/// exact-seek VMAF failure can be used to reject an output. Independent seeks into differently
/// encoded GOP layouts or H.264 intra-refresh streams can expose degraded startup pictures;
/// sequential software decoding from frame 0 is always the authoritative fallback (#671).
/// </summary>
public static class VmafSoftwareConfirmation
{
    public static QualityMeasurementContext SoftwareContext(QualityMeasurementContext context) =>
        context with { Acceleration = VmafAcceleration.None, ExactWindowSeek = null };

    public static async Task<QualityResult> ConfirmAsync(
        QualityResult result,
        VerificationPolicy policy,
        Func<Task<QualityResult>> measureInSoftware) =>
        IsRequired(result, policy)
            ? await measureInSoftware()
            : result;

    public static bool IsRequired(QualityResult result, VerificationPolicy policy) =>
        (result.Acceleration != VmafAcceleration.None || result.UsedExactWindowSeek)
        && result is { Measured: true, Scores: { } scores }
        && !MeetsGate(scores, policy);

    public static bool MeetsGate(QualityScores scores, VerificationPolicy policy) =>
        scores.VmafHarmonicMean is { } harmonic
        && scores.VmafMin is { } minimum
        && harmonic >= policy.MinimumVmafHarmonicMean
        && (scores.VmafFifthPercentile ?? minimum) >= policy.MinimumVmafMin
        && minimum >= policy.MinimumVmafCatastrophicMin;
}
