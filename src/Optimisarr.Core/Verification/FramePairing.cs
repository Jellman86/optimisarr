using System.Globalization;

namespace Optimisarr.Core.Verification;

/// <summary>
/// Decides whether a candidate's frames can be compared with its source's by number rather than by
/// timestamp.
///
/// <para>An encode that keeps every frame can still stamp stretches of them a frame early: one
/// candidate held all 34,046 of its source's frames, yet for tens of seconds at a time each carried
/// the previous frame's time. Pairing on timestamps then compared each picture with its neighbour
/// and scored a clean encode at a harmonic mean of 16; pairing by number scored the same windows at
/// 92–94 (#269). When the counts differ a frame was lost or added, every later number is off by
/// it, and the timestamps are the better guide, so pairing by number applies only to equal counts.</para>
///
/// <para>Equal counts permit sequential comparison but do not prove picture identity or timing.
/// Structure, decoded-picture retention, timing, quality and replacement checks remain independent.
/// Generated acceptance fixtures also prove ordered picture identities.</para>
/// </summary>
public static class FramePairing
{
    public static bool Applies(int? sourceFrames, int? candidateFrames) =>
        sourceFrames is > 0 && sourceFrames == candidateFrames;

    /// <summary>
    /// Whether the source can be counted while the output's decode health check runs. Each decodes on
    /// four CPU threads, so together one job's pair may use no more than half of the processors.
    /// </summary>
    public static bool CountsSourceDuringDecodeHealth(int processors) => processors >= 16;

    /// <summary>What to ask ffprobe for, to count a file's pictures by decoding frames; packet counts can include non-picture packets.</summary>
    /// <remarks>ffprobe otherwise decodes on one thread: a 30-minute 1080p H.264 file took 21 minutes to count, and 8 on four threads.</remarks>
    public static IReadOnlyList<string> CountArguments(string file) =>
    [
        "-v", "error", "-threads", "4", "-select_streams", TimestampIntegrityCheck.MovingPictureStreamSpecifier, "-count_frames",
        "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", file,
    ];

    /// <summary>
    /// What to ask ffmpeg for, to count an output's pictures on the GPU the encode already used; never a
    /// source's (see <see cref="TimestampIntegrityCheck.CountSourceAndCandidateAsync"/>). A 30-minute 1080p
    /// file took 57 seconds on the GPU, where four CPU threads took 2 minutes 50.
    /// Passthrough timing with demux timebase keeps ffmpeg from duplicating or dropping frames to fit a
    /// rate, so every decoded picture is counted once, as ffprobe counts them. <c>-xerror</c> aborts
    /// immediately on decode errors so the caller falls back to ffprobe. Null without a hardware path.
    /// </summary>
    public static IReadOnlyList<string>? HardwareCountArguments(string file, VmafAcceleration acceleration) =>
        acceleration switch
        {
            VmafAcceleration.Cuda => HardwareCount(file,
            [
                "-hwaccel", "cuda",
                "-hwaccel_output_format", "cuda",
            ]),
            VmafAcceleration.Qsv => HardwareCount(file,
            [
                "-init_hw_device", "qsv=hw",
                "-hwaccel", "qsv",
                "-hwaccel_output_format", "qsv",
                "-hwaccel_device", "hw",
                "-extra_hw_frames", "16",
            ]),
            VmafAcceleration.Vaapi => HardwareCount(file,
            [
                "-vaapi_device", QualityScoreCommandBuilder.DefaultRenderDevice,
                "-hwaccel", "vaapi",
                "-hwaccel_output_format", "vaapi",
                "-hwaccel_device", QualityScoreCommandBuilder.DefaultRenderDevice,
                "-extra_hw_frames", "16",
            ]),
            _ => null,
        };

    private static IReadOnlyList<string> HardwareCount(string file, string[] decode) =>
    [
        "-nostdin", "-v", "error", "-xerror", .. decode, "-i", file,
        "-map", "0:" + TimestampIntegrityCheck.MovingPictureStreamSpecifier,
        "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
        "-f", "null", "-progress", "pipe:1", "-nostats", "-",
    ];

    /// <summary>
    /// The final positive frame total from ffmpeg's progress report; null unless the run reported
    /// <c>progress=end</c> with a positive final frame count and no dropped or duplicated frames.
    /// </summary>
    public static int? ParseProgressCount(string output)
    {
        var tracker = new FrameCountProgressTracker();
        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            tracker.Observe(line);
        }

        return tracker.FinalCount;
    }

    /// <summary>
    /// Whether every frame window in a measurement command holds pictures and ends within a file of this many.
    /// The server places frame windows before anyone has counted the source, at the rate the file
    /// reports, and a variable-frame-rate file holds fewer pictures than that rate implies. A
    /// window past the last frame decodes nothing, writes no score and still exits cleanly, so a
    /// worker checks this against its own count and measures such a window by timestamp instead.
    /// A command with no frame window, such as a complete-file comparison, always fits.
    /// </summary>
    public static bool FitsWithin(IReadOnlyList<string> command, int frames) =>
        command.SelectMany(argument => FrameWindow.Matches(argument))
            .All(window => long.TryParse(window.Groups["start"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                && long.TryParse(window.Groups["end"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var end)
                && start < end && end <= frames);

    private static readonly System.Text.RegularExpressions.Regex FrameWindow =
        new(@"trim=start_frame=(?<start>\d+):end_frame=(?<end>\d+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static int? ParseCount(string output) =>
        int.TryParse(SingleStreamValue.Read(output), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : null;
}

/// <summary>
/// Streams FFmpeg <c>-progress pipe:1</c> lines for frame counting without retaining the
/// full report in memory. Reports whether each line advanced decode progress (to feed a stall
/// watchdog) and exposes the final frame total only when the stream reached <c>progress=end</c>
/// cleanly with a positive frame count and no dropped or duplicated frames.
/// </summary>
internal sealed class FrameCountProgressTracker
{
    private bool _ended;
    private bool _hasDroppedOrDuplicatedFrames;
    private int? _lastFrame;
    private int? _highestFrame;
    private TimeSpan? _lastOutTime;
    private long? _lastOutTimeUs;
    private long? _lastOutTimeMs;

    public int? FinalCount =>
        _ended && !_hasDroppedOrDuplicatedFrames && _lastFrame is > 0
            ? _lastFrame
            : null;

    public bool Observe(string line)
    {
        var trimmed = line.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return false;
        }

        if (trimmed.SequenceEqual("progress=end"))
        {
            _ended = true;
            return false;
        }

        if (trimmed.StartsWith("frame=", StringComparison.Ordinal))
        {
            var value = trimmed["frame=".Length..].Trim();
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var frame))
            {
                _lastFrame = frame;
                if (frame > 0 && (_highestFrame is not { } previous || frame > previous))
                {
                    _highestFrame = frame;
                    return true;
                }
            }
            else
            {
                _lastFrame = null;
            }

            return false;
        }

        if (trimmed.StartsWith("out_time=", StringComparison.Ordinal))
        {
            var value = trimmed["out_time=".Length..].Trim();
            if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var mediaTime)
                && mediaTime > TimeSpan.Zero
                && (_lastOutTime is not { } previous || mediaTime > previous))
            {
                _lastOutTime = mediaTime;
                return true;
            }

            return false;
        }

        if (trimmed.StartsWith("out_time_us=", StringComparison.Ordinal))
        {
            var value = trimmed["out_time_us=".Length..].Trim();
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds)
                && microseconds > 0
                && (_lastOutTimeUs is not { } previous || microseconds > previous))
            {
                _lastOutTimeUs = microseconds;
                return true;
            }

            return false;
        }

        if (trimmed.StartsWith("out_time_ms=", StringComparison.Ordinal))
        {
            var value = trimmed["out_time_ms=".Length..].Trim();
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds)
                && milliseconds > 0
                && (_lastOutTimeMs is not { } previous || milliseconds > previous))
            {
                _lastOutTimeMs = milliseconds;
                return true;
            }

            return false;
        }

        if (trimmed.StartsWith("drop_frames=", StringComparison.Ordinal))
        {
            var value = trimmed["drop_frames=".Length..].Trim();
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dropped)
                || dropped != 0)
            {
                _hasDroppedOrDuplicatedFrames = true;
            }

            return false;
        }

        if (trimmed.StartsWith("dup_frames=", StringComparison.Ordinal))
        {
            var value = trimmed["dup_frames=".Length..].Trim();
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var duplicated)
                || duplicated != 0)
            {
                _hasDroppedOrDuplicatedFrames = true;
            }

            return false;
        }

        return false;
    }
}
