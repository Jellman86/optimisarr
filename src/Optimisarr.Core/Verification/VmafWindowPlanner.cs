using Optimisarr.Core.Queue;

namespace Optimisarr.Core.Verification;

/// <summary>A time window scored by VMAF; <see cref="Full"/> means the complete file.</summary>
public sealed record VmafWindow(int? StartSeconds, int? DurationSeconds)
{
    public static VmafWindow Full { get; } = new(null, null);
}

/// <summary>The half-open decoded frame index range [FirstFrame, EndFrame) for one sampled window.</summary>
public readonly record struct VmafFrameRange(long FirstFrame, long EndFrame)
{
    public long FrameCount => EndFrame - FirstFrame;
}

/// <summary>
/// Proven input seek positions for a sampled equal-frame VMAF window whose source and candidate
/// share exact sorted video packet presentation timestamps and known container start origins (#671).
/// Each seek targets half a frame before the window's first frame PTS adjusted by its own container
/// origin, and the filter graph trims the exact same <see cref="FrameCount"/> frames as sequential decode.
/// </summary>
public sealed record VmafExactWindowSeek(
    double DistortedSeekSeconds,
    double ReferenceSeekSeconds,
    long FrameCount);

/// <summary>
/// File-level facts required to prove that sampled equal-frame VMAF windows may seek directly to
/// each window's first picture instead of decoding from frame 0. Anything missing or uncertain keeps
/// the sequential decode-from-start path (#671).
/// </summary>
public sealed record VmafExactSeekEligibilityInput(
    string SourcePath,
    string CandidatePath,
    string? SourceContainer,
    string? CandidateContainer,
    string? SourceVideoCodec,
    string? CandidateVideoCodec,
    bool SourceIsHdr,
    bool CandidateIsHdr,
    bool HdrConvertedToSdr,
    bool SourceIsDolbyVision,
    bool CandidateIsDolbyVision,
    bool? SourceIsVariableFrameRate,
    bool? CandidateIsVariableFrameRate,
    double? SourceContainerStartSeconds,
    double? CandidateContainerStartSeconds,
    double? ReferenceFrameRate,
    double? CandidateFrameRate,
    int? SourceDecodedFrameCount,
    int? CandidateDecodedFrameCount,
    bool SourceTimestampsMeasured,
    bool CandidateTimestampsMeasured,
    int SourceNonMonotonicTimestampCount,
    int CandidateNonMonotonicTimestampCount,
    IReadOnlyList<double>? SourceSortedPresentationTimestamps,
    IReadOnlyList<double>? CandidateSortedPresentationTimestamps,
    bool ReferenceDeinterlace = false,
    NoiseReduction ReferenceDenoise = NoiseReduction.Off,
    FrameRateDecimation? ReferenceDecimation = null,
    bool SourceProbeSucceeded = true,
    bool CandidateProbeSucceeded = true);

/// <summary>Plans deterministic early, middle and late samples for long videos.</summary>
public static class VmafWindowPlanner
{
    private const int WindowSeconds = 40;
    private const int MinimumSampledDurationSeconds = 150;

    /// <summary>
    /// Computes the canonical decoded frame range [FirstFrame, EndFrame) for a sampled window.
    /// Both sequential decode-from-start and exact-timestamp seeking use this single mapping so
    /// both paths always score the exact same frame indices and count.
    /// </summary>
    public static VmafFrameRange FrameRangeForWindow(
        int startSeconds,
        int durationSeconds,
        double frameRate,
        int? frameCount,
        double? referenceDurationSeconds)
    {
        // Seconds become frame numbers at the rate the file really holds pictures when it was
        // counted, and the window is kept inside the file, ending at its last frame if need be.
        var counted = frameCount is > 0 && referenceDurationSeconds is > 0 && double.IsFinite(referenceDurationSeconds.Value);
        var indexRate = counted ? frameCount!.Value / referenceDurationSeconds!.Value : frameRate;
        var first = (long)Math.Round(startSeconds * indexRate);
        var length = (long)Math.Round(durationSeconds * indexRate);
        if (counted && first + length > frameCount!.Value)
        {
            first = Math.Max(0, frameCount.Value - length);
        }
        var end = counted ? Math.Min(first + length, frameCount!.Value) : first + length;
        return new VmafFrameRange(first, end);
    }

    public static IReadOnlyList<VmafWindow> Plan(double durationSeconds, bool enabled)
    {
        if (!enabled || durationSeconds <= MinimumSampledDurationSeconds)
        {
            return [VmafWindow.Full];
        }

        var lastStart = Math.Max(0, (int)Math.Floor(durationSeconds) - WindowSeconds);
        int Centred(double fraction) => Math.Clamp(
            (int)Math.Floor(durationSeconds * fraction) - (WindowSeconds / 2), 0, lastStart);

        return [
            new VmafWindow(Centred(0.1), WindowSeconds),
            new VmafWindow(Centred(0.5), WindowSeconds),
            new VmafWindow(Centred(0.9), WindowSeconds)
        ];
    }

    /// <summary>
    /// Plans the bounded samples used to choose an adaptive encode quality. Unlike final clip-VMAF,
    /// this never expands a short title into an unbounded full-file pass. Overlapping positions are
    /// de-duplicated, so a title shorter than one sample is measured once.
    /// </summary>
    public static IReadOnlyList<VmafWindow> PlanAdaptive(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
        {
            return [];
        }

        var duration = Math.Max(1, (int)Math.Floor(durationSeconds));
        var windowSeconds = Math.Min(WindowSeconds, duration);
        var lastStart = Math.Max(0, duration - windowSeconds);
        int Centred(double fraction) => Math.Clamp(
            (int)Math.Floor(durationSeconds * fraction) - (windowSeconds / 2), 0, lastStart);

        return new[] { Centred(0.1), Centred(0.5), Centred(0.9) }
            .Distinct()
            .Select(start => new VmafWindow(start, windowSeconds))
            .ToList();
    }
}

/// <summary>
/// A proven constant-frame-rate Matroska pair whose source and candidate have equal decoded frame
/// counts, exact identical sorted video presentation timestamps, and known container start origins.
/// Computes per-window input seeks that land on the exact same first picture as sequential decode
/// without decoding the lead-in from frame 0 (#671).
/// </summary>
public sealed class VmafExactSeekPlan
{
    // Matroska stores timestamps at 1 ms resolution by default, so true CFR intervals sit within
    // ~1 ms of 1/fps. Capping per-step deviation rejects concatenated VFR MKVs whose container
    // headers still report identical r_frame_rate and avg_frame_rate.
    private const double MaximumCfrStepJitterSeconds = 0.0025;
    private const double FrameRateAgreementTolerance = 0.001;
    // Keep the microsecond-rounded -ss target safely clear of both neighbouring frame timestamps.
    private const double SeekBoundaryMarginSeconds = 0.00001;

    private readonly IReadOnlyList<double> _sortedPresentationTimestamps;
    private readonly double _sourceContainerStartSeconds;
    private readonly double _candidateContainerStartSeconds;
    private readonly double _frameRate;
    private readonly int _decodedFrameCount;

    private VmafExactSeekPlan(
        IReadOnlyList<double> sortedPresentationTimestamps,
        double sourceContainerStartSeconds,
        double candidateContainerStartSeconds,
        double frameRate,
        int decodedFrameCount)
    {
        _sortedPresentationTimestamps = sortedPresentationTimestamps;
        _sourceContainerStartSeconds = sourceContainerStartSeconds;
        _candidateContainerStartSeconds = candidateContainerStartSeconds;
        _frameRate = frameRate;
        _decodedFrameCount = decodedFrameCount;
    }

    public static bool IsExcludedVideoCodec(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return true;
        }

        var trimmed = codec.Trim();
        return trimmed.Equals("vc1", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("vc-1", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("vc1image", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("wmv3", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("wmv3image", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMatroskaFile(string? path, string? container) =>
        !string.IsNullOrWhiteSpace(path)
        && string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase)
        && IsMatroskaContainer(container);

    public static bool IsMatroskaContainer(string? container) =>
        !string.IsNullOrWhiteSpace(container)
        && container
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(name => name.Equals("matroska", StringComparison.OrdinalIgnoreCase));

    public static VmafExactSeekPlan? TryCreate(VmafExactSeekEligibilityInput input)
    {
        if (!input.SourceProbeSucceeded || !input.CandidateProbeSucceeded)
        {
            return null;
        }

        if (!IsMatroskaFile(input.SourcePath, input.SourceContainer)
            || !IsMatroskaFile(input.CandidatePath, input.CandidateContainer))
        {
            return null;
        }

        if (input.SourceIsHdr || input.CandidateIsHdr || input.HdrConvertedToSdr
            || input.SourceIsDolbyVision || input.CandidateIsDolbyVision)
        {
            return null;
        }

        if (IsExcludedVideoCodec(input.SourceVideoCodec)
            || IsExcludedVideoCodec(input.CandidateVideoCodec))
        {
            return null;
        }

        if (input.ReferenceDeinterlace
            || input.ReferenceDenoise != NoiseReduction.Off
            || input.ReferenceDecimation is not null)
        {
            return null;
        }

        if (input.SourceIsVariableFrameRate != false || input.CandidateIsVariableFrameRate != false)
        {
            return null;
        }

        if (input.ReferenceFrameRate is not { } frameRate
            || !double.IsFinite(frameRate)
            || frameRate <= 0
            || frameRate > 1_000)
        {
            return null;
        }

        if (input.CandidateFrameRate is not { } candidateFrameRate
            || !double.IsFinite(candidateFrameRate)
            || candidateFrameRate <= 0
            || Math.Abs(candidateFrameRate - frameRate) / frameRate > FrameRateAgreementTolerance)
        {
            return null;
        }

        if (input.SourceContainerStartSeconds is not { } sourceContainerStart
            || !double.IsFinite(sourceContainerStart)
            || input.CandidateContainerStartSeconds is not { } candidateContainerStart
            || !double.IsFinite(candidateContainerStart))
        {
            return null;
        }

        if (!FramePairing.Applies(input.SourceDecodedFrameCount, input.CandidateDecodedFrameCount))
        {
            return null;
        }

        var decodedCount = input.SourceDecodedFrameCount!.Value;
        if (!input.SourceTimestampsMeasured
            || !input.CandidateTimestampsMeasured
            || input.SourceNonMonotonicTimestampCount != 0
            || input.CandidateNonMonotonicTimestampCount != 0)
        {
            return null;
        }

        if (input.SourceSortedPresentationTimestamps is not { } sourcePts
            || input.CandidateSortedPresentationTimestamps is not { } candidatePts
            || sourcePts.Count != decodedCount
            || candidatePts.Count != decodedCount)
        {
            return null;
        }

        var framePeriod = 1.0 / frameRate;
        var maxStepJitter = Math.Min(MaximumCfrStepJitterSeconds, 0.25 * framePeriod);

        for (var i = 0; i < decodedCount; i++)
        {
            var s = sourcePts[i];
            var c = candidatePts[i];
            // Exact equality only: never round or tolerate sub-millisecond differences.
            if (!double.IsFinite(s) || !double.IsFinite(c) || s != c)
            {
                return null;
            }

            if (i > 0)
            {
                var step = s - sourcePts[i - 1];
                if (step <= 0 || Math.Abs(step - framePeriod) > maxStepJitter)
                {
                    return null;
                }
            }
        }

        return new VmafExactSeekPlan(
            sourcePts,
            sourceContainerStart,
            candidateContainerStart,
            frameRate,
            decodedCount);
    }

    public VmafExactWindowSeek? ForWindow(
        int startSeconds,
        int durationSeconds,
        double? referenceDurationSeconds)
    {
        if (startSeconds < 0 || durationSeconds <= 0)
        {
            return null;
        }

        var range = VmafWindowPlanner.FrameRangeForWindow(
            startSeconds,
            durationSeconds,
            _frameRate,
            _decodedFrameCount,
            referenceDurationSeconds);
        if (range.FrameCount <= 0 || range.FirstFrame < 0 || range.EndFrame > _decodedFrameCount)
        {
            return null;
        }

        if (range.FirstFrame == 0)
        {
            return new VmafExactWindowSeek(0, 0, range.FrameCount);
        }

        var firstIndex = (int)range.FirstFrame;
        var previousPts = _sortedPresentationTimestamps[firstIndex - 1];
        var firstPts = _sortedPresentationTimestamps[firstIndex];
        var targetAbsoluteSeconds = firstPts - (0.5 / _frameRate);

        // FFmpeg's input -ss is relative to format.start_time. Subtracting each file's own
        // container origin lands both seeks on the exact same absolute presentation time even
        // when one file carries audio before its first video frame (#671).
        var sourceSeek = Math.Round(targetAbsoluteSeconds - _sourceContainerStartSeconds, 6);
        var candidateSeek = Math.Round(targetAbsoluteSeconds - _candidateContainerStartSeconds, 6);

        if (!double.IsFinite(sourceSeek) || !double.IsFinite(candidateSeek)
            || sourceSeek <= 0 || candidateSeek <= 0)
        {
            return null;
        }

        var effectiveSourceTarget = _sourceContainerStartSeconds + sourceSeek;
        var effectiveCandidateTarget = _candidateContainerStartSeconds + candidateSeek;

        if (effectiveSourceTarget <= previousPts + SeekBoundaryMarginSeconds
            || effectiveSourceTarget >= firstPts - SeekBoundaryMarginSeconds
            || effectiveCandidateTarget <= previousPts + SeekBoundaryMarginSeconds
            || effectiveCandidateTarget >= firstPts - SeekBoundaryMarginSeconds)
        {
            return null;
        }

        return new VmafExactWindowSeek(
            DistortedSeekSeconds: candidateSeek,
            ReferenceSeekSeconds: sourceSeek,
            FrameCount: range.FrameCount);
    }
}
