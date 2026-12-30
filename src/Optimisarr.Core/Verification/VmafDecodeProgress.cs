using System.Globalization;
using System.Text.RegularExpressions;

namespace Optimisarr.Core.Verification;

internal sealed record VmafDecodeProgressPlan(
    QualityScoreCommand Command,
    long ReferenceEndFrame,
    long CandidateEndFrame,
    double? ExpectedSeekLandingPtsSeconds = null,
    double? SeekLandingHalfFrameSeconds = null);

// Only the local service adds telemetry. Frozen worker commands keep their existing allowlist
// and graph, and the telemetry never selects, duplicates or retimes a picture (#406).
internal static class VmafDecodeProgress
{
    internal const int FrameInterval = 50;

    internal static VmafDecodeProgressPlan Prepare(QualityScoreCommand command, QualityMeasurementContext context)
    {
        if (!QualityScoreCommandBuilder.UsesAbsoluteFramePairing(context) || context.MeasureDurationSeconds is not > 0)
            return new(command, 0, 0);

        if (QualityScoreCommandBuilder.ResolveExactWindowSeek(context) is { } exactSeek)
        {
            // FirstFrame == 0 emits no -ss and decodes sequentially from frame 0, so there is no
            // seek landing to verify and no lead-in to track.
            if (exactSeek.SeekSeconds <= 0)
                return new(command, 0, 0);

            var seekGraph = command.FilterGraph
                .Replace("[0:v]", "[0:v]" + SeekLandingFilters("candidate", 2), StringComparison.Ordinal)
                .Replace("[1:v]", "[1:v]" + SeekLandingFilters("reference", 1), StringComparison.Ordinal);
            var seekArguments = command.Arguments.ToArray();
            seekArguments[Array.IndexOf(seekArguments, "-lavfi") + 1] = seekGraph;
            var expectedRelativePts = exactSeek.ExpectedFirstFramePtsSeconds - exactSeek.SeekSeconds;
            var halfFrame = 0.5 / context.ReferenceFrameRate!.Value;
            return new(
                command with { Arguments = seekArguments, FilterGraph = seekGraph },
                ReferenceEndFrame: 0,
                CandidateEndFrame: 0,
                ExpectedSeekLandingPtsSeconds: expectedRelativePts,
                SeekLandingHalfFrameSeconds: halfFrame);
        }

        var referenceEnd = Math.Max(0, (long)Math.Round(context.ReferenceStartSeconds!.Value * context.ReferenceFrameRate!.Value));
        var candidateEnd = Math.Max(0, (long)Math.Round(context.DistortedStartSeconds!.Value * context.ReferenceFrameRate!.Value));
        if (referenceEnd == 0 && candidateEnd == 0) return new(command, 0, 0);
        var graph = command.FilterGraph;
        if (candidateEnd > 0) graph = graph.Replace("[0:v]", "[0:v]" + Filters("candidate", 2, candidateEnd), StringComparison.Ordinal);
        if (referenceEnd > 0) graph = graph.Replace("[1:v]", "[1:v]" + Filters("reference", 1, referenceEnd), StringComparison.Ordinal);
        var arguments = command.Arguments.ToArray();
        arguments[Array.IndexOf(arguments, "-lavfi") + 1] = graph;
        return new(command with { Arguments = arguments, FilterGraph = graph }, referenceEnd, candidateEnd);
    }

    private static string Filters(string input, int pipe, long endFrame)
    {
        var key = "lavfi.optimisarr.decode." + input;
        var enable = FormattableString.Invariant($"'not(mod(n,{FrameInterval}))*lt(n,{endFrame})'");
        // Separate pipes keep each frame header paired with its input's marker. Explicit file/pipe
        // output works at loglevel error; direct mode flushes counters during slow decoding.
        return $"metadata=mode=delete:key={key}:enable={enable},"
            + $"metadata=mode=add:key={key}:value=1:enable={enable},"
            + $"metadata=mode=print:key={key}:file='pipe\\:{pipe}':direct=1:enable={enable},";
    }

    // Emits only frame 0's original post-seek pts_time (before setpts overwrites it) on each
    // input's dedicated pipe so wrong Cues entries or misaligned seeks are caught immediately (#671).
    private static string SeekLandingFilters(string input, int pipe)
    {
        var key = "lavfi.optimisarr.seek." + input;
        const string enable = "'eq(n,0)'";
        return $"metadata=mode=delete:key={key}:enable={enable},"
            + $"metadata=mode=add:key={key}:value=1:enable={enable},"
            + $"metadata=mode=print:key={key}:file='pipe\\:{pipe}':direct=1:enable={enable},";
    }
}

internal enum DecodeProgressReading { Unrelated, Telemetry, Advanced }

internal sealed partial class VmafSeekLandingTracker(
    string input,
    double expectedRelativePtsSeconds,
    double halfFrameSeconds)
{
    private readonly string _marker = "lavfi.optimisarr.seek." + input + "=1";
    private double? _pendingPts;
    private double? _landedPts;

    internal double? LandedPtsSeconds => _landedPts;
    internal double ExpectedRelativePtsSeconds => expectedRelativePtsSeconds;
    internal double HalfFrameSeconds => halfFrameSeconds;

    internal bool IsAligned =>
        _landedPts is { } landed
        && double.IsFinite(landed)
        && Math.Abs(landed - expectedRelativePtsSeconds) < halfFrameSeconds;

    [GeneratedRegex(@"^frame:\s*([0-9]+)\s+pts:\s*\S+\s+pts_time:\s*(\S+)")]
    private static partial Regex Header();

    internal DecodeProgressReading Observe(string line)
    {
        if (line.StartsWith("frame:", StringComparison.Ordinal))
        {
            var match = Header().Match(line);
            _pendingPts = match.Success
                && match.Groups[1].Value == "0"
                && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ptsTime)
                && double.IsFinite(ptsTime)
                    ? ptsTime
                    : null;
            return DecodeProgressReading.Telemetry;
        }

        if (line.StartsWith("lavfi.optimisarr.seek.", StringComparison.Ordinal))
        {
            var captured = false;
            if (line == _marker && _pendingPts is { } pts && _landedPts is null)
            {
                _landedPts = pts;
                captured = true;
            }
            _pendingPts = null;
            return captured ? DecodeProgressReading.Advanced : DecodeProgressReading.Telemetry;
        }

        return DecodeProgressReading.Unrelated;
    }
}

internal sealed partial class VmafDecodedFrameProgress(string input, long endFrame)
{
    private readonly string _marker = "lavfi.optimisarr.decode." + input + "=1";
    private long _pendingFrame = -1;
    private long _lastFrame = -1;
    internal long LastFrame => Interlocked.Read(ref _lastFrame);

    [GeneratedRegex(@"^frame:\s*([0-9]+)\s+pts:")]
    private static partial Regex Header();

    internal DecodeProgressReading Observe(string line)
    {
        if (line.StartsWith("frame:", StringComparison.Ordinal))
        {
            var match = Header().Match(line);
            _pendingFrame = match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var frame) && frame >= 0 && frame < endFrame
                && frame % VmafDecodeProgress.FrameInterval == 0 ? frame : -1;
            return DecodeProgressReading.Telemetry;
        }
        if (line.StartsWith("lavfi.optimisarr.decode.", StringComparison.Ordinal))
        {
            var advanced = line == _marker && _pendingFrame > LastFrame;
            if (advanced) Interlocked.Exchange(ref _lastFrame, _pendingFrame);
            _pendingFrame = -1;
            return advanced ? DecodeProgressReading.Advanced : DecodeProgressReading.Telemetry;
        }
        return DecodeProgressReading.Unrelated;
    }
}
