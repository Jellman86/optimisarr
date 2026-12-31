using Optimisarr.Core.Tools;
using System.Diagnostics;
using Optimisarr.Api.Library;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;

namespace Optimisarr.Api.Queue;

/// <summary>The properties of the original file a converted output is judged against.</summary>
/// <summary>
/// A VMAF measurement made by a remote worker that verification may use instead of its own,
/// already parsed and pooled here and already bound to the delivered bytes. Verification treats it
/// as it would its own measurement: every other gate still runs.
/// </summary>
public sealed record RemoteQuality(QualityResult Result, string Sampling);

public sealed record OriginalSnapshot(
    string Path,
    long SizeBytes,
    double? DurationSeconds,
    int AudioTrackCount,
    int SubtitleTrackCount,
    bool IsHdr,
    bool HdrConvertedToSdr,
    MediaKind Kind = MediaKind.Video,
    bool AudioReencoded = false,
    bool AudioDownmixed = false,
    bool ImageDownscaleRequested = false,
    bool VideoReencoded = true,
    string? ExpectedVideoCodec = null,
    // The size the encode intended to produce, when a downscale applied. Null means "the source
    // size", which is what the structure gate has always required.
    int? ExpectedWidth = null,
    int? ExpectedHeight = null,
    // The crop the encode applied, so the quality reference is cropped identically. Null means
    // the full frame was encoded.
    Optimisarr.Core.Queue.CropRect? Crop = null,
    // How the encode thinned its frames under a frame-rate cap, so the quality reference is
    // decimated identically and the judged frames are the kept frames. Null keeps the source rate.
    Optimisarr.Core.Queue.FrameRateDecimation? FrameRate = null,
    // The encode deinterlaced, so the quality reference is deinterlaced identically.
    bool Deinterlaced = false,
    // The encode reduced noise, so the quality reference is cleaned identically.
    Optimisarr.Core.Queue.NoiseReduction Denoised = Optimisarr.Core.Queue.NoiseReduction.Off,
    // Audio-relative indexes the kept-languages rule removed on purpose; verification expects
    // exactly those tracks gone and judges channel/sample-rate fidelity against the kept ones.
    IReadOnlyList<int>? RemovedAudioStreamIndexes = null,
    // Subtitle-relative indexes the kept-languages rule removed on purpose; verification
    // expects exactly those tracks gone (and, unlike audio, tolerates zero remaining).
    IReadOnlyList<int>? RemovedSubtitleStreamIndexes = null,
    // True for a track-cleanup job, whose promise includes an unchanged container type.
    bool ContainerMustMatch = false,
    string? ExpectedAudioCodec = null,
    // The encode applies an audio filter chain, which a sampled downmix reference cannot reproduce.
    bool AudioFiltered = false,
    // Frozen with a prepared job. Absent in pre-v1 snapshots, which retain legacy scoring.
    string? VmafModel = null,
    // The output must keep the source's pixel shape. Set for super-resolution, whose engine drops it.
    bool PixelShapeMustMatch = false,
    // The silence the encode trimmed from a music file's start and end, with the level that counted
    // as silence, so verification expects the shorter length and checks where the cut fell.
    Optimisarr.Core.Queue.AudioTrimPlan? SilenceTrim = null,
    // A music file that kept its format and was only trimmed, so verification also proves the
    // audio between the cuts is the source's own.
    Optimisarr.Core.Queue.AudioTrimOnlyPlan? AudioTrimOnly = null,
    // The library recorded the original as Dolby Vision, so a copied video stream must keep its
    // configuration even if a fresh probe of the original no longer shows one.
    bool IsDolbyVision = false,
    // The source's own tags and cover art were copied into the output on this server after the encode
    // (#598), so verification reads both files' tags as boxes, and probes a worker's output itself.
    bool SourceMp4TagsCopied = false);

/// <summary>A completed verification: the report plus the measured output size.</summary>
public sealed record VerificationOutcome(
    VerificationReport Report,
    long OutputSizeBytes,
    string? VmafSampling = null,
    double ReferenceStartSeconds = 0,
    long? SourceSizeBytes = null);

/// <summary>The disposable clip window used to build a preview or calibration reference.</summary>
public sealed record VerificationClip(
    int Seconds,
    int? StartSeconds,
    string ReferencePath,
    bool RetainReference = false,
    bool VideoOnly = false)
{
    public double ExpectedDuration(double? sourceDurationSeconds) => sourceDurationSeconds is > 0
        ? Math.Min(Seconds, Math.Max(0, sourceDurationSeconds.Value - (StartSeconds ?? 0)))
        : Seconds;
}

/// <summary>The caller proves ownership before requesting cleanup of a disposable reference.</summary>
public sealed record VerificationScratchCallbacks(Action<string> Capture, Func<string, Task<bool>> DeleteAsync);

internal static class VerificationClipLifecycle
{
    public static bool DeleteReferenceAfterVerification(VerificationClip clip) =>
        !clip.RetainReference;
}

/// <summary>
/// Gathers the real-world evidence a converted output is healthy — a full software
/// decode and an ffprobe of the output — then hands it to the pure
/// <see cref="VerificationEvaluator"/>. This is the only place verification touches
/// the filesystem or FFmpeg; the judgement itself stays pure and testable.
/// </summary>
public sealed class VerificationService(
    MediaProbeService probe,
    DecodeHealthCheck decode,
    TimestampIntegrityCheck timestamps,
    ReferenceFrameAlignmentProbe referenceAlignment,
    QualityScoreService quality,
    LoudnessService loudness,
    ImageQualityService imageQuality,
    ImageMetadataService imageMetadata,
    TranscodeOptions transcodeOptions,
    VmafShadowService? shadow = null,
    AudioQualityObservationService? audioQuality = null,
    SoundtrackQualityObservationService? soundtrackQuality = null,
    ImagePerceptualObservationService? imagePerceptualQuality = null,
    SilenceDetectService? silence = null,
    KeptAudioComparisonService? keptAudio = null,
    MusicTagService? musicTags = null)
{
    /// <summary>Settable so tests cover the large-server path on any machine.</summary>
    internal int ProcessorCount { get; init; } = Environment.ProcessorCount;

    public async Task<VerificationOutcome> VerifyAsync(
        OriginalSnapshot original,
        string outputPath,
        VerificationPolicy policy,
        CancellationToken cancellationToken,
        VerificationClip? clip = null,
        IProgress<double>? qualityProgress = null,
        VmafAcceleration vmafAcceleration = VmafAcceleration.None,
        RemoteQuality? remoteQuality = null,
        RemoteVerificationEvidence? remoteEvidence = null,
        VerificationScratchCallbacks? scratch = null)
    {
        if (remoteEvidence is not null)
        {
            var objections = RemoteVerificationEvidenceValidator.ValidateMeasurements(remoteEvidence,
                policy.AudioLoudnessGateEnabled || policy.AudioClippingGateEnabled, original.Kind,
                original.Kind == MediaKind.Video && original.FrameRate is null,
                original.Kind == MediaKind.Image ? new(policy.ImageQualityGateEnabled, policy.ImageMetadataGateEnabled,
                    policy.RequiresImagePerceptualQuality(original.Kind)) : null);
            if (objections.Count > 0)
                throw new InvalidOperationException("Sidecar-only verification evidence is incomplete; server fallback is disabled. "
                    + string.Join(" ", objections));
        }
        if (remoteEvidence is not null && original.Kind is not (MediaKind.Video or MediaKind.Audio or MediaKind.Image))
            throw new InvalidOperationException("This sidecar verification contract does not support this media kind.");
        if (remoteEvidence is not null && clip is not null)
            throw new InvalidOperationException("Sidecar-only verification does not accept disposable reference clips.");
        if (remoteEvidence is not null && policy.RequiresVmaf(original.Kind, original.VideoReencoded) && remoteQuality is null)
            throw new InvalidOperationException("Sidecar-only verification requires complete worker VMAF evidence; server fallback is disabled.");
        if (clip is not null) ValidateReferenceDestination(original.Path, outputPath, clip.ReferencePath);
        var preparedReference = clip is null
            ? new PreparedReference(original, 0)
            : await CreateReferenceClipAsync(original, clip, cancellationToken, scratch?.Capture);
        var reference = preparedReference.Snapshot;

        try
        {
            var requirePictureRetention = clip is null && reference.Kind == MediaKind.Video && reference.FrameRate is null;
            var countSourceEarly = remoteEvidence is null && requirePictureRetention
                && FramePairing.CountsSourceDuringDecodeHealth(ProcessorCount);
            var (decodeResult, earlySourceFrames) = countSourceEarly
                ? await CheckDecodeWhileCountingSourceAsync(
                    token => decode.CheckAsync(outputPath, token),
                    token => timestamps.CountDecodedFramesAsync(reference.Path, token),
                    cancellationToken)
                : (remoteEvidence?.Decode ?? await decode.CheckAsync(outputPath, cancellationToken), null);
            // Once a local candidate has failed full decode, no further full-file scans can make
            // it replaceable. Keep already-supplied sidecar evidence for diagnosis, but do not
            // read both large files repeatedly after an AV1 parser error on the server.
            var inspectFullFile = decodeResult.Healthy || remoteEvidence is not null;
            // Collect sorted video packet PTS during the existing timestamp pass only when local
            // sampled clip-VMAF can actually seek (non-HDR, non-decimated, non-temporal-filtered
            // .mkv pair longer than the sampled-window threshold), avoiding allocations and extra
            // work on obviously ineligible jobs (#671).
            var collectCandidateVideoTimestamps = remoteEvidence is null
                && remoteQuality is null
                && clip is null
                && reference.Kind == MediaKind.Video
                && policy.RequiresVmaf(reference.Kind, reference.VideoReencoded)
                && policy.ClipVmafEnabled
                && !reference.IsHdr
                && !reference.HdrConvertedToSdr
                && !reference.IsDolbyVision
                && !reference.Deinterlaced
                && reference.Denoised == Optimisarr.Core.Queue.NoiseReduction.Off
                && reference.FrameRate is null
                && (reference.DurationSeconds is not { } knownDuration || knownDuration > VmafWindowPlanner.MinimumSampledDurationSeconds)
                && string.Equals(Path.GetExtension(reference.Path), ".mkv", StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetExtension(outputPath), ".mkv", StringComparison.OrdinalIgnoreCase);
            // Strict audio evidence has its own packet scan; legacy local audio keeps its existing path.
            var timestampResult = (reference.Kind == MediaKind.Audio ? remoteEvidence?.CandidateAudio : remoteEvidence?.CandidateVideo) ?? (!inspectFullFile || reference.Kind != MediaKind.Video
                ? TimestampCheckResult.NotMeasured
                : await timestamps.CheckAsync(outputPath, collectCandidateVideoTimestamps, cancellationToken));
            // A worker probed the file it delivered; this server has since changed its tags and cover art.
            var outputProbe = remoteEvidence is null || original.SourceMp4TagsCopied
                ? await probe.ProbeAsync(outputPath, cancellationToken)
                : MediaProbeService.Parse(remoteEvidence.CandidateProbe!);
            var outputSize = TryGetSize(outputPath);

            // A quick re-probe of the original (no decode) gives its audio shape so we can
            // catch a silent downmix or sample-rate drop in the output.
            var originalProbe = remoteEvidence is null
                ? await probe.ProbeAsync(reference.Path, cancellationToken)
                : MediaProbeService.Parse(remoteEvidence.SourceProbe!);
            var collectSourceVideoTimestamps = collectCandidateVideoTimestamps
                && timestampResult.SortedPresentationTimestamps is not null
                && originalProbe.Success
                && outputProbe.Success
                && VmafExactSeekPlan.IsMatroskaFile(reference.Path, originalProbe.Container)
                && VmafExactSeekPlan.IsMatroskaFile(outputPath, outputProbe.Container)
                && !originalProbe.IsHdr
                && !outputProbe.IsHdr
                && !originalProbe.IsDolbyVision
                && !outputProbe.IsDolbyVision
                && originalProbe.IsVariableFrameRate == false
                && outputProbe.IsVariableFrameRate == false
                && !VmafExactSeekPlan.IsExcludedVideoCodec(originalProbe.VideoCodec)
                && !VmafExactSeekPlan.IsExcludedVideoCodec(outputProbe.VideoCodec)
                && (originalProbe.DurationSeconds is not { } probedDuration || probedDuration > VmafWindowPlanner.MinimumSampledDurationSeconds);
            // A container can continue long after a damaged picture stream. Read the original's
            // actual packet endpoint for normal jobs so tail verification compares video with
            // video and can report source corruption separately. Disposable clips have their own
            // deliberately bounded/reference-offset timeline, so keep their established checks.
            var originalTimestampResult = remoteEvidence?.SourceVideo ?? (inspectFullFile && reference.Kind == MediaKind.Video && clip is null
                ? await timestamps.CheckSourceAsync(reference.Path, collectSourceVideoTimestamps, cancellationToken)
                : TimestampCheckResult.NotMeasured);
            var originalAudioTimestampResult = remoteEvidence?.SourceAudio ?? (inspectFullFile && reference.Kind == MediaKind.Video
                && originalProbe.AudioTrackCount > 0
                && clip is null
                    ? await timestamps.CheckPrimaryAudioAsync(reference.Path, cancellationToken)
                    : TimestampCheckResult.NotMeasured);
            bool SourceTimelineIndeterminate(TimestampCheckResult source) =>
                SourceTimelineAssessment.IsIndeterminate(
                    source.LastPresentationSeconds is { } sourceEnd
                        ? Math.Max(0, sourceEnd - (originalProbe.VideoStartSeconds ?? 0)) : null,
                    originalAudioTimestampResult.LastPresentationSeconds is { } audioEnd
                        ? Math.Max(0, audioEnd - (originalProbe.AudioStartSeconds ?? 0)) : null,
                    timestampResult.LastPresentationSeconds is { } outputEnd
                        ? Math.Max(0, outputEnd - (outputProbe.VideoStartSeconds ?? 0)) : null,
                    originalProbe.VideoDurationSeconds);

            // A short source packet read may be transient even when it is only several percent
            // short. Confirm it once before classifying the unchanged original; the scan is not
            // repeated for normally aligned sources or on queue polls and worker claims.
            if (remoteEvidence is null && SourceTimelineAssessment.NeedsConfirmation(
                    originalTimestampResult.LastPresentationSeconds is { } videoEnd
                        ? Math.Max(0, videoEnd - (originalProbe.VideoStartSeconds ?? 0)) : null,
                    originalAudioTimestampResult.LastPresentationSeconds is { } audioEnd
                        ? Math.Max(0, audioEnd - (originalProbe.AudioStartSeconds ?? 0)) : null))
            {
                var rechecked = await timestamps.CheckSourceAsync(reference.Path, collectSourceVideoTimestamps, cancellationToken);
                if (rechecked.Measured && rechecked.LastPresentationSeconds is not null)
                {
                    originalTimestampResult = rechecked;
                }
            }
            var sourceTimelineIndeterminate = SourceTimelineIndeterminate(originalTimestampResult);
            var referenceVideoDuration = reference.Kind == MediaKind.Audio && remoteEvidence is not null
                ? Math.Max(0, remoteEvidence.SourceAudio!.LastPresentationSeconds!.Value - (originalProbe.AudioStartSeconds ?? 0))
                : ReferenceVideoDurationForVerification(
                originalProbe,
                sourceTimelineIndeterminate ? TimestampCheckResult.NotMeasured : originalTimestampResult,
                reference.DurationSeconds,
                clip is not null && reference.Kind == MediaKind.Video ? clip.ExpectedDuration(original.DurationSeconds) : null);

            // When the job removed tracks by language, the audio the output promised to retain
            // is the kept tracks — so channel/sample-rate expectations come from those, not from
            // a removed track (e.g. dropping a foreign 7.1 track must not excuse downmixing the
            // kept one, and must not demand 8 channels the output was never meant to have).
            var keptAudioTracks = KeptAudioTracks(originalProbe, reference.RemovedAudioStreamIndexes);
            int? sourceDecodedFrames = remoteEvidence?.SourceDecodedFrameCount;
            int? candidateDecodedFrames = remoteEvidence?.CandidateDecodedFrameCount;
            if (remoteEvidence is null && requirePictureRetention && inspectFullFile)
            {
                // The health check has already decoded every picture in the output on the CPU, so a
                // total that matches the source's is the output's count. Anything else is settled by
                // counting the output separately, so a different way of counting never fails a job.
                // A total that differs is recounted on the CPU: a GPU must not overrule two CPU decodes.
                if (countSourceEarly || decodeResult.DecodedFrameCount is not null)
                {
                    sourceDecodedFrames = countSourceEarly
                        ? earlySourceFrames
                        : await timestamps.CountDecodedFramesAsync(reference.Path, cancellationToken);
                    candidateDecodedFrames = FramePairing.Applies(sourceDecodedFrames, decodeResult.DecodedFrameCount)
                        ? decodeResult.DecodedFrameCount
                        : await timestamps.CountCandidateDecodedFramesAsync(outputPath,
                            decodeResult.DecodedFrameCount is null ? vmafAcceleration : VmafAcceleration.None,
                            cancellationToken);
                }
                else
                {
                    (sourceDecodedFrames, candidateDecodedFrames) = await timestamps.CountSourceAndCandidateAsync(
                        reference.Path, outputPath, vmafAcceleration, cancellationToken);
                }
            }

            // VMAF is expensive (a second full decode of both files), so run it only for
            // video that was actually re-encoded. Remuxes preserve the encoded frames, while
            // audio and image jobs have their own applicable verification gates.
            QualityResult? qualityResult = null;
            string? vmafSampling = null;
            string? vmafLocation = null;
            if (!decodeResult.Healthy && policy.RequiresVmaf(reference.Kind, reference.VideoReencoded))
            {
                // A corrupt candidate cannot earn a meaningful VMAF verdict. In particular, an
                // AV1 parser failure must not launch more full-file decoders against the bad file.
                qualityResult = QualityResult.Failed("Skipped because the candidate failed decode health.");
            }
            else if (remoteQuality is not null && policy.RequiresVmaf(reference.Kind, reference.VideoReencoded))
            {
                // The server has already bound the worker's measurement to this lease and both files.
                qualityResult = remoteQuality.Result;
                vmafLocation = "Worker";
                vmafSampling = $"{remoteQuality.Sampling}, measured by the worker";
                qualityProgress?.Report(1);
            }
            else if (policy.RequiresVmaf(reference.Kind, reference.VideoReencoded))
            {
                vmafLocation = "Server";
                var windows = clip is null && referenceVideoDuration is { } total
                    ? VmafWindowPlanner.Plan(total, policy.ClipVmafEnabled)
                    : [VmafWindow.Full];
                vmafSampling = windows.Count == 1 && windows[0] == VmafWindow.Full
                    ? "Full file"
                    : "Three 40-second samples (early, middle and late)";

                var pairDecodedFrames = clip is null && reference.FrameRate is null
                    && FramePairing.Applies(
                        sourceDecodedFrames, candidateDecodedFrames);
                var exactSeekPlan = pairDecodedFrames
                    && !sourceTimelineIndeterminate
                    && windows.Any(window => window.DurationSeconds is > 0)
                    ? VmafExactSeekPlan.TryCreate(new VmafExactSeekEligibilityInput(
                        SourcePath: reference.Path,
                        CandidatePath: outputPath,
                        SourceContainer: originalProbe.Container,
                        CandidateContainer: outputProbe.Container,
                        SourceVideoCodec: originalProbe.VideoCodec,
                        CandidateVideoCodec: outputProbe.VideoCodec,
                        SourceIsHdr: reference.IsHdr || originalProbe.IsHdr,
                        CandidateIsHdr: outputProbe.IsHdr,
                        HdrConvertedToSdr: reference.HdrConvertedToSdr,
                        SourceIsDolbyVision: reference.IsDolbyVision || originalProbe.IsDolbyVision,
                        CandidateIsDolbyVision: outputProbe.IsDolbyVision,
                        SourceIsVariableFrameRate: originalProbe.IsVariableFrameRate,
                        CandidateIsVariableFrameRate: outputProbe.IsVariableFrameRate,
                        ReferenceFrameRate: originalProbe.VideoFrameRate,
                        CandidateFrameRate: outputProbe.VideoFrameRate,
                        SourceDecodedFrameCount: sourceDecodedFrames,
                        CandidateDecodedFrameCount: candidateDecodedFrames,
                        SourceTimestampsMeasured: originalTimestampResult.Measured,
                        CandidateTimestampsMeasured: timestampResult.Measured,
                        SourceNonMonotonicTimestampCount: originalTimestampResult.NonMonotonicCount,
                        CandidateNonMonotonicTimestampCount: timestampResult.NonMonotonicCount,
                        SourceSortedPresentationTimestamps: originalTimestampResult.SortedPresentationTimestamps,
                        CandidateSortedPresentationTimestamps: timestampResult.SortedPresentationTimestamps,
                        ReferenceDeinterlace: reference.Deinterlaced,
                        ReferenceDenoise: reference.Denoised,
                        ReferenceDecimation: reference.FrameRate,
                        SourceProbeSucceeded: originalProbe.Success,
                        CandidateProbeSucceeded: outputProbe.Success))
                    : null;
                var measurements = new List<QualityResult>(windows.Count);
                for (var index = 0; index < windows.Count; index++)
                {
                    var window = windows[index];
                    var progress = qualityProgress is null
                        ? null
                        : new WindowProgress(qualityProgress, index, windows.Count);
                    var exactWindowSeek = window.StartSeconds is { } startSeconds && window.DurationSeconds is { } durationSeconds
                        ? exactSeekPlan?.ForWindow(startSeconds, durationSeconds, referenceVideoDuration)
                        : null;
                    measurements.Add(await MeasureQualityAsync(
                        reference,
                        outputPath,
                        originalProbe,
                        outputProbe,
                        // A preview's stream-copied clip is not the file VMAF reads, so its
                        // container lead says nothing about the reference actually decoded.
                        clip is null ? QueueDispatcher.ContainerLeadSeconds(originalProbe) : null,
                        clip is null ? QueueDispatcher.ContainerLeadSeconds(outputProbe) : null,
                        quality,
                        // A preview's cheap stream-copy clip is suitable for duration/stream checks,
                        // but can retain keyframe pre-roll. VMAF decodes the full original from the
                        // exact preview start instead, keeping its frames aligned with the encode.
                        clip is null ? reference.Path : original.Path,
                        clip?.StartSeconds,
                        window.StartSeconds,
                        window.DurationSeconds,
                        referenceVideoDuration,
                        policy.VmafFrameSubsample,
                        vmafAcceleration,
                        policy,
                        // Equal frame counts mean frame k of the candidate is frame k of the
                        // source, whatever its timestamps say. A capped encode thins its
                        // reference by its own index rule and keeps the timestamp path.
                        pairDecodedFrames,
                        pairDecodedFrames ? sourceDecodedFrames : null,
                        exactWindowSeek,
                        progress,
                        cancellationToken));
                }

                qualityResult = QualityScoreAggregator.Combine(measurements, vmafSampling);
            }

            // The image SSIM gate is the still-image counterpart of VMAF: measure it only for an
            // image job when enabled (the safe default), since it runs an extra ffmpeg pass.
            var imageQualityResult = policy.ImageQualityGateEnabled && reference.Kind == MediaKind.Image
                ? remoteEvidence is not null ? remoteEvidence.Image!.Ssim : await imageQuality.MeasureAsync(
                    reference.Path,
                    outputPath,
                    new ImageQualityMeasurementContext(
                        originalProbe.Width ?? 0,
                        originalProbe.Height ?? 0,
                        Optimisarr.Core.Rules.ImageSafety.MayContainAlpha(originalProbe.PixelFormat),
                        originalProbe.TileGridStreamGroupIndex),
                    cancellationToken)
                : null;

            // The EXIF/ICC-retention gate reads both files' metadata with exiftool; image-only and
            // enabled by default, since it spawns two extra processes.
            ImageMetadataResult? originalMetadata = null;
            ImageMetadataResult? outputMetadata = null;
            if (policy.ImageMetadataGateEnabled && reference.Kind == MediaKind.Image)
            {
                originalMetadata = remoteEvidence is not null ? remoteEvidence.Image!.SourceMetadata
                    : await imageMetadata.ReadAsync(reference.Path, cancellationToken);
                outputMetadata = remoteEvidence is not null ? remoteEvidence.Image!.CandidateMetadata
                    : await imageMetadata.ReadAsync(outputPath, cancellationToken);
            }

            var imageMetadataMeasured = originalMetadata is { Measured: true } && outputMetadata is { Measured: true };

            // The loudness and clipping gates share one ebur128 decode of each file, so the
            // measurement runs when either is enabled; both are opt-in for the extra passes.
            LoudnessResult? originalLoudness = null;
            LoudnessResult? outputLoudness = null;
            if (inspectFullFile && reference.Kind != MediaKind.Image && (policy.AudioLoudnessGateEnabled || policy.AudioClippingGateEnabled))
            {
                originalLoudness = remoteEvidence?.SourceLoudness ?? await loudness.MeasureAsync(reference.Path, cancellationToken);
                outputLoudness = remoteEvidence?.CandidateLoudness ?? await loudness.MeasureAsync(outputPath, cancellationToken);
            }

            var loudnessMeasured = originalLoudness is { Measured: true } && outputLoudness is { Measured: true };
            var loudnessError = originalLoudness?.Error ?? outputLoudness?.Error;

            var truePeakMeasured = loudnessMeasured
                && originalLoudness?.HasTruePeak == true
                && outputLoudness?.HasTruePeak == true;
            var truePeakError = loudnessMeasured
                ? "ebur128 produced no true-peak reading."
                : loudnessError;

            var outputDuration = reference.Kind == MediaKind.Audio && remoteEvidence is not null
                ? Math.Max(0, remoteEvidence.CandidateAudio!.LastPresentationSeconds!.Value - (outputProbe.AudioStartSeconds ?? 0))
                : OutputDurationForVerification(outputProbe, reference.Kind, timestampResult);
            // Trimmed jobs never go to a worker, so this always measures the file here.
            var outputEdgeSilence = reference.SilenceTrim is { } trim && silence is not null && remoteEvidence is null
                ? await silence.MeasureEdgesAsync(outputPath, trim.ThresholdDb, cancellationToken)
                : null;
            // Missing evidence fails the check rather than skipping it.
            var keptAudioEvidence = reference.AudioTrimOnly is { } trimOnly
                ? reference.SilenceTrim is { } kept && keptAudio is not null && remoteEvidence is null && clip is null
                    ? await keptAudio.CompareAsync(reference.Path, outputPath, trimOnly.Method, kept, cancellationToken)
                    : new KeptAudioEvidence(trimOnly.Method)
                : null;
            // ffprobe shows a lost or rewritten tag the same as a kept one, so both files' tags are
            // read byte for byte. The source is the original itself: a trim-only job has no clip.
            var tagsKeptEvidence = reference.AudioTrimOnly is not null
                ? musicTags is not null && remoteEvidence is null && clip is null
                    ? new TagsKeptEvidence(
                        await musicTags.ReadAsync(reference.Path, cancellationToken),
                        await musicTags.ReadAsync(outputPath, cancellationToken))
                    : new TagsKeptEvidence(null, null)
                : null;
            // ffprobe reads QuickTime keys as readily as iTunes atoms, so an M4A's own atoms are read.
            // The source is the original, not a reference clip, whose tags FFmpeg wrote.
            var mp4TagEvidence = reference.Kind == MediaKind.Audio && Optimisarr.Core.Library.Mp4TagReader.IsMp4Family(outputPath)
                ? musicTags is null
                    ? new Mp4TagEvidence(null, null)
                    : new Mp4TagEvidence(
                        Optimisarr.Core.Library.Mp4TagReader.IsMp4Family(original.Path) ? await musicTags.ReadMp4Async(original.Path, cancellationToken) : null,
                        await musicTags.ReadMp4Async(outputPath, cancellationToken),
                        originalProbe.TagLanguage)
                : null;

            // ffprobe reads FFmpeg's rewritten copy of a video's tags as readily as the source's own.
            var movieTagEvidence = original.SourceMp4TagsCopied && clip is null
                ? musicTags is null
                    ? new Mp4MovieTagEvidence(null, null)
                    : new Mp4MovieTagEvidence(
                        await musicTags.ReadMovieTagsAsync(original.Path, cancellationToken),
                        await musicTags.ReadMovieTagsAsync(outputPath, cancellationToken))
                : null;

            var input = new VerificationInput(
                DecodeSucceeded: decodeResult.Healthy,
                DecodeError: decodeResult.Error,
                DecodeErrorCount: decodeResult.ErrorCount,
                OutputProbeSucceeded: outputProbe.Success,
                OutputProbeError: outputProbe.Error,
                OutputVideoCodec: outputProbe.VideoCodec,
                OriginalSizeBytes: reference.SizeBytes,
                OutputSizeBytes: outputSize,
                OriginalDurationSeconds: referenceVideoDuration,
                OutputDurationSeconds: outputDuration,
                OriginalAudioTrackCount: reference.AudioTrackCount,
                OutputAudioTrackCount: outputProbe.AudioTrackCount,
                OriginalSubtitleTrackCount: reference.SubtitleTrackCount,
                OutputSubtitleTrackCount: outputProbe.SubtitleTrackCount,
                OriginalIsHdr: reference.IsHdr,
                OutputIsHdr: outputProbe.IsHdr,
                HdrConvertedToSdr: reference.HdrConvertedToSdr,
                OriginalMaxAudioChannels: keptAudioTracks.Count == 0
                    ? originalProbe.MaxAudioChannels
                    : keptAudioTracks.Max(track => track.Channels),
                OutputMaxAudioChannels: outputProbe.MaxAudioChannels,
                OriginalMaxAudioSampleRate: keptAudioTracks.Count == 0
                    ? originalProbe.MaxAudioSampleRate
                    : keptAudioTracks.Max(track => track.SampleRate),
                OutputMaxAudioSampleRate: outputProbe.MaxAudioSampleRate,
                QualityMeasured: qualityResult?.Measured ?? false,
                QualityError: qualityResult?.Error,
                QualityScores: qualityResult?.Scores,
                LoudnessMeasured: loudnessMeasured,
                LoudnessError: loudnessError,
                OriginalLoudnessLufs: originalLoudness?.IntegratedLufs,
                OutputLoudnessLufs: outputLoudness?.IntegratedLufs,
                TruePeakMeasured: truePeakMeasured,
                TruePeakError: truePeakError,
                OriginalTruePeakDbtp: originalLoudness?.TruePeakDbtp,
                OutputTruePeakDbtp: outputLoudness?.TruePeakDbtp,
                OriginalTruePeakIsSilent: originalLoudness?.TruePeakIsSilent ?? false,
                OutputTruePeakIsSilent: outputLoudness?.TruePeakIsSilent ?? false,
                OriginalColorPrimaries: originalProbe.ColorPrimaries,
                OutputColorPrimaries: outputProbe.ColorPrimaries,
                OriginalColorTransfer: originalProbe.ColorTransfer,
                OutputColorTransfer: outputProbe.ColorTransfer,
                OriginalColorSpace: originalProbe.ColorSpace,
                OutputColorSpace: outputProbe.ColorSpace,
                OriginalColorRange: originalProbe.ColorRange,
                OutputColorRange: outputProbe.ColorRange,
                OriginalVideoStartSeconds: originalProbe.VideoStartSeconds,
                OriginalAudioStartSeconds: originalProbe.AudioStartSeconds,
                OriginalVideoFirstPacketSeconds: originalTimestampResult.FirstPresentationSeconds,
                OriginalAudioFirstPacketSeconds: originalAudioTimestampResult.FirstPresentationSeconds,
                OutputVideoStartSeconds: outputProbe.VideoStartSeconds,
                OutputAudioStartSeconds: outputProbe.AudioStartSeconds,
                TimestampsMeasured: timestampResult.Measured,
                NonMonotonicTimestampCount: timestampResult.NonMonotonicCount,
                TimestampRegressionDetail: timestampResult.FirstRegressionDetail,
                OutputLastPresentationSeconds: timestampResult.LastPresentationSeconds,
                OriginalTimestampsMeasured: originalTimestampResult.Measured,
                OriginalLastPresentationSeconds: originalTimestampResult.LastPresentationSeconds,
                OriginalAudioLastPresentationSeconds: originalAudioTimestampResult.LastPresentationSeconds,
                SourceTimelineIndeterminate: sourceTimelineIndeterminate,
                Kind: reference.Kind,
                AudioReencoded: reference.AudioReencoded,
                AudioDownmixed: reference.AudioDownmixed,
                AudioTracksRemoved: reference.RemovedAudioStreamIndexes?.Count ?? 0,
                OriginalWidth: originalProbe.Width,
                OriginalHeight: originalProbe.Height,
                OutputWidth: outputProbe.Width,
                OutputHeight: outputProbe.Height,
                ExpectedWidth: reference.ExpectedWidth,
                ExpectedHeight: reference.ExpectedHeight,
                SilenceTrim: reference.SilenceTrim,
                OutputEdgeSilence: outputEdgeSilence,
                KeptAudio: keptAudioEvidence,
                TagsKept: tagsKeptEvidence,
                Mp4Tags: mp4TagEvidence,
                MovieTags: movieTagEvidence,
                RequirePixelShapeRetained: reference.PixelShapeMustMatch,
                OriginalPixelAspect: originalProbe.PixelAspect,
                OutputPixelAspect: outputProbe.PixelAspect,
                ExpectedFrameRate: reference.FrameRate?.TargetFps,
                OutputFrameRate: outputProbe.VideoFrameRate,
                ImageQualityMeasured: imageQualityResult?.Measured ?? false,
                ImageQualityError: imageQualityResult?.Error,
                ImageSsim: imageQualityResult?.Ssim,
                ImageDownscaleRequested: reference.ImageDownscaleRequested,
                ImageMetadataMeasured: imageMetadataMeasured,
                ImageMetadataError: originalMetadata?.Error ?? outputMetadata?.Error,
                OriginalHasIccProfile: originalMetadata?.Metadata.HasIccProfile ?? false,
                OutputHasIccProfile: outputMetadata?.Metadata.HasIccProfile ?? false,
                OriginalHasExif: originalMetadata?.Metadata.HasExif ?? false,
                OutputHasExif: outputMetadata?.Metadata.HasExif ?? false,
                VideoReencoded: reference.VideoReencoded,
                OriginalAttachedPictureCount: originalProbe.AttachedPictureCount,
                OutputAttachedPictureCount: outputProbe.AttachedPictureCount,
                OriginalFormatTags: originalProbe.FormatTags,
                OutputFormatTags: outputProbe.FormatTags,
                OriginalVideoCodec: originalProbe.VideoCodec,
                ExpectedVideoCodec: reference.ExpectedVideoCodec,
                OriginalPixelFormat: originalProbe.PixelFormat,
                OutputPixelFormat: outputProbe.PixelFormat,
                OriginalBitsPerRawSample: originalProbe.BitsPerRawSample,
                OutputBitsPerRawSample: outputProbe.BitsPerRawSample,
                OriginalVideoProfile: originalProbe.VideoProfile,
                OutputVideoProfile: outputProbe.VideoProfile,
                SubtitleTracksRemoved: reference.RemovedSubtitleStreamIndexes?.Count ?? 0,
                RequireContainerUnchanged: reference.ContainerMustMatch,
                OriginalIsDolbyVision: originalProbe.IsDolbyVision || reference.IsDolbyVision,
                OriginalDolbyVision: originalProbe.DolbyVision,
                OutputDolbyVision: outputProbe.DolbyVision,
                OriginalContainer: originalProbe.Container,
                OutputContainer: outputProbe.Container,
                ExpectedAudioLanguages: reference.RemovedAudioStreamIndexes is { Count: > 0 }
                    ? KeptLanguages(
                        originalProbe.AudioTracks.Select(track => track.Language).ToList(),
                        reference.RemovedAudioStreamIndexes)
                    : null,
                OutputAudioLanguages: reference.RemovedAudioStreamIndexes is { Count: > 0 }
                    ? outputProbe.AudioTracks.Select(track => track.Language).ToList()
                    : null,
                ExpectedSubtitleLanguages: reference.RemovedSubtitleStreamIndexes is { Count: > 0 }
                    ? KeptLanguages(originalProbe.SubtitleLanguages, reference.RemovedSubtitleStreamIndexes)
                    : null,
                OutputSubtitleLanguages: reference.RemovedSubtitleStreamIndexes is { Count: > 0 }
                    ? outputProbe.SubtitleLanguages
                    : null,
                ExpectedAudioCodecs: reference.ContainerMustMatch
                    ? KeptValues(
                        originalProbe.AudioTracks.Select(track => track.Codec).ToList(),
                        reference.RemovedAudioStreamIndexes)
                    : null,
                RequireVideoFrameRetention: requirePictureRetention,
                OriginalDecodedFrameCount: sourceDecodedFrames,
                OutputDecodedFrameCount: candidateDecodedFrames,
                ExpectedAudioCodec: reference.ExpectedAudioCodec,
                OutputAudioCodecs: reference.ContainerMustMatch || reference.Kind == MediaKind.Audio
                    ? outputProbe.AudioTracks.Select(track => track.Codec).ToList()
                    : null,
                QualityMeasurementLocation: vmafLocation);

            var report = VerificationEvaluator.Evaluate(input, policy);
            // Research runs only after the gate report has been evaluated. Its scores/errors never
            // enter VerificationInput, retries, adaptive quality selection or replacement decisions.
            var shadowSkip = clip is not null ? "Disposable previews and calibration clips are excluded."
                : reference.Kind != MediaKind.Video || !reference.VideoReencoded ? "Only re-encoded video is studied."
                : !decodeResult.Healthy ? "Candidate failed decode health."
                : qualityResult is not { Measured: true } ? "No authoritative baseline VMAF measurement is available."
                : !originalProbe.Success || !outputProbe.Success ? "Source or candidate probe is unavailable."
                : outputProbe.IsHdr ? "HDR candidates are outside this SDR study."
                : null;
            var depth = PixelFormatInfo.Parse(outputProbe.PixelFormat, outputProbe.BitsPerRawSample)?.BitDepth;
            var shadowContext = new QualityMeasurementContext(
                originalProbe.Width ?? 0, originalProbe.Height ?? 0, reference.IsHdr, reference.HdrConvertedToSdr,
                ReferenceDurationSeconds: referenceVideoDuration,
                ReferenceFrameRate: originalProbe.VideoFrameRate,
                ReferenceCrop: reference.Crop, ReferenceDecimation: reference.FrameRate, ReferenceDeinterlace: reference.Deinterlaced,
                ReferenceDenoise: reference.Denoised,
                ReferenceContainerLeadSeconds: QueueDispatcher.ContainerLeadSeconds(originalProbe),
                DistortedContainerLeadSeconds: QueueDispatcher.ContainerLeadSeconds(outputProbe),
                PairFramesByNumber: reference.FrameRate is null
                    && FramePairing.Applies(originalTimestampResult.PacketCount, timestampResult.PacketCount),
                // Placed by decoded pictures, never packets: the two can differ, and a window past
                // the last picture measures nothing. Without a decoded count it keeps the reported rate.
                ReferenceFrameCount: reference.FrameRate is null
                    && FramePairing.Applies(sourceDecodedFrames, candidateDecodedFrames)
                    ? sourceDecodedFrames : null,
                EncodedVideo: depth is { } bits && outputProbe.Width is { } width && outputProbe.Height is { } height
                    ? new(width, height, bits) : null,
                ReferenceVideoCodec: originalProbe.VideoCodec);
            if (shadow is not null)
                report = report with { ShadowVmaf = await shadow.ObserveAsync(
                    reference.Path, outputPath, shadowContext, shadowSkip, cancellationToken) };

            report = report with { AudioQuality = await (audioQuality ?? new AudioQualityObservationService(null)).ObserveAsync(
                policy.RequiresAudioQuality(reference.Kind), reference.Kind, decodeResult.Healthy, clip is not null,
                reference.Path, outputPath, remoteEvidence, cancellationToken) };
            report = AudioQualityGate.Apply(report, reference.Kind, policy, preview: clip is not null);
            report = report with { ImagePerceptualQuality = remoteEvidence is not null && reference.Kind == MediaKind.Image
                ? policy.RequiresImagePerceptualQuality(reference.Kind) ? remoteEvidence.Image!.Perceptual!.Assessment with { MeasurementLocation = "Worker" } : null
                : await (imagePerceptualQuality ?? new ImagePerceptualObservationService(null)).ObserveAsync(
                policy.RequiresImagePerceptualQuality(reference.Kind), reference.Kind, decodeResult.Healthy, clip is not null,
                remoteEvidence is not null, reference.Path, outputPath, cancellationToken) };
            report = ImagePerceptualQualityGate.Apply(report, reference.Kind, policy, clip is not null);
            if (reference.Kind == MediaKind.Video)
            {
                var soundtrackReencoded = reference.AudioReencoded && reference.AudioTrackCount > (reference.RemovedAudioStreamIndexes?.Count ?? 0);
                report = report with { SoundtrackQuality = await (soundtrackQuality ?? new SoundtrackQualityObservationService(null)).ObserveAsync(
                    policy.RequiresSoundtrackQuality(soundtrackReencoded), soundtrackReencoded, decodeResult.Healthy, clip is not null,
                    reference.Path, outputPath, originalProbe.RawJson ?? "", outputProbe.RawJson ?? "",
                    SoundtrackRequest(reference), remoteEvidence, cancellationToken) };
                report = SoundtrackQualityGate.Apply(report, policy, soundtrackReencoded, preview: clip is not null);
            }

            return new VerificationOutcome(
                report,
                outputSize,
                vmafSampling,
                preparedReference.PresentationOffsetSeconds,
                reference.SizeBytes);
        }
        finally
        {
            if (clip is not null && VerificationClipLifecycle.DeleteReferenceAfterVerification(clip) && scratch is not null)
            {
                await scratch.DeleteAsync(reference.Path);
            }
        }
    }

    // The original's audio tracks minus the ones the job removed on purpose. Falls back to
    // every track when nothing was removed (or the probe saw no audio, e.g. an unreadable
    // original — the aggregate fields then keep their existing conservative behaviour).
    /// <summary>What the soundtrack gate must reproduce of the encode: the kept tracks, its downmix and any filter.</summary>
    internal static SoundtrackQualityRequest SoundtrackRequest(OriginalSnapshot reference) =>
        new(reference.RemovedAudioStreamIndexes ?? [], reference.AudioDownmixed, reference.AudioFiltered);

    private static IReadOnlyList<AudioTrackInfo> KeptAudioTracks(
        MediaProbeResult originalProbe,
        IReadOnlyList<int>? removedIndexes)
    {
        if (removedIndexes is not { Count: > 0 })
        {
            return originalProbe.AudioTracks;
        }

        return originalProbe.AudioTracks
            .Where((_, index) => !removedIndexes.Contains(index))
            .ToList();
    }

    private static IReadOnlyList<string?> KeptLanguages(
        IReadOnlyList<string?> languages,
        IReadOnlyList<int> removedIndexes) =>
        languages.Where((_, index) => !removedIndexes.Contains(index)).ToList();

    private static IReadOnlyList<string?> KeptValues(
        IReadOnlyList<string?> values,
        IReadOnlyList<int>? removedIndexes) =>
        removedIndexes is not { Count: > 0 }
            ? values
            : values.Where((_, index) => !removedIndexes.Contains(index)).ToList();

    internal static double? OutputDurationForVerification(
        MediaProbeResult outputProbe,
        MediaKind kind,
        TimestampCheckResult? timestamps = null)
    {
        if (kind != MediaKind.Video)
        {
            return outputProbe.DurationSeconds;
        }

        // A video container's duration may be extended by subtitles, attachments, or audio padding.
        // The packet scan already provides the authoritative picture endpoint used by Tail
        // integrity, so use the same track-aware span for both normal and clipped encodes.
        if (timestamps?.LastPresentationSeconds is { } last)
        {
            return Math.Max(0, last - (outputProbe.VideoStartSeconds ?? 0));
        }

        return outputProbe.VideoDurationSeconds ?? outputProbe.DurationSeconds;
    }

    internal static double? ReferenceVideoDurationForVerification(
        MediaProbeResult originalProbe,
        TimestampCheckResult originalTimestamps,
        double? fallbackDurationSeconds,
        double? exactClipDurationSeconds = null) =>
        exactClipDurationSeconds is > 0
            ? exactClipDurationSeconds
            : originalTimestamps.LastPresentationSeconds is { } last and > 0
            ? Math.Max(0, last - (originalProbe.VideoStartSeconds ?? 0))
            : originalProbe.VideoDurationSeconds is > 0
                ? originalProbe.VideoDurationSeconds
                : fallbackDurationSeconds;

    /// <summary>
    /// Runs the output's decode health check and the source's frame count together. A failed health
    /// check already decides the job, so it stops the count, and neither outlives this call.
    /// </summary>
    internal static async Task<(DecodeHealthResult Decode, int? SourceFrames)> CheckDecodeWhileCountingSourceAsync(
        Func<CancellationToken, Task<DecodeHealthResult>> checkDecode,
        Func<CancellationToken, Task<int?>> countSource,
        CancellationToken cancellationToken)
    {
        using var counting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sourceCount = countSource(counting.Token);
        var healthy = false;
        try
        {
            var decodeResult = await checkDecode(cancellationToken);
            healthy = decodeResult.Healthy;
            return (decodeResult, healthy ? await sourceCount : null);
        }
        finally
        {
            if (!healthy)
            {
                await counting.CancelAsync();
                await ((Task)sourceCount).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static async Task<QualityResult> MeasureQualityAsync(
        OriginalSnapshot reference,
        string outputPath,
        MediaProbeResult originalProbe,
        MediaProbeResult outputProbe,
        double? referenceContainerLeadSeconds,
        double? distortedContainerLeadSeconds,
        QualityScoreService quality,
        string qualityReferencePath,
        int? referenceStartSeconds,
        int? clipStartSeconds,
        int? clipDurationSeconds,
        double? referenceVideoDurationSeconds,
        int frameSubsample,
        VmafAcceleration acceleration,
        VerificationPolicy policy,
        bool pairFramesByNumber,
        int? referenceFrameCount,
        VmafExactWindowSeek? exactWindowSeek,
        IProgress<double>? qualityProgress,
        CancellationToken cancellationToken)
    {
        if (originalProbe.Width is not > 0 || originalProbe.Height is not > 0)
        {
            return QualityResult.Failed(
                "Could not determine the original video dimensions required for VMAF.");
        }

        var context = new QualityMeasurementContext(
            originalProbe.Width.Value,
            originalProbe.Height.Value,
            reference.IsHdr,
            reference.HdrConvertedToSdr,
            // A clip-VMAF window seeks both inputs to its start; otherwise only the reference seek
            // (a preview) applies to the reference input.
            ReferenceStartSeconds: clipStartSeconds ?? referenceStartSeconds,
            ReferenceDurationSeconds: referenceVideoDurationSeconds,
            DistortedStartSeconds: clipStartSeconds,
            MeasureDurationSeconds: clipDurationSeconds,
            FrameSubsample: frameSubsample,
            Acceleration: acceleration,
            ReferenceFrameRate: reference.FrameRate?.TargetFps ?? originalProbe.VideoFrameRate,
            ReferenceCrop: reference.Crop,
            ReferenceDecimation: reference.FrameRate,
            ReferenceDeinterlace: reference.Deinterlaced,
            ReferenceDenoise: reference.Denoised,
            ReferenceContainerLeadSeconds: referenceContainerLeadSeconds,
            DistortedContainerLeadSeconds: distortedContainerLeadSeconds,
            PairFramesByNumber: pairFramesByNumber,
            ReferenceFrameCount: referenceFrameCount,
            ReferenceVideoCodec: originalProbe.VideoCodec,
            ModelVersion: reference.VmafModel ?? QualityScoreCommandBuilder.LegacyModelVersionFor(
                reference.Crop?.Width ?? originalProbe.Width.Value, reference.Crop?.Height ?? originalProbe.Height.Value),
            EncodedVideo: PixelFormatInfo.Parse(outputProbe.PixelFormat, outputProbe.BitsPerRawSample)?.BitDepth is { } depth
                && outputProbe.Width is { } width && outputProbe.Height is { } height ? new(width, height, depth) : null,
            ExactWindowSeek: exactWindowSeek);
        var result = await quality.MeasureAsync(
            qualityReferencePath,
            outputPath,
            context,
            cancellationToken,
            qualityProgress);
        return await VmafSoftwareConfirmation.ConfirmAsync(
            result,
            policy,
            () => quality.MeasureAsync(
                qualityReferencePath,
                outputPath,
                VmafSoftwareConfirmation.SoftwareContext(context),
                cancellationToken));
    }

    private sealed class WindowProgress(IProgress<double> target, int index, int count) : IProgress<double>
    {
        public void Report(double value) =>
            target.Report(Math.Clamp((index + value) / count, 0, 0.999));
    }

    private static void ValidateReferenceDestination(string original, string candidate, string reference)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var target = Path.GetFullPath(reference);
        if (new[] { original, candidate }.Any(input => string.Equals(Path.GetFullPath(input), target, comparison)))
            throw new InvalidOperationException("A verification reference cannot overwrite either verification input.");
        if (ExactFileIdentity.Read(reference) is { } identity
            && new[] { original, candidate }.Any(input => ExactFileIdentity.Read(input) == identity))
            throw new InvalidOperationException("A verification reference aliases an input file; the original and candidate were retained.");
    }

    private async Task<PreparedReference> CreateReferenceClipAsync(
        OriginalSnapshot original,
        VerificationClip clip,
        CancellationToken cancellationToken,
        Action<string>? capture)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(clip.ReferencePath)!);
        var args = original.Kind == MediaKind.Audio
            ? PreviewReferenceClipCommandBuilder.BuildAudio(
                original.Path, clip.ReferencePath, clip.Seconds, clip.StartSeconds)
            : PreviewReferenceClipCommandBuilder.Build(
                original.Path, clip.ReferencePath, clip.Seconds, clip.StartSeconds, clip.VideoOnly);

        (int ExitCode, string? Error) run;
        try { run = await RunReferenceClipAsync(args, cancellationToken); }
        finally { capture?.Invoke(clip.ReferencePath); }
        if (run.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Could not create preview verification reference clip: {run.Error ?? $"ffmpeg exited with code {run.ExitCode}"}");
        }

        var clipProbe = await probe.ProbeAsync(clip.ReferencePath, cancellationToken);
        var probedDuration = clipProbe.DurationSeconds
            ?? ClipDurationFallback(original.DurationSeconds, clip.Seconds)
            ?? clip.Seconds;
        var snapshot = original with
        {
            Path = clip.ReferencePath,
            SizeBytes = TryGetSize(clip.ReferencePath),
            // Stream copy necessarily retains packets from the preceding keyframe. The candidate
            // still represents the requested window, so verify against that window rather than
            // mistaking harmless decode pre-roll for a truncated encode.
            DurationSeconds = original.Kind == MediaKind.Video ? clip.ExpectedDuration(original.DurationSeconds) : probedDuration,
            AudioTrackCount = clipProbe.Success ? clipProbe.AudioTrackCount : original.AudioTrackCount,
            SubtitleTrackCount = clipProbe.Success ? clipProbe.SubtitleTrackCount : original.SubtitleTrackCount,
            IsHdr = clipProbe.Success ? clipProbe.IsHdr : original.IsHdr,
            IsDolbyVision = clipProbe.Success ? clipProbe.IsDolbyVision : original.IsDolbyVision
        };
        var presentationOffset = 0.0;
        if (clip.VideoOnly && clip.StartSeconds is { } start and > 0)
        {
            presentationOffset = await referenceAlignment.MeasureAsync(
                    original.Path,
                    start,
                    cancellationToken)
                ?? throw new InvalidOperationException(
                    "Could not align the original calibration reference to the requested source frame.");
        }
        return new PreparedReference(snapshot, presentationOffset);
    }

    private sealed record PreparedReference(
        OriginalSnapshot Snapshot,
        double PresentationOffsetSeconds);

    internal async Task<(int ExitCode, string? Error)> RunReferenceClipAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = transcodeOptions.Ffmpeg,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        using var trace = ToolTrace.Start(process.StartInfo);
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch
        {
            TryKill(process);
            try { await process.WaitForExitAsync(CancellationToken.None); }
            catch (InvalidOperationException) { }
            try { await Task.WhenAll(stdoutTask, stderrTask); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
            throw;
        }

        await stdoutTask;
        var error = await stderrTask;
        trace.Completed(process.ExitCode, error);
        return (process.ExitCode, process.ExitCode == 0 ? null : LastLines(error, 8));
    }

    private static long TryGetSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static double? ClipDurationFallback(double? originalDurationSeconds, int clipSeconds)
    {
        if (originalDurationSeconds is not > 0)
        {
            return clipSeconds;
        }

        return Math.Min(originalDurationSeconds.Value, clipSeconds);
    }

    private static string? LastLines(string? text, int maxLines)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeLast(maxLines);
        return string.Join('\n', lines);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }
}
