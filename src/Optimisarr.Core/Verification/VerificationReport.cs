namespace Optimisarr.Core.Verification;

public enum CheckOutcome
{
    Passed = 0,
    Failed = 1
}

/// <summary>One verification gate and why it passed or failed, for display.</summary>
public sealed record VerificationCheck(string Name, CheckOutcome Outcome, string Detail);

/// <summary>The encoder and VMAF inputs behind a report, retained for diagnosis and recovery.</summary>
public sealed record VerificationContext(
    string? VideoEncoder,
    int? RequestedVideoQuality,
    int? EffectiveVideoQuality,
    string? VideoQualityMode,
    int QualityRetryCount,
    string? VmafSampling,
    double MinimumVmafHarmonicMean,
    double MinimumVmafFifthPercentile,
    double MinimumVmafCatastrophicMin,
    // Set when this report judges a second encode made with software decode after the first,
    // hardware-decoded one failed with the signature of decoder corruption. Null otherwise.
    string? DecodeRetry = null,
    // Who ran the full verification: "Worker" only when a sidecar supplied the complete evidence.
    // "Server" can still use a worker's VMAF scores, which VmafEvidence.MeasurementLocation records.
    // Attribution only: it says where numbers came from, not that they are true.
    string VerificationLocation = "Server");

/// <summary>
/// Structured VMAF evidence retained independently of the pass/fail checks. Measure-only callers
/// such as the blind quality lab can report objective scores without letting them decide whether a
/// personally acceptable sample is playable.
/// </summary>
/// <param name="MeasurementLocation">"Server" or "Worker", whichever produced these scores or failed
/// to. Null when VMAF was skipped, and on reports saved before this was recorded.</param>
public sealed record VmafEvidence(
    bool Measured,
    string? Error,
    QualityScores? Scores,
    string? MeasurementLocation = null);

/// <summary>The probed colour tags on both files and the assignment's expected output domain.</summary>
public sealed record ColourTags(string? Primaries, string? Transfer, string? Matrix, string? Range);

public sealed record ColourEvidence(
    ColourTags Source,
    ColourTags Expected,
    ColourTags Output,
    bool ToneMapped);

/// <summary>
/// The result of evaluating every verification gate against a converted output.
/// A report passes only when every check passes; a single failure blocks the job
/// from ever moving past <c>ReadyToReplace</c>.
/// </summary>
public sealed record VerificationReport(
    IReadOnlyList<VerificationCheck> Checks,
    VerificationContext? Context = null,
    VmafEvidence? Vmaf = null,
    ColourEvidence? Colour = null,
    VmafShadowEvidence? ShadowVmaf = null,
    AudioQualityReport? AudioQuality = null,
    SoundtrackQualityReport? SoundtrackQuality = null,
    ImagePerceptualReport? ImagePerceptualQuality = null,
    Optimisarr.Core.Queue.PerceptualSearchSummary? PerceptualSearch = null,
    Optimisarr.Core.Queue.SoundtrackSearchSummary? SoundtrackSearch = null)
{
    public bool HasValidStructure() => Checks is { Count: > 0 }
        && Checks.All(check => check is not null && !string.IsNullOrWhiteSpace(check.Name)
            && check.Detail is not null && Enum.IsDefined(check.Outcome));

    public bool Passed => Checks.All(check => check.Outcome == CheckOutcome.Passed);
}
