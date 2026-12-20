using Optimisarr.Core.Tools;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Optimisarr.Core;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Verification;

namespace Optimisarr.Core.Library;

/// <summary>One audio stream's shape, in the file's stream order (index = audio-relative position).</summary>
public sealed record AudioTrackInfo(string? Language, int Channels, int SampleRate, string? Codec, string? ChannelLayout = null);

public sealed record MediaProbeResult(
    bool Success,
    string? Container,
    double? DurationSeconds,
    double? VideoDurationSeconds,
    string? VideoCodec,
    int? Width,
    int? Height,
    int? FrameCount,
    IReadOnlyList<string> AudioCodecs,
    IReadOnlyList<AudioTrackInfo> AudioTracks,
    int AudioTrackCount,
    int SubtitleTrackCount,
    IReadOnlyList<string?> SubtitleLanguages,
    bool HasImageSubtitles,
    bool IsHdr,
    bool IsDolbyVision,
    int MaxAudioChannels,
    int MaxAudioSampleRate,
    int? AudioBitrateKbps,
    string? ColorPrimaries,
    string? ColorTransfer,
    string? ColorSpace,
    double? VideoStartSeconds,
    double? AudioStartSeconds,
    string? OptimisedMarker,
    MediaKind MediaKind,
    string? PixelFormat,
    int? BitsPerRawSample,
    int AttachedPictureCount,
    IReadOnlyDictionary<string, string> FormatTags,
    bool? IsVariableFrameRate,
    string? VideoProfile,
    string? Error,
    double? VideoFrameRate = null,
    // Where the container itself begins: the earliest timestamp of any stream. FFmpeg seeks and
    // reports timestamps relative to this, so the video's start alone does not say where a picture
    // will appear in a filter graph. Null when ffprobe did not report it.
    double? ContainerStartSeconds = null,
    string? ColorRange = null,
    // How the primary video's fields are ordered, as ffprobe reports it; see VideoFieldOrder.
    string? FieldOrder = null)
{
    /// <summary>Codec names in subtitle-relative order; null entries retain unknown streams.</summary>
    public IReadOnlyList<string?> SubtitleCodecs { get; init; } = [];
    /// <summary>Absolute stream indexes in the same subtitle-relative order, when reported.</summary>
    public IReadOnlyList<int?> SubtitleStreamIndexes { get; init; } = [];
    /// <summary>
    /// Each audio track's size in bytes, in <see cref="AudioTracks"/> order: the muxer's own count
    /// where mkvmerge recorded one, otherwise estimated from the track's bitrate and duration.
    /// Null for a track that reports neither.
    /// </summary>
    public IReadOnlyList<long?> AudioTrackBytes { get; init; } = [];
    /// <summary>Each subtitle track's size in bytes, in subtitle-relative order, as <see cref="AudioTrackBytes"/>.</summary>
    public IReadOnlyList<long?> SubtitleTrackBytes { get; init; } = [];
    /// <summary>The shape of the primary video's pixels; null when ffprobe reports none, which plays square.</summary>
    public SampleAspectRatio? PixelAspect { get; init; }
    /// <summary>
    /// The language a music file's own tags state, such as a FLAC's LANGUAGE comment or an MP3's
    /// TLAN; null when they state none. <see cref="FormatTags"/> also holds the audio track's
    /// language, which an MP4 or Matroska file records for every track, usually as "und".
    /// </summary>
    public string? TagLanguage { get; init; }
    /// <summary>
    /// The primary video's Dolby Vision configuration record, when its side data carries a complete
    /// one. <see cref="IsDolbyVision"/> can be true without it, for a stream marked only by its codec tag.
    /// </summary>
    public DolbyVisionConfiguration? DolbyVision { get; init; }
    /// <summary>
    /// Zero-based stream-group index of the primary Tile Grid for a tiled still image (such as an
    /// Apple HEIC), or null when the file is not a tiled image. When set, <see cref="Width"/> and
    /// <see cref="Height"/> are the composed grid's display dimensions rather than a single tile's.
    /// </summary>
    public int? TileGridStreamGroupIndex { get; init; }
    /// <summary>
    /// True when the probe saw a Display Matrix rotation on the image's Tile Grid, stream, or
    /// decoded frame and already applied any quarter-turn swap to <see cref="Width"/> and <see cref="Height"/>.
    /// </summary>
    public bool DisplayMatrixSeen { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RawJson { get; init; }

    /// <summary>
    /// The channel layout every audio track shares, or null when the tracks differ or any of
    /// them does not report one. A filter applies to the whole file, so a source whose tracks
    /// do not agree on their layout cannot be mapped as one.
    /// </summary>
    public string? UniformAudioChannelLayout
    {
        get
        {
            if (AudioTracks.Count == 0)
            {
                return null;
            }

            string? layout = null;
            foreach (var track in AudioTracks)
            {
                if (string.IsNullOrWhiteSpace(track.ChannelLayout))
                {
                    return null;
                }

                var declared = track.ChannelLayout.Trim();
                if (layout is null)
                {
                    layout = declared;
                }
                else if (!layout.Equals(declared, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }

            return layout;
        }
    }

    public static MediaProbeResult Failure(string error) =>
        new(false, null, null, null, null, null, null, null, Array.Empty<string>(), Array.Empty<AudioTrackInfo>(),
            0, 0, Array.Empty<string?>(), false, false, false, 0, 0, null,
            null, null, null, null, null, null, MediaKind.Unknown, null, null, 0,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null, null, error);
}

/// <summary>
/// Inspects media files with ffprobe using machine-readable JSON output.
/// ffprobe is invoked through an explicit argument list, never a shell string.
/// </summary>
public interface IMediaProbeService
{
    Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken);
}

public sealed class MediaProbeService : IMediaProbeService
{
    // Single-file container demuxers for every inventoried extension family. Indirect
    // formats (dash, hls, concat, playlists) are deliberately absent: hashing or probing
    // a manifest does not bind the media it references outside the original file.
    private const string LocalMediaFormats =
        "matroska,mov,avi,asf,mpegts,flv,mpeg," +
        "wav,flac,mp3,aac,ogg,aiff,ape,wv,dsf,iff," +
        "image2,png_pipe,jpeg_pipe,webp_pipe,gif,bmp_pipe,tiff_pipe,jpegxl_pipe,jpegxl_anim";

    /// <summary>The exact ffprobe argument list for one inventory probe.</summary>
    public static IReadOnlyList<string> ProbeArguments(string path) =>
    [
        "-v", "error",
        "-protocol_whitelist", "file",
        "-format_whitelist", LocalMediaFormats,
        "-print_format", "json",
        "-show_format",
        "-show_streams",
        "-show_stream_groups",
        path
    ];

    /// <summary>
    /// Lightweight single-frame probe that reads decoded frame side data (such as a JPEG's EXIF
    /// orientation Display Matrix, which ffprobe omits from stream-level headers).
    /// </summary>
    public static IReadOnlyList<string> StillOrientationProbeArguments(string path) =>
    [
        "-v", "error",
        "-protocol_whitelist", "file",
        "-format_whitelist", LocalMediaFormats,
        "-print_format", "json",
        "-read_intervals", "%+#1",
        "-select_streams", "v:0",
        "-show_entries", "frame_side_data=side_data_type,rotation",
        path
    ];

    private readonly string _ffprobe;
    private readonly string? _tileGridFfprobe;

    public MediaProbeService(string? ffprobeCommand = null, string? tileGridFfprobeCommand = null)
    {
        _ffprobe = string.IsNullOrWhiteSpace(ffprobeCommand) ? "ffprobe" : ffprobeCommand;
        _tileGridFfprobe = string.IsNullOrWhiteSpace(tileGridFfprobeCommand) ? null : tileGridFfprobeCommand;
    }

    public async Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return MediaProbeResult.Failure($"File does not exist: {path}");
        }

        var (exitCode, stdout, stderr, launchError) = await RunFfprobeAsync(_ffprobe, ProbeArguments(path), cancellationToken);
        if (launchError is not null)
        {
            return MediaProbeResult.Failure(launchError);
        }

        if (exitCode != 0)
        {
            var message = FirstLine(stderr) ?? $"ffprobe exited with code {exitCode}";
            return MediaProbeResult.Failure(message);
        }

        MediaProbeResult result;
        try
        {
            stdout = await FlacStreamInfoProbe.ProbeAsync(_ffprobe, path, stdout, cancellationToken);
            result = Parse(stdout, Path.GetExtension(path));
        }
        catch (JsonException ex)
        {
            return MediaProbeResult.Failure($"Could not parse ffprobe output: {ex.Message}");
        }

        if (result.MediaKind == MediaKind.Image && result.Width is > 0 && result.Height is > 0 && !result.DisplayMatrixSeen)
        {
            if (result.TileGridStreamGroupIndex is not null)
            {
                // Older ffprobe builds (e.g. 7.1) parse Tile Grid dimensions but omit stream-group
                // Display Matrix side data. Re-probe with the newer static ffprobe when configured.
                if (_tileGridFfprobe is not null && !string.Equals(_tileGridFfprobe, _ffprobe, StringComparison.Ordinal))
                {
                    var groupProbe = await RunFfprobeAsync(_tileGridFfprobe, ProbeArguments(path), cancellationToken);
                    if (groupProbe.LaunchError is null && groupProbe.ExitCode == 0)
                    {
                        try
                        {
                            var refined = Parse(groupProbe.Stdout, Path.GetExtension(path));
                            if (refined.Success && refined.Width is > 0 && refined.Height is > 0)
                            {
                                return refined;
                            }
                        }
                        catch (JsonException)
                        {
                            // Keep the primary probe result if the secondary probe output is malformed.
                        }
                    }
                }
            }
            else
            {
                var frameProbe = await RunFfprobeAsync(_ffprobe, StillOrientationProbeArguments(path), cancellationToken);
                if (frameProbe.LaunchError is null && frameProbe.ExitCode == 0
                    && TryParseFrameDisplayMatrixRotation(frameProbe.Stdout, out var rotation))
                {
                    result = IsQuarterTurnRotation(rotation)
                        ? result with { Width = result.Height, Height = result.Width, DisplayMatrixSeen = true }
                        : result with { DisplayMatrixSeen = true };
                }
            }
        }

        return result;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr, string? LaunchError)> RunFfprobeAsync(
        string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
                process.StartInfo.ArgumentList.Add(argument);

            using var trace = ToolTrace.Start(process.StartInfo);
            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var exitCode = process.ExitCode;
            trace.Completed(exitCode, stderr, stdout);
            return (exitCode, stdout, stderr, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, string.Empty, string.Empty, ex.Message);
        }
    }

    public static MediaProbeResult Parse(string json, string? extension = null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        string? container = null;
        double? duration = null;
        string? optimisedMarker = null;
        int? formatBitrateKbps = null;
        double? containerStart = null;
        var formatTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("format", out var format))
        {
            if (format.TryGetProperty("format_name", out var formatName))
            {
                container = formatName.GetString();
            }

            formatBitrateKbps = ReadBitrateKbps(format);
            containerStart = ReadStartTime(format);

            if (format.TryGetProperty("duration", out var durationElement) &&
                durationElement.ValueKind == JsonValueKind.String &&
                double.TryParse(durationElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                duration = parsed;
            }

            optimisedMarker = ReadOptimisedMarker(format);
            if (format.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
            {
                foreach (var tag in tags.EnumerateObject())
                {
                    if (tag.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tag.Value.GetString()))
                    {
                        formatTags[tag.Name] = tag.Value.GetString()!;
                    }
                }
            }
        }

        var tagLanguage = formatTags.GetValueOrDefault("language");

        string? videoCodec = null;
        double? videoDuration = null;
        int? width = null;
        int? height = null;
        int? frameCount = null;
        var isHdr = false;
        var isDolbyVision = false;
        DolbyVisionConfiguration? dolbyVision = null;
        var hasRealVideoStream = false;
        var audioCodecs = new List<string>();
        var audioTracks = new List<AudioTrackInfo>();
        var subtitleCount = 0;
        var subtitleLanguages = new List<string?>();
        var subtitleCodecs = new List<string?>();
        var subtitleStreamIndexes = new List<int?>();
        var audioTrackBytes = new List<long?>();
        var subtitleTrackBytes = new List<long?>();
        var hasImageSubtitles = false;
        var maxAudioChannels = 0;
        var maxAudioSampleRate = 0;
        int? audioBitrateKbps = null;
        string? colorPrimaries = null;
        string? colorTransfer = null;
        string? colorSpace = null;
        string? colorRange = null;
        double? videoStart = null;
        double? audioStart = null;
        string? pixelFormat = null;
        int? bitsPerRawSample = null;
        var attachedPictureCount = 0;
        bool? isVariableFrameRate = null;
        string? videoProfile = null;
        string? fieldOrder = null;
        SampleAspectRatio? pixelAspect = null;
        double? videoFrameRate = null;

        var statisticsDescribeThisFile = MatroskaStatisticsDescribeThisFile(root);
        var tileGrid = ReadPrimaryTileGrid(root);
        double? streamDisplayMatrixRotation = null;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var codecType = stream.TryGetProperty("codec_type", out var typeElement)
                    ? typeElement.GetString()
                    : null;
                var codecName = stream.TryGetProperty("codec_name", out var nameElement)
                    ? nameElement.GetString()
                    : null;

                switch (codecType)
                {
                    // Embedded cover art (an attached picture, e.g. album art on an MP3) is a
                    // video stream but not real video; skip it so audio files aren't mistaken
                    // for movies and the captured video codec is the actual picture track.
                    case "video" when IsAttachedPicture(stream):
                        attachedPictureCount++;
                        break;
                    case "video":
                        hasRealVideoStream = true;
                        var streamIndex = stream.TryGetProperty("index", out var streamIdx)
                            && streamIdx.ValueKind == JsonValueKind.Number
                            && streamIdx.TryGetInt32(out var idxValue)
                                ? idxValue
                                : (int?)null;
                        var matchesTileGridPrimary = tileGrid?.FirstTileStreamIndex is { } targetTileIndex
                            && streamIndex == targetTileIndex;
                        if (videoCodec is not null && !matchesTileGridPrimary)
                        {
                            break;
                        }
                        videoCodec = codecName;
                        videoDuration = ReadDurationSeconds(stream);
                        if (stream.TryGetProperty("width", out var w) && w.TryGetInt32(out var widthValue))
                        {
                            width = widthValue;
                        }
                        if (stream.TryGetProperty("height", out var h) && h.TryGetInt32(out var heightValue))
                        {
                            height = heightValue;
                        }
                        // nb_frames distinguishes a still image (1 / not reported) from an animated
                        // one (e.g. a GIF or animated WebP), which must not be treated as a photo.
                        // ffprobe reports it as a string and may omit it ("N/A").
                        if (stream.TryGetProperty("nb_frames", out var nf)
                            && nf.ValueKind == JsonValueKind.String
                            && int.TryParse(nf.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames))
                        {
                            frameCount = frames;
                        }
                        // Matroska never fills nb_frames, but files written by mkvmerge carry the
                        // muxer's own count as a statistics tag, which is exact where a count
                        // derived from a nominal frame rate can be off by enough to run the
                        // progress bar past its end.
                        frameCount ??= ReadMatroskaFrameCount(stream);
                        isHdr = IsHdrVideoStream(stream);
                        isDolbyVision = IsDolbyVisionStream(stream);
                        dolbyVision = ReadDolbyVisionConfiguration(stream);
                        colorPrimaries = ReadString(stream, "color_primaries");
                        colorTransfer = ReadString(stream, "color_transfer");
                        colorSpace = ReadString(stream, "color_space");
                        colorRange = ReadString(stream, "color_range");
                        pixelFormat = ReadString(stream, "pix_fmt");
                        bitsPerRawSample = ReadIntegerString(stream, "bits_per_raw_sample");
                        isVariableFrameRate = DetectVariableFrameRate(stream);
                        videoFrameRate = ReadVideoFrameRate(stream);
                        videoProfile = ReadString(stream, "profile");
                        fieldOrder = ReadString(stream, "field_order");
                        pixelAspect = SampleAspectRatio.Parse(ReadString(stream, "sample_aspect_ratio"));
                        videoStart = ReadStartTime(stream);
                        streamDisplayMatrixRotation = TryReadDisplayMatrixRotation(stream, out var streamRot)
                            ? streamRot
                            : null;
                        break;
                    case "audio":
                        audioCodecs.Add(codecName ?? "unknown");
                        // Vorbis/Opus commonly expose music tags on the audio stream rather than
                        // format.tags. Merge them into the verification view without overriding a
                        // container-level value when both are present.
                        if (stream.TryGetProperty("tags", out var audioTags)
                            && audioTags.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var tag in audioTags.EnumerateObject())
                            {
                                if (tag.Value.ValueKind == JsonValueKind.String
                                    && !string.IsNullOrWhiteSpace(tag.Value.GetString()))
                                {
                                    formatTags.TryAdd(tag.Name, tag.Value.GetString()!);
                                    // Ogg has no track language: a language on its stream is one of the file's comments.
                                    if (container == "ogg" && tag.Name.Equals("language", StringComparison.OrdinalIgnoreCase))
                                        tagLanguage ??= tag.Value.GetString();
                                }
                            }
                        }
                        audioStart ??= ReadStartTime(stream);
                        var audioChannels = ReadChannels(stream);
                        maxAudioChannels = Math.Max(maxAudioChannels, audioChannels);
                        var audioSampleRate = ReadSampleRate(stream);
                        maxAudioSampleRate = Math.Max(maxAudioSampleRate, audioSampleRate);
                        if (ReadBitrateKbps(stream) is { } streamBitrate)
                        {
                            audioBitrateKbps = Math.Max(audioBitrateKbps ?? 0, streamBitrate);
                        }
                        audioTrackBytes.Add(ReadTrackBytes(stream, duration, statisticsDescribeThisFile));
                        audioTracks.Add(new AudioTrackInfo(
                            ReadLanguageTag(stream),
                            audioChannels,
                            audioSampleRate,
                            codecName,
                            ReadString(stream, "channel_layout")));
                        break;
                    case "subtitle":
                        subtitleCount++;
                        subtitleCodecs.Add(codecName);
                        subtitleStreamIndexes.Add(stream.TryGetProperty("index", out var subtitleIndex)
                            && subtitleIndex.ValueKind == JsonValueKind.Number
                            && subtitleIndex.TryGetInt32(out var index) && index >= 0 ? index : null);
                        subtitleLanguages.Add(ReadLanguageTag(stream));
                        subtitleTrackBytes.Add(ReadTrackBytes(stream, duration, statisticsDescribeThisFile));
                        if (SubtitleClassifier.IsImageBased(codecName))
                        {
                            hasImageSubtitles = true;
                        }
                        break;
                }
            }
        }

        // For an audio-only file the container bitrate is effectively the audio bitrate, so use
        // it when no per-stream bitrate was reported. A file with real video is excluded: its
        // container bitrate is dominated by the video track and tells us nothing about the audio.
        if (audioBitrateKbps is null && !hasRealVideoStream && audioCodecs.Count > 0)
        {
            audioBitrateKbps = formatBitrateKbps;
        }

        var mediaKind = MediaKindClassifier.Classify(extension, hasRealVideoStream, audioCodecs.Count > 0);
        int? tileGridStreamGroupIndex = null;
        var displayMatrixSeen = false;

        if (mediaKind == MediaKind.Image)
        {
            if (tileGrid is { } grid)
            {
                tileGridStreamGroupIndex = grid.Index;
                width = grid.Width;
                height = grid.Height;
            }

            double? imageRotation = tileGrid?.Rotation ?? streamDisplayMatrixRotation;
            if (imageRotation is null && TryReadFirstFrameDisplayMatrixRotation(root, out var frameRot))
            {
                imageRotation = frameRot;
            }

            if (imageRotation is { } rotation)
            {
                displayMatrixSeen = true;
                if (IsQuarterTurnRotation(rotation) && width is > 0 && height is > 0)
                {
                    (width, height) = (height, width);
                }
            }
        }

        return new MediaProbeResult(
            true,
            container,
            duration,
            videoDuration,
            videoCodec,
            width,
            height,
            frameCount,
            audioCodecs,
            audioTracks,
            audioCodecs.Count,
            subtitleCount,
            subtitleLanguages,
            hasImageSubtitles,
            isHdr,
            isDolbyVision,
            maxAudioChannels,
            maxAudioSampleRate,
            audioBitrateKbps,
            colorPrimaries,
            colorTransfer,
            colorSpace,
            videoStart,
            audioStart,
            optimisedMarker,
            mediaKind,
            pixelFormat,
            bitsPerRawSample,
            attachedPictureCount,
            formatTags,
            isVariableFrameRate,
            videoProfile,
            null,
            videoFrameRate,
            containerStart,
            colorRange,
            fieldOrder)
        {
            SubtitleCodecs = subtitleCodecs, SubtitleStreamIndexes = subtitleStreamIndexes,
            AudioTrackBytes = audioTrackBytes, SubtitleTrackBytes = subtitleTrackBytes, PixelAspect = pixelAspect,
            TagLanguage = tagLanguage?.Trim(), DolbyVision = dolbyVision,
            TileGridStreamGroupIndex = tileGridStreamGroupIndex, DisplayMatrixSeen = displayMatrixSeen, RawJson = json,
        };
    }

    private readonly record struct TileGridInfo(int Index, int Width, int Height, int? FirstTileStreamIndex, double? Rotation);

    private static TileGridInfo? ReadPrimaryTileGrid(JsonElement root)
    {
        if (!root.TryGetProperty("stream_groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        TileGridInfo? defaultGrid = null;
        TileGridInfo? nonDependentGrid = null;
        TileGridInfo? firstGrid = null;

        var ordinal = 0;
        foreach (var group in groups.EnumerateArray())
        {
            var index = group.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var parsedIndex)
                ? parsedIndex
                : ordinal;
            ordinal++;

            if (!group.TryGetProperty("type", out var typeElement)
                || !string.Equals(typeElement.GetString(), "Tile Grid", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryReadTileGridComponent(group, out var gridWidth, out var gridHeight, out var firstTileStreamIndex))
            {
                continue;
            }

            double? rotation = TryReadDisplayMatrixRotation(group, out var groupRotation) ? groupRotation : null;
            var info = new TileGridInfo(index, gridWidth, gridHeight, firstTileStreamIndex, rotation);

            firstGrid ??= info;
            var isDefault = ReadDispositionFlag(group, "default");
            var isDependent = ReadDispositionFlag(group, "dependent");
            if (isDefault && defaultGrid is null)
            {
                defaultGrid = info;
            }
            if (!isDependent && nonDependentGrid is null)
            {
                nonDependentGrid = info;
            }
        }

        return defaultGrid ?? nonDependentGrid ?? firstGrid;
    }

    private static bool TryReadTileGridComponent(
        JsonElement group, out int width, out int height, out int? firstTileStreamIndex)
    {
        width = 0;
        height = 0;
        firstTileStreamIndex = null;

        if (!group.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var component in components.EnumerateArray())
        {
            if (component.TryGetProperty("width", out var w) && w.TryGetInt32(out var parsedWidth) && parsedWidth > 0
                && component.TryGetProperty("height", out var h) && h.TryGetInt32(out var parsedHeight) && parsedHeight > 0)
            {
                width = parsedWidth;
                height = parsedHeight;
                if (component.TryGetProperty("subcomponents", out var subs) && subs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var sub in subs.EnumerateArray())
                    {
                        if (sub.TryGetProperty("stream_index", out var streamIdx) && streamIdx.TryGetInt32(out var idx))
                        {
                            firstTileStreamIndex = idx;
                            break;
                        }
                    }
                }
                return true;
            }
        }

        return false;
    }

    private static bool ReadDispositionFlag(JsonElement element, string flagName) =>
        element.TryGetProperty("disposition", out var disposition)
        && disposition.ValueKind == JsonValueKind.Object
        && disposition.TryGetProperty(flagName, out var flag)
        && flag.TryGetInt32(out var value)
        && value == 1;

    internal static bool TryParseFrameDisplayMatrixRotation(string json, out double rotation)
    {
        rotation = 0;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return TryReadFirstFrameDisplayMatrixRotation(document.RootElement, out rotation);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadFirstFrameDisplayMatrixRotation(JsonElement root, out double rotation)
    {
        rotation = 0;
        if (!root.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var frame in frames.EnumerateArray())
        {
            return TryReadDisplayMatrixRotation(frame, out rotation);
        }

        return false;
    }

    private static bool TryReadDisplayMatrixRotation(JsonElement container, out double rotation)
    {
        rotation = 0;
        if (!container.TryGetProperty("side_data_list", out var sideData) || sideData.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var entry in sideData.EnumerateArray())
        {
            if (entry.TryGetProperty("rotation", out var rotElement))
            {
                if (rotElement.ValueKind == JsonValueKind.Number && rotElement.TryGetDouble(out var numeric)
                    && double.IsFinite(numeric))
                {
                    rotation = numeric;
                    return true;
                }

                if (rotElement.ValueKind == JsonValueKind.String
                    && double.TryParse(rotElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    && double.IsFinite(parsed))
                {
                    rotation = parsed;
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool IsQuarterTurnRotation(double degrees)
    {
        var normalised = ((Math.Round(degrees) % 360) + 360) % 360;
        return normalised is 90 or 270;
    }

    // A cover-art / attached-picture stream is flagged by its disposition; it is a still
    // image carried alongside audio, not a real video track.
    private static bool IsAttachedPicture(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var disposition)
        && disposition.ValueKind == JsonValueKind.Object
        && disposition.TryGetProperty("attached_pic", out var attachedPic)
        && attachedPic.TryGetInt32(out var flag)
        && flag == 1;

    // The optimisation fingerprint is a container-level tag (format.tags). ffprobe may
    // report the key in any case, so the match is case-insensitive; an empty value counts
    // as absent.
    private static string? ReadOptimisedMarker(JsonElement format)
    {
        if (!format.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var tag in tags.EnumerateObject())
        {
            if (string.Equals(tag.Name, OptimisationMarker.MetadataKey, StringComparison.OrdinalIgnoreCase)
                && tag.Value.ValueKind == JsonValueKind.String)
            {
                var value = tag.Value.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
    }

    // HDR10/HDR10+ and HLG are signalled by the transfer characteristics; Dolby
    // Vision is carried as stream side data even when the transfer is SDR-tagged.
    private static bool IsHdrVideoStream(JsonElement videoStream)
    {
        if (videoStream.TryGetProperty("color_transfer", out var transferElement) &&
            transferElement.GetString() is { } transfer &&
            (transfer is "smpte2084" or "arib-std-b67"))
        {
            return true;
        }

        if (videoStream.TryGetProperty("side_data_list", out var sideData) &&
            sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                if (entry.TryGetProperty("side_data_type", out var typeElement) &&
                    typeElement.GetString() is { } sideDataType &&
                    sideDataType.Contains("DOVI", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Dolby Vision is carried as a DOVI configuration record in the stream's side data, and is also
    // signalled by the dvhe/dvh1/dav1/dvav codec tags on a remux. Either marks the stream as DV; the
    // RPU it depends on cannot survive a re-encode, so the source is left untouched by default.
    private static bool IsDolbyVisionStream(JsonElement videoStream)
    {
        if (videoStream.TryGetProperty("side_data_list", out var sideData) &&
            sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in sideData.EnumerateArray())
            {
                if (entry.TryGetProperty("side_data_type", out var typeElement) &&
                    typeElement.GetString() is { } sideDataType &&
                    sideDataType.Contains("DOVI", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return videoStream.TryGetProperty("codec_tag_string", out var tagElement) &&
            tagElement.GetString() is { } tag &&
            (tag.StartsWith("dvh", StringComparison.OrdinalIgnoreCase) ||
             tag.StartsWith("dav", StringComparison.OrdinalIgnoreCase) ||
             tag.StartsWith("dvav", StringComparison.OrdinalIgnoreCase));
    }

    private static DolbyVisionConfiguration? ReadDolbyVisionConfiguration(JsonElement videoStream)
    {
        if (!videoStream.TryGetProperty("side_data_list", out var sideData) || sideData.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var entry in sideData.EnumerateArray())
        {
            if (DolbyVisionConfiguration.FromSideData(entry) is { } configuration)
            {
                return configuration;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement stream, string property)
    {
        if (stream.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString();
            // ffprobe writes "unknown"/"reserved" for unspecified color metadata; treat as absent.
            return string.IsNullOrWhiteSpace(value) || value is "unknown" or "reserved" ? null : value;
        }

        return null;
    }

    private static int? ReadIntegerString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
        && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    // Container duration can be extended by an encoded audio frame or codec delay. Keep the
    // picture stream's own duration separately so short calibration clips are judged against the
    // video window the user will actually compare, rather than harmless audio/container padding.
    private static double? ReadDurationSeconds(JsonElement stream)
    {
        if (stream.TryGetProperty("duration", out var duration))
        {
            var text = duration.ValueKind == JsonValueKind.String ? duration.GetString() : duration.GetRawText();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                && seconds >= 0)
            {
                return seconds;
            }
        }

        if (stream.TryGetProperty("duration_ts", out var durationTicks)
            && long.TryParse(
                durationTicks.ValueKind == JsonValueKind.String ? durationTicks.GetString() : durationTicks.GetRawText(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var ticks)
            && ReadRational(stream, "time_base") is { } timeBase
            && timeBase > 0)
        {
            return ticks * timeBase;
        }

        if (stream.TryGetProperty("tags", out var tags)
            && tags.ValueKind == JsonValueKind.Object
            && tags.TryGetProperty("DURATION", out var taggedDuration)
            && taggedDuration.ValueKind == JsonValueKind.String
            && TryParseFfmpegDurationTag(taggedDuration.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }

    // Matroska's demuxer emits stream duration tags as HH:MM:SS.nnnnnnnnn. TimeSpan.TryParse
    // accepts some nine-digit values but rejects others once minutes are non-zero, so parse the
    // documented clock fields directly and preserve their sub-second precision as a double.
    private static bool TryParseFfmpegDurationTag(string? value, out double durationSeconds)
    {
        durationSeconds = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var fields = value.Split(':');
        if (fields.Length != 3
            || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            || hours < 0
            || minutes is < 0 or >= 60
            || seconds is < 0 or >= 60)
        {
            return false;
        }

        durationSeconds = (hours * 3_600d) + (minutes * 60d) + seconds;
        return double.IsFinite(durationSeconds);
    }

    private static bool? DetectVariableFrameRate(JsonElement stream)
    {
        var nominal = ReadRational(stream, "r_frame_rate");
        var average = ReadRational(stream, "avg_frame_rate");
        if (nominal is not > 0 || average is not > 0)
        {
            return null;
        }

        // r_frame_rate and avg_frame_rate can differ minutely because of duration rounding.
        // Require a 0.1% divergence before treating it as positive VFR evidence.
        return Math.Abs(nominal.Value - average.Value) / nominal.Value > 0.001;
    }

    // VMAF compares frames positionally. Preserve ffprobe's average picture cadence so both the
    // source and independently encoded output can be resampled onto one deterministic timeline
    // before scoring; otherwise differently rounded stream timebases can select adjacent frames.
    private static double? ReadVideoFrameRate(JsonElement stream)
    {
        var frameRate = ReadRational(stream, "avg_frame_rate")
            ?? ReadRational(stream, "r_frame_rate");
        return frameRate is > 0 && double.IsFinite(frameRate.Value) && frameRate <= 1_000
            ? frameRate
            : null;
    }

    private static double? ReadRational(JsonElement element, string property)
    {
        var value = ReadString(element, property);
        if (value is null)
        {
            return null;
        }

        var parts = value.Split('/', 2);
        if (parts.Length != 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator)
            || denominator == 0)
        {
            return null;
        }

        return numerator / denominator;
    }

    // ffprobe reports bit_rate as a string of bits per second on both streams and the format.
    // Convert to whole kbps; a missing or non-numeric value (some VBR sources omit it) is absent.
    private static int? ReadBitrateKbps(JsonElement element)
    {
        if (element.TryGetProperty("bit_rate", out var bitRate)
            && bitRate.ValueKind == JsonValueKind.String
            && long.TryParse(bitRate.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitsPerSecond)
            && bitsPerSecond > 0)
        {
            return (int)(bitsPerSecond / 1000);
        }

        return null;
    }

    private static double? ReadStartTime(JsonElement stream)
    {
        if (stream.TryGetProperty("start_time", out var element)
            && element.ValueKind == JsonValueKind.String
            && double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        return null;
    }

    // Containers tag streams with ISO 639 codes in any case; normalise to lower case so
    // language comparisons are stable. A blank tag means the language is unknown.
    // The tag is NUMBER_OF_FRAMES, often with a language suffix (NUMBER_OF_FRAMES-eng), and is
    // a string like every ffprobe tag. The first parseable one wins.
    private static int? ReadMatroskaFrameCount(JsonElement stream)
    {
        if (!stream.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var tag in tags.EnumerateObject())
        {
            if (tag.Name.StartsWith("NUMBER_OF_FRAMES", StringComparison.OrdinalIgnoreCase)
                && tag.Value.ValueKind == JsonValueKind.String
                && int.TryParse(tag.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames)
                && frames > 0)
            {
                return frames;
            }
        }

        return null;
    }

    // mkvmerge records each track's exact size as the statistics tag NUMBER_OF_BYTES, often with a
    // language suffix like the frame count. Without it, or when the file's statistics are stale, the
    // size is estimated from the track's bitrate over its own duration, or the file's. A value that is
    // not a whole number of bytes is ignored rather than read as a size, and null means no size can
    // be given at all.
    private static long? ReadTrackBytes(JsonElement stream, double? fileDurationSeconds, bool statisticsDescribeThisFile)
    {
        if (statisticsDescribeThisFile && ReadStatisticsBytes(stream) is { } bytes)
        {
            return bytes;
        }

        // A stream reporting no length, or a zero one, leaves the file's length to estimate from.
        var streamSeconds = ReadDurationSeconds(stream) is > 0 and var seconds ? seconds : (double?)null;
        if (stream.TryGetProperty("bit_rate", out var bitRate)
            && bitRate.ValueKind == JsonValueKind.String
            && long.TryParse(bitRate.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var bitsPerSecond)
            && bitsPerSecond > 0
            && (streamSeconds ?? fileDurationSeconds) is > 0 and var lengthSeconds)
        {
            return (long)Math.Round(bitsPerSecond * lengthSeconds / 8);
        }

        return null;
    }

    private static long? ReadStatisticsBytes(JsonElement stream)
    {
        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in tags.EnumerateObject())
            {
                if (tag.Name.StartsWith("NUMBER_OF_BYTES", StringComparison.OrdinalIgnoreCase)
                    && tag.Value.ValueKind == JsonValueKind.String
                    && long.TryParse(tag.Value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
                {
                    return bytes;
                }
            }
        }

        return null;
    }

    // FFmpeg copies stream tags through a remux or a re-encode without recounting them, so a file it
    // wrote can carry the statistics of the file it was made from: a TrueHD-era 4 GB on what is now a
    // 100 MB AAC track. FFmpeg never writes NUMBER_OF_BYTES itself, so in a file FFmpeg muxed
    // (encoder "Lavf…") the statistics are trusted only when mkvpropedit recounted every one of them
    // afterwards. Any other muxer that leaves them (mkvmerge, MakeMKV) wrote them over the tracks it
    // wrote. Either way the tracks can never add up to more than the whole file; when they do, the
    // tags are stale whoever wrote them.
    private static bool MatroskaStatisticsDescribeThisFile(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var format = root.TryGetProperty("format", out var formatElement) ? formatElement : default;
        var muxedByFfmpeg = format.ValueKind == JsonValueKind.Object
            && FormatTag(format, "encoder")?.StartsWith("Lavf", StringComparison.OrdinalIgnoreCase) == true;
        long? fileBytes = format.ValueKind == JsonValueKind.Object
            && format.TryGetProperty("size", out var size)
            && size.ValueKind == JsonValueKind.String
            && long.TryParse(size.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSize)
                ? parsedSize
                : null;

        long total = 0;
        foreach (var stream in streams.EnumerateArray())
        {
            if (ReadStatisticsBytes(stream) is not { } bytes)
            {
                continue;
            }

            if (muxedByFfmpeg && StatisticsWritingApp(stream)?.StartsWith("mkvpropedit", StringComparison.OrdinalIgnoreCase) != true)
            {
                return false;
            }

            total += bytes;
            if (total < 0 || total > fileBytes)
            {
                return false;
            }
        }

        return true;
    }

    private static string? StatisticsWritingApp(JsonElement stream)
    {
        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in tags.EnumerateObject())
            {
                if (tag.Name.StartsWith("_STATISTICS_WRITING_APP", StringComparison.OrdinalIgnoreCase)
                    && tag.Value.ValueKind == JsonValueKind.String)
                {
                    return tag.Value.GetString();
                }
            }
        }

        return null;
    }

    private static string? FormatTag(JsonElement format, string name)
    {
        if (format.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in tags.EnumerateObject())
            {
                if (string.Equals(tag.Name, name, StringComparison.OrdinalIgnoreCase) && tag.Value.ValueKind == JsonValueKind.String)
                {
                    return tag.Value.GetString();
                }
            }
        }

        return null;
    }

    private static string? ReadLanguageTag(JsonElement stream)
    {
        if (!stream.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var tag in tags.EnumerateObject())
        {
            if (string.Equals(tag.Name, "language", StringComparison.OrdinalIgnoreCase)
                && tag.Value.ValueKind == JsonValueKind.String)
            {
                var value = tag.Value.GetString()?.Trim();
                return string.IsNullOrEmpty(value) ? null : value.ToLowerInvariant();
            }
        }

        return null;
    }

    private static int ReadChannels(JsonElement stream) =>
        stream.TryGetProperty("channels", out var channels) && channels.TryGetInt32(out var value)
            ? value
            : 0;

    private static int ReadSampleRate(JsonElement stream) =>
        stream.TryGetProperty("sample_rate", out var sampleRate)
            && sampleRate.ValueKind == JsonValueKind.String
            && int.TryParse(sampleRate.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;

    private static string? FirstLine(string value) =>
        value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
}
