using System.Globalization;
using System.Text.RegularExpressions;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using ServerProtocol = Optimisarr.Core.Workers.WorkerProtocol;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// The FFmpeg stages of a super-resolution assignment, checked before any of them runs.
///
/// <para>The same rule as <see cref="AssignmentCommand"/>: the server decides what to encode and never
/// names a file on this machine. These stages read and write pipes and take two inputs, which that
/// contract does not allow, so they have their own. The decoder and the attachment copy must be exactly
/// what the shared builders produce. The encoder carries the library's own settings, so its opening is
/// fixed and every option after it must be one the builder emits, with a value of the form it emits.</para>
/// </summary>
public static partial class SuperResolutionCommand
{
    private static readonly string[] Matrices = ["bt709", "bt601", "fcc", "smpte240m"];
    private static readonly string[] Ranges = ["tv", "pc"];

    [GeneratedRegex(@"\Ascale=out_color_matrix=(bt709|bt601|fcc|smpte240m):out_range=(tv|pc)(,setsar=sar=[0-9]{1,10}/[0-9]{1,10})?,format=(yuv420p|yuv420p10le|p010le)\z")]
    private static partial Regex PictureFilter();
    [GeneratedRegex(@"\A(1:a\?|1:s\?|-1:[as]:[0-9]{1,4})\z")]
    private static partial Regex StreamMap();
    [GeneratedRegex(@"\A[0-9]{1,2}\z")]
    private static partial Regex Quality();
    [GeneratedRegex(@"\A[0-9]{1,9}k\z")]
    private static partial Regex Bitrate();
    [GeneratedRegex(@"\A[a-z0-9]{1,16}\z")]
    private static partial Regex Preset();
    [GeneratedRegex(@"\A[a-z0-9-]{1,32}\z")]
    private static partial Regex ColourTag();
    // No braces: a placeholder here would write this machine's own path into the file.
    [GeneratedRegex(@"\Aoptimisarr=[ -z|~]{1,200}\z")]
    private static partial Regex Marker();

    /// <summary>Every option the encoder stage may carry after its fixed opening, and the values it may take.</summary>
    private static readonly Dictionary<string, Func<string, bool>> EncoderOptions = new(StringComparer.Ordinal)
    {
        ["-vf"] = PictureFilter().IsMatch,
        ["-map"] = StreamMap().IsMatch,
        ["-c:a"] = value => value == "copy",
        ["-c:s"] = value => value is "copy" or "mov_text",
        ["-crf"] = Quality().IsMatch,
        ["-cq"] = Quality().IsMatch,
        ["-rc"] = value => value == "vbr",
        ["-b:v"] = value => value == "0",
        ["-maxrate"] = Bitrate().IsMatch,
        ["-minrate"] = Bitrate().IsMatch,
        ["-bufsize"] = Bitrate().IsMatch,
        ["-preset"] = Preset().IsMatch,
        ["-tune"] = value => value is "animation" or "grain",
        ["-x264-params"] = value => value == "aq-mode=3",
        ["-x265-params"] = value => value == "aq-mode=3",
        ["-svtav1-params"] = value => value == "enable-variance-boost=1:variance-boost-strength=2",
        ["-spatial-aq"] = value => value == "1",
        ["-temporal-aq"] = value => value == "1",
        ["-g"] = value => Quantity(value) is >= 1 and <= KeyframeInterval.MaximumFrames,
        ["-colorspace"] = ColourTag().IsMatch,
        ["-color_primaries"] = ColourTag().IsMatch,
        ["-color_trc"] = ColourTag().IsMatch,
        ["-color_range"] = value => Ranges.Contains(value),
        ["-bsf:v:0"] = value => value is "h264_metadata=video_full_range_flag=0" or "h264_metadata=video_full_range_flag=1",
        ["-metadata"] = Marker().IsMatch,
        ["-movflags"] = value => value == "use_metadata_tags",
    };

    /// <summary>Why any stage of this work must not run here, or null when all of them may.</summary>
    public static CommandRefusal? Refuse(RemoteSuperResolutionAssignment work, string? videoEncoder, string outputExtension)
    {
        var extension = "." + outputExtension.TrimStart('.');
        if (!WorkerEncoderCatalogue.IsSuperResolutionEncoder(videoEncoder))
            return new($"'{videoEncoder}' cannot encode upscaled pictures.");
        if (extension.Length is < 2 or > 9 || !extension.AsSpan(1).ToString().All(char.IsAsciiLetterOrDigit))
            return new($"'{outputExtension}' is not a plain output extension.");
        if (!IsDecoder(work.DecoderArguments))
            return new("The picture decoder is not one this worker runs.");

        var candidate = ServerProtocol.OutputPlaceholder + extension;
        var videoPass = ServerProtocol.VideoPassPlaceholder + extension;
        if (work.Finish is { } finish && !finish.Arguments.SequenceEqual(
                SuperResolutionCommandBuilder.BuildAttachmentRemux(videoPass, ServerProtocol.InputPlaceholder, candidate)))
            return new("The attachment copy is not one this worker runs.");
        return RefuseEncoder(work.EncoderArguments, videoEncoder!, work.FrameRate, work.Finish is null ? candidate : videoPass);
    }

    private static bool IsDecoder(IReadOnlyList<string> arguments) =>
        (from matrix in Matrices
         from range in Ranges
         from depth in new[] { 8, 10 }
         select SuperResolutionCommandBuilder.BuildDecoder(ServerProtocol.InputPlaceholder, 0, depth,
             new SuperResolutionColour(matrix, range, null, null, null))).Any(arguments.SequenceEqual);

    private static CommandRefusal? RefuseEncoder(IReadOnlyList<string> arguments, string videoEncoder, double frameRate, string output)
    {
        var next = 0;
        bool Take(params string[] expected)
        {
            if (!arguments.Skip(next).Take(expected.Length).SequenceEqual(expected)) return false;
            next += expected.Length;
            return true;
        }
        string? Value() => next < arguments.Count ? arguments[next++] : null;

        if (!Take("-hide_banner", "-nostdin", "-y", "-threads", "0")) return new("The encoder stage does not open as this worker expects.");
        if (Take("-itsoffset") && !(Number(Value()) is { } start && Math.Abs(start) <= InputTimestampOffset.MaximumSeconds))
            return new("The video's start time is out of range.");
        if (!Take("-f", "image2pipe", "-framerate") || Number(Value()) != frameRate)
            return new("The encoder's frame rate is not the assignment's.");
        // The pictures arrive on standard input and the original is the only file read.
        if (!Take("-c:v", "png", "-i", "-", "-i", ServerProtocol.InputPlaceholder, "-map_metadata", "1", "-map_chapters", "1",
                "-map", "0:v:0", "-c:v:0", videoEncoder))
            return new("The encoder stage does not read only the pictures and the original.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (; next + 1 < arguments.Count; next += 2)
        {
            var (option, value) = (arguments[next], arguments[next + 1]);
            if (!EncoderOptions.TryGetValue(option, out var accepts))
                return new($"The server sent an option this worker does not know: '{option}'.");
            if (!accepts(value)) return new($"'{value}' is not a value this worker accepts for '{option}'.");
            if (!seen.Add(option) && option != "-map") return new($"'{option}' was sent twice.");
        }
        if (next != arguments.Count - 1 || arguments[next] != output)
            return new($"The encoder stage must end with {output}.");
        return seen.IsSupersetOf(["-vf", "-c:a", "-c:s"]) ? null : new("The encoder stage does not say how to convert the picture or copy the other streams.");
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static int? Quantity(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && text == value.ToString(CultureInfo.InvariantCulture) ? value : null;
}
