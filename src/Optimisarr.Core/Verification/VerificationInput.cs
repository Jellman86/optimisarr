using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;

namespace Optimisarr.Core.Verification;

/// <summary>
/// Everything the pure <see cref="VerificationEvaluator"/> needs to judge a
/// converted output: the outcome of the full-decode health check, the output's
/// own ffprobe result, and the original's properties to compare against. The
/// composition layer gathers these by running ffmpeg/ffprobe; the evaluation
/// itself stays pure and deterministic.
/// </summary>
public sealed record VerificationInput(
    bool DecodeSucceeded,
    string? DecodeError,
    int DecodeErrorCount,
    bool OutputProbeSucceeded,
    string? OutputProbeError,
    string? OutputVideoCodec,
    long OriginalSizeBytes,
    long OutputSizeBytes,
    double? OriginalDurationSeconds,
    double? OutputDurationSeconds,
    int OriginalAudioTrackCount,
    int OutputAudioTrackCount,
    int OriginalSubtitleTrackCount,
    int OutputSubtitleTrackCount,
    bool OriginalIsHdr = false,
    bool OutputIsHdr = false,
    bool HdrConvertedToSdr = false,
    int OriginalMaxAudioChannels = 0,
    int OutputMaxAudioChannels = 0,
    int OriginalMaxAudioSampleRate = 0,
    int OutputMaxAudioSampleRate = 0,
    bool QualityMeasured = false,
    string? QualityError = null,
    QualityScores? QualityScores = null,
    bool LoudnessMeasured = false,
    string? LoudnessError = null,
    double? OriginalLoudnessLufs = null,
    double? OutputLoudnessLufs = null,
    bool TruePeakMeasured = false,
    string? TruePeakError = null,
    double? OriginalTruePeakDbtp = null,
    double? OutputTruePeakDbtp = null,
    string? OriginalColorPrimaries = null,
    string? OutputColorPrimaries = null,
    string? OriginalColorTransfer = null,
    string? OutputColorTransfer = null,
    string? OriginalColorSpace = null,
    string? OutputColorSpace = null,
    string? OriginalColorRange = null,
    string? OutputColorRange = null,
    double? OriginalVideoStartSeconds = null,
    double? OriginalAudioStartSeconds = null,
    double? OriginalVideoFirstPacketSeconds = null,
    double? OriginalAudioFirstPacketSeconds = null,
    double? OutputVideoStartSeconds = null,
    double? OutputAudioStartSeconds = null,
    bool TimestampsMeasured = false,
    int NonMonotonicTimestampCount = 0,
    string? TimestampRegressionDetail = null,
    double? OutputLastPresentationSeconds = null,
    bool OriginalTimestampsMeasured = false,
    double? OriginalLastPresentationSeconds = null,
    // The primary audio endpoint provides the meaningful comparison for detecting a source whose
    // picture genuinely ends early. Container duration is excluded because subtitles, chapters,
    // and attachments may legitimately continue beyond the programme.
    double? OriginalAudioLastPresentationSeconds = null,
    MediaKind Kind = MediaKind.Video,
    bool AudioReencoded = false,
    bool AudioDownmixed = false,
    // How many audio tracks the kept-languages rule removed on purpose; the retention
    // gate expects exactly that many fewer, never zero audio when the original had any.
    int AudioTracksRemoved = 0,
    int? OriginalWidth = null,
    int? OriginalHeight = null,
    int? OutputWidth = null,
    int? OutputHeight = null,
    // The size the encode was told to produce, when it was told to produce one. With these set the
    // structure gate checks the output against the intent rather than against the source; without
    // them it requires the source size, as it always has. Only meaningful for a re-encoded stream.
    int? ExpectedWidth = null,
    int? ExpectedHeight = null,
    // The output must keep the source's pixel shape. Neither the size check nor VMAF notices a
    // stored-size output whose pixels became square, though it would play squashed.
    bool RequirePixelShapeRetained = false,
    SampleAspectRatio? OriginalPixelAspect = null,
    SampleAspectRatio? OutputPixelAspect = null,
    // The rate a frame-rate cap told the encode to produce, and the rate the output actually has.
    // With an expectation set the structure gate holds the output to it; without one the frame
    // rate is not judged, as it never was. Only meaningful for a re-encoded stream.
    double? ExpectedFrameRate = null,
    double? OutputFrameRate = null,
    bool ImageQualityMeasured = false,
    string? ImageQualityError = null,
    double? ImageSsim = null,
    bool ImageDownscaleRequested = false,
    bool ImageMetadataMeasured = false,
    string? ImageMetadataError = null,
    bool OriginalHasIccProfile = false,
    bool OutputHasIccProfile = false,
    bool OriginalHasExif = false,
    bool OutputHasExif = false,
    bool VideoReencoded = true,
    int OriginalAttachedPictureCount = 0,
    int OutputAttachedPictureCount = 0,
    IReadOnlyDictionary<string, string>? OriginalFormatTags = null,
    IReadOnlyDictionary<string, string>? OutputFormatTags = null,
    string? OriginalVideoCodec = null,
    string? ExpectedVideoCodec = null,
    string? OriginalPixelFormat = null,
    string? OutputPixelFormat = null,
    int? OriginalBitsPerRawSample = null,
    int? OutputBitsPerRawSample = null,
    string? OriginalVideoProfile = null,
    string? OutputVideoProfile = null,
    // How many subtitle tracks the kept-languages rule removed on purpose; the retention
    // gate then expects exactly that many fewer, regardless of the policy's subtitle flag.
    int SubtitleTracksRemoved = 0,
    // A track-cleanup job promises the container type is untouched; both values are the
    // probes' format_name so a silent remux fails verification.
    bool RequireContainerUnchanged = false,
    string? OriginalContainer = null,
    string? OutputContainer = null,
    // Positional language identities expected after an intentional removal. Known languages must
    // survive at the same retained position; unknown values remain protected by the exact count
    // gate because their identity cannot be proved safely.
    IReadOnlyList<string?>? ExpectedAudioLanguages = null,
    IReadOnlyList<string?>? OutputAudioLanguages = null,
    IReadOnlyList<string?>? ExpectedSubtitleLanguages = null,
    IReadOnlyList<string?>? OutputSubtitleLanguages = null,
    IReadOnlyList<string?>? ExpectedAudioCodecs = null,
    IReadOnlyList<string?>? OutputAudioCodecs = null,
    bool SourceTimelineIndeterminate = false,
    string? ExpectedAudioCodec = null,
    bool RequireVideoFrameRetention = false,
    int? OriginalDecodedFrameCount = null,
    int? OutputDecodedFrameCount = null,
    bool OriginalTruePeakIsSilent = false,
    bool OutputTruePeakIsSilent = false,
    // A music file trimmed of silence at its start and end: the length to expect, and the silence
    // the output was measured to start and end with. Null when nothing was trimmed.
    Optimisarr.Core.Queue.AudioTrimPlan? SilenceTrim = null,
    Optimisarr.Core.Queue.TrimmedEdges? OutputEdgeSilence = null,
    // A music file only trimmed, keeping its format: what proves the audio between the cuts is
    // the source's own. Null for every other job; a trim-only job always sets it.
    KeptAudioEvidence? KeptAudio = null,
    // The same job's tags, source and output, read natively. Null for every other job; a trim-only
    // job always sets it.
    TagsKeptEvidence? TagsKept = null,
    // A music file written as MP4 (M4A): its tag atoms, and its source's when that is MP4 too, read
    // natively. ffprobe reads QuickTime keys and iTunes atoms alike, while most music software reads
    // only iTunes atoms. Null for every other job.
    Mp4TagEvidence? Mp4Tags = null,
    // An MP4-family video's tags and the source's, read natively, when the source's own were copied
    // into it after the encode. Null for every other job.
    Mp4MovieTagEvidence? MovieTags = null,
    // Whether the source is Dolby Vision, by its own probe or by the library's record of it, and the
    // configuration record each file carries. A copied video stream must keep the source's record.
    bool OriginalIsDolbyVision = false,
    DolbyVisionConfiguration? OriginalDolbyVision = null,
    DolbyVisionConfiguration? OutputDolbyVision = null,
    // Which machine measured VMAF ("Server" or "Worker"). Null when nothing did.
    string? QualityMeasurementLocation = null);
