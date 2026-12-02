using Optimisarr.Core.Domain;
using Optimisarr.Core.Rules;

namespace Optimisarr.Core.Queue;

/// <summary>
/// Turns a library's resolved <see cref="RuleSettings"/> and a media file into a
/// concrete <see cref="TranscodeSpec"/>: where the output goes under the work root,
/// the target codec/container, and whether to tone-map. Pure and unit tested.
/// </summary>
public static class TranscodeSpecResolver
{
    /// <param name="sourceAudioLanguages">
    /// The source's per-track audio language tags in stream order, or <c>null</c> when they are
    /// unknown (e.g. probed before languages were captured) — in which case the kept-languages
    /// rule stays a no-op rather than guessing.
    /// </param>
    public static TranscodeSpec Resolve(
        RuleSettings rules,
        string inputPath,
        string relativePath,
        string workRoot,
        bool sourceIsHdr,
        int? crf,
        string? preset,
        MediaKind kind = MediaKind.Video,
        bool sourceHasImageSubtitles = false,
        bool sourceHasMp4IncompatibleAudio = false,
        string? sourceImageCodec = null,
        int sourceMaxAudioChannels = 0,
        bool sourceIsVariableFrameRate = false,
        IReadOnlyList<string?>? sourceAudioLanguages = null,
        IReadOnlyList<string?>? sourceSubtitleLanguages = null,
        // Probed picture dimensions, needed only to compute an exact downscale. Null when the
        // source was never probed, in which case no downscale is attempted.
        int? sourceWidth = null,
        int? sourceHeight = null,
        // The black-bar crop already decided for this title, if the library asked for one and
        // detection found bars. Null means encode the full frame.
        CropRect? detectedCrop = null,
        // The probed average frame rate, needed to plan a frame-rate cap and to count a keyframe
        // interval in frames. Null when unknown, in which case neither is applied: a guessed rate
        // would decimate the wrong frames, and the encoder default interval is the one always used.
        double? sourceFrameRate = null,
        IReadOnlyList<string?>? sourceSubtitleCodecs = null,
        IReadOnlyList<string>? sourceAudioCodecs = null,
        // Explicit quality-first opt-in permits perceptually gated lossy WebP from lossless stills.
        // Fixed settings retain the existing lossless-source preservation rule.
        bool adaptiveImageQuality = false,
        // The channel layout the source's audio tracks declare, or null when it was not probed.
        // An Opus re-encode maps the side-surround variant onto the standard one.
        string? sourceAudioChannelLayout = null,
        // A music file that is not converted, only trimmed of silence; see AudioTrimOnly.
        AudioTrimOnlyPlan? audioTrimOnly = null,
        // Reading an MP4-family video's own tags showed they can be copied into a new file; see
        // Mp4MovieTagCarryOver.Refusal. When they cannot, FFmpeg writes the tags as before #598.
        bool sourceMp4TagsCopyable = true)
    {
        if (kind == MediaKind.Image)
        {
            var image = ImageTarget.Resolve(rules.TargetImageFormat);
            return new TranscodeSpec(
                inputPath,
                BuildOutputPath(workRoot, relativePath, image.Extension),
                VideoCodec: null,
                Crf: null,
                Preset: null,
                TonemapToSdr: false,
                Kind: MediaKind.Image,
                ImageEncoder: image.Encoder,
                ImageQuality: rules.ImageQuality,
                ImageScaleFilter: ImageScale.BuildFilter(rules.ImageDownscaleMode, rules.ImageDownscaleValue),
                ImageLossless: image.Encoder == "libwebp"
                    && !adaptiveImageQuality
                    && sourceImageCodec is not null
                    && ImageTarget.IsLossless(sourceImageCodec));
        }

        if (kind == MediaKind.Audio && audioTrimOnly is not null)
        {
            // The same name, codec and channels: only the silence changes.
            return new TranscodeSpec(
                inputPath,
                BuildOutputPath(workRoot, relativePath, Path.GetExtension(relativePath)),
                VideoCodec: null,
                Crf: null,
                Preset: null,
                TonemapToSdr: false,
                Kind: MediaKind.Audio,
                AudioEncoder: audioTrimOnly.Encoder)
            { AudioTrimOnly = audioTrimOnly };
        }

        if (kind == MediaKind.Audio)
        {
            var audio = AudioTarget.Resolve(rules.TargetAudioCodec);
            return new TranscodeSpec(
                inputPath,
                BuildOutputPath(workRoot, relativePath, audio.Container),
                VideoCodec: null,
                Crf: null,
                Preset: null,
                TonemapToSdr: false,
                Kind: MediaKind.Audio,
                AudioEncoder: audio.Encoder,
                AudioBitrateKbps: AudioTarget.EffectiveBitrateKbps(
                    rules.AudioBitrateKbps, sourceMaxAudioChannels, rules.DownmixToStereo),
                DownmixToStereo: rules.DownmixToStereo,
                SourceAudioChannelLayout: sourceAudioChannelLayout,
                NormalizeOpusChannelLayout: rules.NormalizeOpusChannelLayout);
        }

        var removedAudio = sourceAudioLanguages is null
            ? Array.Empty<int>()
            : AudioTrackSelection.SelectRemovals(sourceAudioLanguages, rules.KeepAudioLanguages);
        var container = VideoContainer(rules, relativePath, sourceHasImageSubtitles, sourceHasMp4IncompatibleAudio, sourceAudioCodecs, removedAudio);
        var outputPath = BuildOutputPath(workRoot, relativePath, container);

        // Tone-map only when re-encoding an HDR source under a library that asks for it.
        var tonemap = sourceIsHdr
            && rules.TargetVideoCodec is not null
            && rules.Hdr == HdrHandling.TonemapToSdr;

        // By default a video's audio is copied untouched; a library can opt into re-encoding
        // it to a chosen codec/bitrate, reusing the same encoder mapping as audio-only jobs.
        var audioEncoder = rules.VideoAudioCodec is { } videoAudioCodec
            ? AudioTarget.Resolve(videoAudioCodec).Encoder
            : null;

        // A copied stream keeps its cadence too; only a re-encode can drop frames.
        var frameRate = rules.TargetVideoCodec is null
            ? null
            : FrameRatePlanner.Plan(sourceFrameRate, rules.MaxFrameRate, sourceIsVariableFrameRate);

        var removedSubtitles = sourceSubtitleLanguages is null
            ? Array.Empty<int>()
            : SubtitleTrackSelection.SelectRemovals(sourceSubtitleLanguages, rules.KeepSubtitleLanguages);

        return new TranscodeSpec(
            inputPath,
            outputPath,
            rules.TargetVideoCodec,
            rules.TargetVideoCodec is null ? null : crf,
            rules.TargetVideoCodec is null ? null : preset,
            tonemap,
            AudioEncoder: audioEncoder,
            AudioBitrateKbps: audioEncoder is null
                ? null
                : AudioTarget.EffectiveBitrateKbps(
                    rules.VideoAudioBitrateKbps, sourceMaxAudioChannels, rules.DownmixToStereo),
            SourceIsVariableFrameRate: sourceIsVariableFrameRate,
            // A downmix needs an audio re-encode; a copied track keeps its layout.
            DownmixToStereo: audioEncoder is not null && rules.DownmixToStereo,
            RemoveAudioStreamIndexes: removedAudio.Count > 0 ? removedAudio : null,
            RemoveSubtitleStreamIndexes: removedSubtitles.Count > 0 ? removedSubtitles : null,
            // Only a re-encode has an encoder to tune; a remux-only profile carries nothing.
            Tuning: rules.TargetVideoCodec is null ? null : rules.EncoderTuning,
            // Likewise only a re-encode can be cropped or scaled. A copied stream keeps its frame,
            // and handing a remux a size it cannot meet would only fail it at the gate. The
            // downscale is computed from the cropped size, because that is the picture being scaled.
            DownscaleTo: rules.TargetVideoCodec is null
                ? null
                : PictureGeometry.Downscale(
                    detectedCrop?.Width ?? sourceWidth,
                    detectedCrop?.Height ?? sourceHeight,
                    rules.VideoDownscaleHeight),
            CropTo: rules.TargetVideoCodec is null ? null : detectedCrop,
            FrameRate: frameRate,
            SourceAudioChannelLayout: sourceAudioChannelLayout,
            NormalizeOpusChannelLayout: rules.NormalizeOpusChannelLayout)
        {
            // An MP4-family file's tags are boxes FFmpeg cannot copy exactly into another (#598).
            CopiesSourceMp4Tags = sourceMp4TagsCopyable && IsMp4Container(Path.GetExtension(relativePath)) && IsMp4Container(container),
            SourceSubtitleCodecs = sourceSubtitleCodecs,
            // Counted in the frames the encode produces, so a capped encode keeps the same seconds.
            KeyframeIntervalFrames = rules.TargetVideoCodec is null
                ? null
                : KeyframeInterval.Frames(rules.KeyframeIntervalSeconds, frameRate?.TargetFps ?? sourceFrameRate),
        };
    }

    /// <summary>
    /// The container a video is written into, without its dot. MP4 can only carry text subtitles
    /// (mov_text) and has no tag for some Blu-ray audio formats (TrueHD, LPCM). If the source has
    /// image-based subtitles (PGS/VobSub), or audio MP4 can't mux that is being copied rather than
    /// re-encoded to a compatible codec, it falls back to MKV so the stream survives instead of
    /// aborting the encode. Copied Matroska ALAC also stays in MKV because an MP4 edit list can hide
    /// its last packet during normal playback. A null target container means "keep the source
    /// container" (the track-cleanup promise): every kept stream already lives in it, so no fallback
    /// applies.
    /// </summary>
    public static string VideoContainer(
        RuleSettings rules,
        string relativePath,
        bool sourceHasImageSubtitles,
        bool sourceHasMp4IncompatibleAudio,
        IReadOnlyList<string>? sourceAudioCodecs,
        IReadOnlyList<int> removedAudio)
    {
        var copyingAudio = rules.VideoAudioCodec is null;
        var copiedAlacNeedsMatroska = AudioContainerCompatibility.CopiedAlacNeedsMatroska(
            Path.GetExtension(relativePath), sourceAudioCodecs, removedAudio);
        var audioForcesMkv = copyingAudio && (sourceHasMp4IncompatibleAudio || copiedAlacNeedsMatroska);
        var target = OutputContainer.For(rules.TargetContainer, relativePath);
        return target is null
            ? Path.GetExtension(relativePath).TrimStart('.')
            : (sourceHasImageSubtitles || audioForcesMkv) && IsMp4Container(target)
                ? "mkv"
                : target;
    }

    /// <summary>True for MP4-family containers, which cannot store image-based subtitles.</summary>
    public static bool IsMp4Container(string? container) =>
        container?.TrimStart('.').ToLowerInvariant() is "mp4" or "m4v" or "mov";

    /// <summary>
    /// The ffmpeg audio encoder this library's rules will use for the given job kind, or null
    /// when the audio is copied untouched or the chosen codec is not one Optimisarr supports.
    /// </summary>
    public static string? AudioEncoderFor(RuleSettings rules, MediaKind kind)
    {
        var codec = kind == MediaKind.Audio
            ? rules.TargetAudioCodec
            : rules.VideoAudioCodec;

        return codec is not null && AudioTarget.IsSupportedTarget(codec)
            ? AudioTarget.Resolve(codec).Encoder
            : null;
    }

    private static string BuildOutputPath(string workRoot, string relativePath, string targetContainer)
    {
        var directory = Path.GetDirectoryName(relativePath);
        var fileName = $"{Path.GetFileNameWithoutExtension(relativePath)}.{targetContainer.TrimStart('.')}";

        // Use forward slashes so paths are stable across platforms and easy to assert.
        var relativeOutput = string.IsNullOrEmpty(directory)
            ? fileName
            : $"{directory.Replace('\\', '/')}/{fileName}";

        return $"{workRoot.TrimEnd('/')}/{relativeOutput}";
    }
}
