using Optimisarr.Core.Domain;

namespace Optimisarr.Core.Rules;

/// <summary>
/// The probed facts about a media file that drive an eligibility decision. A pure
/// input record so <see cref="CandidateEvaluator"/> can be tested without a
/// database or live ffprobe.
/// </summary>
public sealed record MediaProperties(
    string? Container,
    string? VideoCodec,
    int? Width,
    int? Height,
    long SizeBytes,
    bool IsHdr,
    string RelativePath,
    string? OptimisedMarker = null,
    MediaKind Kind = MediaKind.Video,
    string? AudioCodec = null,
    int? AudioBitrateKbps = null,
    int? FrameCount = null,
    double? DurationSeconds = null,
    bool IsDolbyVision = false,
    string? PixelFormat = null,
    int? BitsPerRawSample = null,
    int AttachedPictureCount = 0,
    int SubtitleTrackCount = 0,
    int MaxAudioChannels = 0,
    // Per-track audio language tags in stream order; null when the probe predates
    // language capture, so language rules stay conservative.
    IReadOnlyList<string?>? AudioLanguages = null,
    // Per-track subtitle language tags in stream order; null when the probe predates
    // subtitle-language capture, so the kept-subtitles rule stays conservative.
    IReadOnlyList<string?>? SubtitleLanguages = null,
    // How many names point at this file's inode. One means only the library's own entry; more
    // means another location shares the exact bytes and would see any replacement. Null when it
    // could not be read, including every file probed before the count was captured.
    int? HardLinkCount = null,
    // ffprobe's field order for the primary video; see VideoFieldOrder. Null until probed for it.
    string? FieldOrder = null)
{
    /// <summary>All inventory audio codec names; this summary does not prove per-track identity.</summary>
    public string? AudioCodecSummary { get; init; }

    /// <summary>Why the file's tags would not survive a trim without converting it; see <see cref="Queue.TrimOnlyTags"/>.</summary>
    public string? TrimOnlyTagRefusal { get; init; }

    /// <summary>
    /// Why an MP4-family video's own tags and cover art cannot be copied into a new file, or null; see
    /// <see cref="Queue.Mp4MovieTagCarryOver.Refusal"/>. Null too when the file was probed before this was read.
    /// </summary>
    public string? Mp4TagRefusal { get; init; }

    /// <summary>
    /// Each audio track's size in bytes, in the same order as <see cref="AudioLanguages"/>; an entry
    /// is null when the track reports neither a size nor a bitrate. Null when the probe predates
    /// track sizes. See <see cref="TrackRemovalSaving"/>.
    /// </summary>
    public IReadOnlyList<long?>? AudioTrackBytes { get; init; }

    /// <summary>Each subtitle track's size in bytes, as <see cref="AudioTrackBytes"/>.</summary>
    public IReadOnlyList<long?>? SubtitleTrackBytes { get; init; }
}
