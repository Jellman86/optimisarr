using Optimisarr.Core;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;

namespace Optimisarr.Core.Queue;

/// <summary>
/// A single transcode described in encoder-agnostic terms. For a video job
/// <see cref="VideoCodec"/> is <c>null</c> for a remux/cleanup (no re-encode); for an
/// audio job (<see cref="Kind"/> = <see cref="MediaKind.Audio"/>) the audio fields drive
/// the re-encode and the video fields are unused; for an image job
/// (<see cref="Kind"/> = <see cref="MediaKind.Image"/>) the image fields drive the re-encode.
/// </summary>
public sealed record TranscodeSpec(
    string InputPath,
    string OutputPath,
    string? VideoCodec,
    int? Crf,
    string? Preset,
    bool TonemapToSdr,
    MediaKind Kind = MediaKind.Video,
    string? AudioEncoder = null,
    int? AudioBitrateKbps = null,
    bool DownmixToStereo = false,
    string? ImageEncoder = null,
    int? ImageQuality = null,
    string? ImageScaleFilter = null,
    bool ImageLossless = false,
    bool SourceIsVariableFrameRate = false,
    int? ClipSeconds = null,
    int? ClipStartSeconds = null,
    // Audio-relative indexes of the source tracks a kept-languages rule removes from the
    // output (see AudioTrackSelection). Null or empty keeps every track.
    IReadOnlyList<int>? RemoveAudioStreamIndexes = null,
    // Subtitle-relative indexes of the source tracks the kept-languages rule removes
    // (see SubtitleTrackSelection). Null or empty keeps every track.
    IReadOnlyList<int>? RemoveSubtitleStreamIndexes = null,
    // Disposable video calibration candidates compare picture quality only. Excluding audio,
    // subtitles, attachments, and data keeps their timing and size out of that judgement.
    bool VideoOnly = false,
    // Portable advanced encoder intent (content tune, bitrate cap, adaptive quantisation).
    // Resolved onto this exact encoder's vocabulary by EncoderTuningPolicy, which drops anything
    // the chosen family cannot express rather than approximating it.
    EncoderTuning? Tuning = null,
    // The exact size a video re-encode scales to, or null for none. Computed once by the resolver
    // from the probed source so the filter emitted here and the verification gate share one
    // number rather than each rounding for themselves. Meaningless for a copied stream.
    PictureSize? DownscaleTo = null,
    // The picture to keep when black bars are removed, in source coordinates, or null for none.
    // Applied before any downscale, so a downscale is computed from the cropped size.
    CropRect? CropTo = null,
    // How a video re-encode thins its frames under a library's frame-rate cap, or null to keep
    // the source cadence. Always a clean halving of the source (see FrameRatePlanner), and the
    // same decimation the VMAF reference receives so the judged frames are the kept frames.
    FrameRateDecimation? FrameRate = null,
    // Deinterlace before anything else touches the picture. The same filter reaches the VMAF
    // reference, so a progressive candidate is not judged against woven fields.
    bool Deinterlace = false,
    // Noise reduction, applied straight after any deinterlace and before crop, scale or frame-rate
    // decimation. The same filter, in the same place, reaches the VMAF reference.
    NoiseReduction Denoise = NoiseReduction.Off,
    // The channel layout the source's audio tracks declare, or null when it was not reported.
    // Opus writes surround in the standard 5.1 order, so a source that declares the side
    // variant is mapped onto it (see AudioChannelLayoutPolicy).
    string? SourceAudioChannelLayout = null,
    // Whether the automatic surround-layout conversion runs for this encode. On by default:
    // it only reorders channels, and it is the difference between an encoded track whose
    // channel order matches the layout its container advertises and one that does not.
    bool NormalizeOpusChannelLayout = true,
    // An audio filter chain set for this transcode. The automatic surround-layout map is never
    // added on top of it: an explicit filter keeps the chain, and the conflict is reported.
    string? AudioFilter = null)
{
    /// <summary>Disposable audio quality probes exclude artwork and timed lyrics from their size and encode cost.</summary>
    public bool AudioSampleOnly { get; init; }

    /// <summary>
    /// For a music file, the window to keep once silence is trimmed from its start and end. Applied
    /// to the whole-file encode only: a sample or a clip is a window of its own.
    /// </summary>
    public AudioTrimPlan? SilenceTrim { get; init; }

    /// <summary>
    /// Set when a music file keeps its format and only has <see cref="SilenceTrim"/> removed. Its
    /// <see cref="AudioEncoder"/> is then the source's own lossless codec, or null for a stream copy.
    /// </summary>
    public AudioTrimOnlyPlan? AudioTrimOnly { get; init; }

    /// <summary>
    /// A video written from an MP4-family file into another, whose tags and cover art are the source's
    /// own boxes copied in after the encode (see <see cref="Mp4MovieTagCarryOver"/>), not FFmpeg's.
    /// </summary>
    public bool CopiesSourceMp4Tags { get; init; }

    /// <summary>
    /// Per-output-track rates chosen by soundtrack quality-first, in output order. Null keeps the
    /// single library bitrate for every re-encoded track.
    /// </summary>
    public IReadOnlyList<int>? AudioTrackBitratesKbps { get; init; }

    /// <summary>Source subtitle codecs in subtitle-relative stream order, from a fresh probe.</summary>
    public IReadOnlyList<string?>? SourceSubtitleCodecs { get; init; }

    /// <summary>Probed precision to preserve when uploading software-decoded frames.</summary>
    public int? SourceBitDepth { get; init; }

    /// <summary>Declared range from the fresh source probe; null when unspecified.</summary>
    public string? SourceColorRange { get; init; }

    /// <summary>Shared input shift for pictures preceding the demuxer's declared start.</summary>
    public double InputTimestampOffsetSeconds { get; init; }

    /// <summary>False when the source's video carries decode times only and nothing copied needs
    /// generated presentation times; +genpts would mistime its reordered pictures (SourceTimestampFacts).</summary>
    public bool RegeneratePresentationTimestamps { get; init; } = true;

    /// <summary>
    /// Zero-based stream-group index of the primary Tile Grid when the source image is a tiled
    /// still container (such as an Apple HEIC), or null for ordinary single-stream images.
    /// </summary>
    public int? ImageTileGridGroupIndex { get; init; }

    /// <summary>
    /// The longest run of frames between keyframes a video re-encode may produce, or null for the
    /// encoder's own default. Counted at the rate the encode produces (see <see cref="KeyframeInterval"/>).
    /// </summary>
    public int? KeyframeIntervalFrames { get; init; }

    /// <summary>The rate a capped encode produces, or null when the source cadence is kept.</summary>
    public double? TargetFrameRate => FrameRate?.TargetFps;

    /// <summary>
    /// The size this encode intends to produce, or null when it intends the source size. The
    /// verification gate holds the output to this. A downscale already accounts for any crop.
    /// </summary>
    public PictureSize? ExpectedSize =>
        DownscaleTo ?? (CropTo is { } crop ? new PictureSize(crop.Width, crop.Height) : null);
}

/// <summary>
/// Builds the ffmpeg argument list for a transcode. Returns a flat argument array
/// (never a shell string), so paths are passed verbatim and treated as untrusted
/// input — see the repository's safety standard. Pure and unit tested; it does not
/// run anything.
/// </summary>
public static class FfmpegCommandBuilder
{
    private const int ExactClipSeekDecodeSeconds = 10;

    /// <param name="threads">
    /// CPU thread cap for encoding; <c>0</c> (or less) lets ffmpeg decide. Surfaced
    /// as a global option so it applies to a remux copy as well as a re-encode.
    /// </param>
    /// <param name="optimisedMarker">
    /// When set, written into the output's container metadata under
    /// <see cref="OptimisationMarker.MetadataKey"/> so the file proves it was optimised even
    /// if it is moved to another machine or the queue history is cleared. Applies to a remux
    /// copy as well as a re-encode.
    /// </param>
    /// <param name="hardwareDecode">
    /// When <c>true</c> and a hardware (NVENC/QSV/VAAPI) encoder is in use, the source is also
    /// decoded on the GPU (<c>-hwaccel</c>) so frames never round-trip through system memory —
    /// removing the software-decode CPU cost on large sources. Skipped when an HDR→SDR
    /// tone-map is requested, because that filter runs in software and needs frames in system
    /// memory. Not every source codec/profile can be hardware-decoded; the caller retries with
    /// this off when a hardware-decode attempt fails (see <see cref="HardwareDecodeFallback"/>).
    /// </param>
    /// <param name="hardwareToneMap">
    /// When <c>true</c>, an HDR-to-SDR QSV or VA-API job whose source is also hardware-decoded
    /// uses that family's VPP tone-map filter. Unsupported families and invalid combinations keep
    /// the established software filter; the caller provides a software command for runtime fallback.
    /// </param>
    public static IReadOnlyList<string> Build(
        TranscodeSpec spec,
        int threads = 0,
        string? videoEncoder = null,
        string? optimisedMarker = null,
        bool hardwareDecode = false,
        bool hardwareToneMap = false)
    {
        var args = new List<string>
        {
            "-y",
            // Human-readable stderr stats are presentation-oriented and their in-place line
            // framing varies by environment. The machine protocol is newline-delimited, stable,
            // and leaves stderr exclusively available for warnings and failure diagnostics.
            "-progress", "pipe:1",
            "-nostats"
        };

        if (threads > 0)
        {
            args.Add("-threads");
            args.Add(threads.ToString());
        }

        // Resolve the video encoder up front: a hardware encoder may need its device
        // initialised *before* the input (FFmpeg requires -vaapi_device / -init_hw_device
        // pre-input). Only a video re-encode (a non-null target codec) needs one.
        var isVideoReencode = spec.Kind is not (MediaKind.Audio or MediaKind.Image)
            && spec.VideoCodec is not null;
        var encoder = isVideoReencode ? (videoEncoder ?? EncoderFor(spec.VideoCodec!)) : null;
        var family = encoder is null ? EncoderFamily.Cpu : FamilyOf(encoder);

        // A hardware tone-map reads GPU surfaces, which the software deinterlace and denoise filters never hand it.
        var softwarePictureFilter = spec.Deinterlace || spec.Denoise != NoiseReduction.Off;
        var useHardwareToneMap = hardwareToneMap
            && hardwareDecode
            && !softwarePictureFilter
            && spec.TonemapToSdr
            && family is EncoderFamily.Qsv or EncoderFamily.Vaapi;

        // A hardware tone-map consumes the decoded GPU surfaces directly. All other HDR-to-SDR
        // work retains the software colour pipeline and therefore needs system-memory frames.
        var useHardwareDecode = hardwareDecode
            && family is EncoderFamily.Nvenc or EncoderFamily.Qsv or EncoderFamily.Vaapi or EncoderFamily.VideoToolbox
            && (!spec.TonemapToSdr || useHardwareToneMap)
            && !softwarePictureFilter;

        AppendHardwareDeviceInit(args, family, useHardwareDecode);
        if (useHardwareDecode && family is EncoderFamily.Qsv or EncoderFamily.Vaapi)
        {
            // The encoder retains decoded surfaces while its asynchronous queue drains. On
            // Quark the default fixed pool exhausted and FFmpeg exited 0 with missing frames.
            // Keep bounded headroom and fail immediately if decoding reports an error.
            args.AddRange(["-extra_hw_frames", "16", "-xerror"]);
        }

        // Regenerate presentation timestamps for a video source whose DTS/PTS are missing or
        // non-monotonic, so it muxes cleanly instead of warning ("Non-monotonous DTS …") or aborting.
        // A demuxer input flag, so it precedes -i; a no-op when the source's timestamps are valid.
        if (spec.Kind is not (MediaKind.Audio or MediaKind.Image) && spec.RegeneratePresentationTimestamps)
        {
            args.Add("-fflags");
            args.Add("+genpts");
        }

        if (isVideoReencode && IsMp4Family(spec.OutputPath) && spec.FrameRate is null && spec.ClipSeconds is null && spec.ClipStartSeconds is null
            && spec.InputTimestampOffsetSeconds != 0)
        {
            if (!double.IsFinite(spec.InputTimestampOffsetSeconds) || spec.InputTimestampOffsetSeconds < 0 || spec.InputTimestampOffsetSeconds > InputTimestampOffset.MaximumSeconds)
                throw new ArgumentOutOfRangeException(nameof(spec), "Invalid input timestamp correction.");
            args.AddRange(["-itsoffset", spec.InputTimestampOffsetSeconds.ToString("0.#########", System.Globalization.CultureInfo.InvariantCulture)]);
        }

        var clipSeek = ResolveClipSeek(spec);
        if (clipSeek.InputStartSeconds is { } inputStart)
        {
            args.Add("-ss");
            args.Add(inputStart.ToString());
        }

        var copyCut = ResolveTrimOnlyCopyCut(spec);
        if (copyCut?.InputSeekSeconds is { } copySeek)
        {
            args.Add("-ss");
            args.Add(copySeek);
        }

        args.Add("-i");
        args.Add(spec.InputPath);

        if (clipSeek.OutputStartSeconds is { } outputStart)
        {
            args.Add("-ss");
            args.Add(outputStart.ToString());
        }

        switch (spec.Kind)
        {
            case MediaKind.Audio when spec.AudioTrimOnly is not null:
                AppendTrimOnlyAudioArguments(args, spec, copyCut);
                break;
            case MediaKind.Audio:
                AppendAudioArguments(args, spec);
                break;
            case MediaKind.Image:
                AppendImageArguments(args, spec);
                break;
            default:
                AppendVideoArguments(args, spec, encoder, family, useHardwareDecode, useHardwareToneMap);
                break;
        }

        // A preview clip limits the output to the first N seconds so a sample is fast to produce;
        // it is an output option, before the output path. Not used for full (replace-bound) jobs.
        if (spec.ClipSeconds is { } clip and > 0)
        {
            args.Add("-t");
            args.Add(clip.ToString());
        }

        // FFmpeg can write a music file's tags to MP4 either as iTunes atoms, without any tag it has no
        // atom for, or with use_metadata_tags as QuickTime keys most music software cannot read. An M4A
        // gets the iTunes atoms here, and the marker and the other tags after the encode (#593). An
        // MP4-family video from an MP4-family source gets its source's own tags after the encode (#598).
        // A trim-only MP3 is written with no tags, and gets its source's own and the marker after (#595).
        if (!string.IsNullOrWhiteSpace(optimisedMarker) && !WritesTagsAfterEncode(spec)
            && !CopiesSourceMp4TagsAfterEncode(spec) && !WritesId3AfterEncode(spec))
        {
            args.Add("-metadata");
            args.Add($"{OptimisationMarker.MetadataKey}={optimisedMarker}");

            // The MP4/MOV muxer drops unrecognised metadata keys unless told to keep them;
            // Matroska and others preserve custom tags by default.
            if (IsMp4Family(spec.OutputPath))
            {
                args.Add("-movflags");
                args.Add("use_metadata_tags");
            }
        }

        args.Add(spec.OutputPath);
        return args;
    }

    private static ClipSeek ResolveClipSeek(TranscodeSpec spec)
    {
        if (spec.ClipStartSeconds is not { } start || start <= 0)
        {
            return new ClipSeek(null, null);
        }

        if (spec.Kind != MediaKind.Video && !spec.AudioSampleOnly)
        {
            return new ClipSeek(start, null);
        }

        // Decode a short lead-in before the exact cut. Video copied streams need keyframe
        // pre-roll removed; audio probes need decoder priming preserved at the cut.
        var inputStart = Math.Max(0, start - ExactClipSeekDecodeSeconds);
        return new ClipSeek(
            inputStart > 0 ? inputStart : null,
            start - inputStart);
    }

    private sealed record ClipSeek(int? InputStartSeconds, int? OutputStartSeconds);

    private static void AppendVideoArguments(
        List<string> args,
        TranscodeSpec spec,
        string? encoder,
        EncoderFamily family,
        bool hardwareDecode,
        bool hardwareToneMap)
    {
        args.Add("-map");
        args.Add(spec.VideoOnly ? "0:v:0" : "0");

        // MP4/MOV cannot mux Matroska attachments (fonts/cover-art files) or data streams: ffmpeg
        // reports them as "codec none", fails to write the header, and aborts the whole job before a
        // single frame is produced. Exclude them for an MP4-family output so a source carrying one
        // still transcodes. Matroska holds them, so the blanket "-c copy" below keeps them there.
        if (!spec.VideoOnly && IsMp4Family(spec.OutputPath))
        {
            args.Add("-map");
            args.Add("-0:t");
            args.Add("-map");
            args.Add("-0:d");
        }
        else if (!spec.VideoOnly && family is EncoderFamily.Qsv or EncoderFamily.Vaapi or EncoderFamily.Nvenc or EncoderFamily.Amf)
        {
            // A hardware encoder can abort on a data stream (camera timecode, GoPro GPMF) even in a
            // Matroska output, where the MP4 exclusion above doesn't apply. Drop data streams for any
            // hardware encode so such a source still transcodes; attachments stay (MKV holds them).
            args.Add("-map");
            args.Add("-0:d");
        }

        if (!spec.VideoOnly && (encoder == "av1_nvenc" || CopiesSourceMp4TagsAfterEncode(spec)))
        {
            // Attached pictures are additional video streams. Copying one beside an AV1 NVENC
            // encode has produced an output whose primary AV1 stream libdav1d cannot parse.
            // Keep the real video and other mapped tracks, but drop only disposition-marked art.
            // Cover art whose tags are copied after the encode goes in with them, unchanged; mapped,
            // it is the first video stream of a file tagged with its user data before its tracks,
            // and the encoder is handed the picture instead of the film.
            args.Add("-map");
            args.Add("-0:v:disp:attached_pic");
        }

        // The tracks a kept-languages rule removes. The selection already guarantees at least
        // one audio track survives, and the verification gate re-checks the output against the
        // planned removal — this only translates the decided indexes into stream exclusions.
        if (!spec.VideoOnly && spec.RemoveAudioStreamIndexes is { Count: > 0 } removedAudio)
        {
            foreach (var index in removedAudio)
            {
                args.Add("-map");
                args.Add($"-0:a:{index}");
            }
        }

        if (spec.RemoveSubtitleStreamIndexes is { Count: > 0 } removedSubtitles)
        {
            foreach (var index in removedSubtitles)
            {
                args.Add("-map");
                args.Add($"-0:s:{index}");
            }
        }

        if (spec.VideoCodec is null)
        {
            // Remux only: copy every stream into the new container, no re-encode.
            args.Add(spec.VideoOnly ? "-c:v" : "-c");
            args.Add("copy");

            // A library may still opt to shrink the audio; override the blanket copy for the
            // audio streams only, leaving video and subtitles untouched.
            if (!spec.VideoOnly && spec.AudioEncoder is not null)
            {
                AppendAudioCodec(args, spec);
            }
            AppendMatroskaSubtitleOverrides(args, spec);
            return;
        }

        // One filter chain: optional downscale, optional HDR->SDR tone-map, then any upload the
        // hardware encoder needs. A supported hardware tone-map consumes the decoded GPU surfaces
        // directly. The downscale goes first: it is a software filter so it must precede any
        // upload, and scaling before the tone-map does the expensive colour work on fewer pixels.
        var filters = new List<string>();
        // Fields must be combined before cropping or scaling blends lines from different moments.
        if (spec.Deinterlace)
        {
            filters.Add(VideoFieldOrder.DeinterlaceFilter);
        }
        // Noise is reduced on whole, combined frames, before anything blends or drops them.
        if (NoiseReductionFilter.For(spec.Denoise) is { } denoise)
        {
            filters.Add(denoise);
        }
        // Crop first, then scale: the downscale was computed from the cropped size, and scaling
        // bars only to cut them away afterwards would waste the work and blur the edge.
        if (spec.CropTo is { } crop)
        {
            filters.Add(CropPlanner.Filter(crop));
        }
        if (spec.DownscaleTo is { } downscale)
        {
            filters.Add(PictureGeometry.ScaleFilter(downscale));
        }
        // Decimate after the geometry and before the tone-map, so the expensive colour work runs
        // only on the frames that survive.
        if (spec.FrameRate is { } decimation)
        {
            filters.Add(FrameRatePlanner.Filter(decimation));
        }
        if (spec.TonemapToSdr)
        {
            filters.Add(hardwareToneMap
                ? family == EncoderFamily.Qsv
                    ? HdrToneMap.QsvFilter
                    : HdrToneMap.VaapiFilter
                : HdrToneMap.SoftwareFilter);
        }
        if (!hardwareDecode)
        {
            switch (family)
            {
                case EncoderFamily.Vaapi:
                    filters.Add(spec.SourceBitDepth > 8 && !spec.TonemapToSdr
                        ? "format=p010le,hwupload" : "format=nv12,hwupload");
                    break;
                case EncoderFamily.Qsv:
                    filters.Add("hwupload=extra_hw_frames=64,format=qsv");
                    break;
            }
        }
        // Copy every stream by default, then re-encode only the primary video (v:0). Embedded
        // cover-art / poster images (extra mjpeg/png video streams with an attached-pic disposition)
        // and any attachments/data thus stay copied: routing those tiny stills through a hardware
        // encoder fails with "Invalid argument" and aborts the whole job. Remuxes commonly carry
        // several such streams. Audio and subtitles below override this blanket copy as needed.
        if (!spec.VideoOnly)
        {
            args.Add("-c");
            args.Add("copy");
        }

        if (filters.Count > 0)
        {
            // Filter only the primary video; a filtered stream cannot also be stream-copied, so
            // applying this to the cover-art streams would force them into the encoder too.
            args.Add("-filter:v:0");
            args.Add(string.Join(',', filters));
        }

        args.Add("-c:v:0");
        args.Add(encoder!);

        // NVENC can omit the H.264 limited-range VUI when other colour tags are unknown.
        // Preserve only a declared range (or the deliberate SDR transform), on the primary
        // stream. The metadata filter changes the signal, never the encoded pictures.
        if (encoder == "h264_nvenc"
            && (spec.TonemapToSdr
                || string.Equals(spec.SourceColorRange, "tv", StringComparison.OrdinalIgnoreCase)
                || string.Equals(spec.SourceColorRange, "pc", StringComparison.OrdinalIgnoreCase)))
        {
            var limited = spec.TonemapToSdr
                || string.Equals(spec.SourceColorRange, "tv", StringComparison.OrdinalIgnoreCase);
            args.Add("-color_range:v:0");
            args.Add(limited ? "tv" : "pc");
            args.Add("-bsf:v:0");
            args.Add(limited ? "h264_metadata=video_full_range_flag=0" : "h264_metadata=video_full_range_flag=1");
        }

        AppendQualityArguments(args, encoder!, spec.Crf, hasExplicitMaxBitrate: spec.Tuning?.MaxBitrateKbps is > 0);

        // The dispatcher has already resolved the portable effort onto this exact encoder's
        // vocabulary. VAAPI and VideoToolbox have no cross-codec equivalent and receive no preset.
        if (family is not (EncoderFamily.Vaapi or EncoderFamily.VideoToolbox)
            && !string.IsNullOrWhiteSpace(spec.Preset))
        {
            args.Add("-preset");
            args.Add(spec.Preset);
        }

        AppendKeyframeInterval(args, encoder!, spec);

        // Advanced encoder options, resolved for this exact encoder. A family with no equivalent
        // contributes nothing here, so an Auto-mode library that lands on QSV simply encodes as it
        // always did rather than receiving arguments it would reject.
        if (spec.Tuning is { IsEmpty: false } tuning && encoder is not null)
        {
            args.AddRange(EncoderTuningPolicy.Resolve(encoder, tuning));
        }

        // Every frame the source has, unless a frame-rate cap is deliberately changing the cadence.
        //
        // FFmpeg's default frame-rate handling drops frames whose timestamps collide, and it does
        // that on sources ffprobe is perfectly happy to call constant. A VC-1 WEBRip declaring
        // 25/1 for both avg_frame_rate and r_frame_rate lost eight frames in its first two hundred
        // seconds — about fifty over an episode, gone from the library without a word.
        //
        // It also made the encode unmeasurable. Once the candidate has fewer frames than the
        // source, frame N of one stops being frame N of the other and every windowed comparison
        // comes apart: the same pair scored a harmonic mean of 9.4 against the source and 81
        // against a reference cut the same lossy way. Whole seasons failed verification on quality
        // that was never the problem.
        //
        // This used to apply only where ffprobe had positively identified a variable frame rate,
        // which is the one case where the damage is obvious enough to have been noticed. The
        // dangerous case is the source that looks regular and is not.
        //
        // A frame-rate target replaces the source cadence with a regular one through the fps
        // filter; asking the encoder to also preserve the original timing would contradict it.
        if (encoder is not null && spec.TargetFrameRate is null
            && (encoder != "av1_nvenc" || spec.SourceIsVariableFrameRate))
        {
            // AV1 NVENC has emitted duplicate DTS for constant-rate H.264 with passthrough.
            // Its default timestamp handling produced monotonic packets on that source. Keep
            // passthrough for identified VFR sources and for other encoders, where dropping
            // colliding frames has previously caused a real picture/quality regression.
            args.Add("-fps_mode");
            args.Add("passthrough");

            // Constant fractional-rate Matroska also needs its timestamp precision retained.
            // The default encoder timebase collapsed presentation timestamps in NVENC output
            // and caused duplicate-DTS mux failures with QSV, even with software decoding.
            args.Add("-enc_time_base:v:0");
            args.Add("demux");
        }

        // Audio is copied untouched unless the library opted into re-encoding it. MP4/MOV
        // cannot mux SubRip directly, so their text subtitles must use the native mov_text
        // codec. Matroska retains compatible codecs, converting only MP4 timed text below.
        if (spec.VideoOnly)
        {
            return;
        }

        if (spec.AudioEncoder is not null)
        {
            AppendAudioCodec(args, spec);
        }
        else
        {
            args.Add("-c:a");
            args.Add("copy");
        }
        args.Add("-c:s");
        args.Add(IsMp4Family(spec.OutputPath) ? "mov_text" : "copy");
        AppendMatroskaSubtitleOverrides(args, spec);
    }

    private static void AppendMatroskaSubtitleOverrides(List<string> args, TranscodeSpec spec)
    {
        if (spec.VideoOnly || !string.Equals(Path.GetExtension(spec.OutputPath), ".mkv", StringComparison.OrdinalIgnoreCase)
            || spec.SourceSubtitleCodecs is null) return;

        var outputIndex = 0;
        for (var sourceIndex = 0; sourceIndex < spec.SourceSubtitleCodecs.Count; sourceIndex++)
        {
            if (spec.RemoveSubtitleStreamIndexes?.Contains(sourceIndex) == true) continue;
            if (string.Equals(spec.SourceSubtitleCodecs[sourceIndex], "mov_text", StringComparison.OrdinalIgnoreCase))
            {
                // Matroska cannot store MP4 timed text. ASS retains decoded text and styling;
                // compatible text, bitmap and unknown tracks stay copied. FFmpeg addresses the
                // output subtitle ordinal, which shifts when an earlier source track is removed.
                args.Add($"-c:s:{outputIndex}");
                args.Add("ass");
            }
            outputIndex++;
        }
    }

    private static void AppendAudioCodec(List<string> args, TranscodeSpec spec)
    {
        args.Add("-c:a");
        args.Add(spec.AudioEncoder!);

        if (spec.AudioTrackBitratesKbps is { Count: > 0 } rates)
        {
            // FFmpeg addresses the output audio ordinal, which is already the retained-track order.
            for (var track = 0; track < rates.Count; track++)
            {
                args.Add($"-b:a:{track}");
                args.Add($"{rates[track]}k");
            }
        }
        else if (spec.AudioBitrateKbps is { } bitrate)
        {
            args.Add("-b:a");
            args.Add($"{bitrate}k");
        }

        AppendDownmix(args, spec);
        AppendAudioFilter(args, spec);
    }

    // A stereo downmix is only meaningful on a re-encode (a copied track keeps its layout),
    // so the resolver only sets the flag when audio is actually being re-encoded.
    private static void AppendDownmix(List<string> args, TranscodeSpec spec)
    {
        if (spec.DownmixToStereo) args.AddRange(StereoDownmixArguments);
    }

    /// <summary>
    /// The stereo downmix, shared by the encode and by every soundtrack reference that stands for it,
    /// so a quality score always compares the output with the same downmix of its source.
    /// </summary>
    public static IReadOnlyList<string> StereoDownmixArguments { get; } = ["-ac", "2"];

    /// <summary>
    /// The audio filter this command applies, and what became of the source's surround layout.
    /// An explicitly set filter keeps the chain to itself: the automatic surround-layout map is
    /// added only when the chain is free, and a conflict is reported rather than resolved.
    /// </summary>
    public static AudioFilterResolution ResolveAudioFilter(TranscodeSpec spec)
    {
        var explicitFilter = string.IsNullOrWhiteSpace(spec.AudioFilter) ? null : spec.AudioFilter.Trim();
        var layout = AudioChannelLayoutPolicy.Plan(
            spec.AudioEncoder,
            spec.SourceAudioChannelLayout,
            spec.DownmixToStereo,
            explicitFilter,
            spec.NormalizeOpusChannelLayout);

        return new(layout.Applies ? layout.Filter : explicitFilter, layout);
    }

    /// <summary>
    /// Every audio filter the whole-file encode runs: the silence trim first, so the timestamps
    /// restart before anything else sees them, then the resolved chain.
    /// </summary>
    public static string? AudioFilterChain(TranscodeSpec spec)
    {
        var chain = ResolveAudioFilter(spec).Chain;
        // Never a video's soundtrack, which must stay in step with its picture, and never a stream
        // copy, which cuts between frames without decoding anything.
        var trim = spec is { SilenceTrim: { } plan, Kind: not MediaKind.Video, AudioSampleOnly: false, ClipSeconds: null, ClipStartSeconds: null }
            && spec.AudioTrimOnly?.Method != AudioTrimOnlyMethod.StreamCopy
            ? plan.FilterExpression
            : null;
        return trim is null ? chain : chain is null ? trim : $"{trim},{chain}";
    }

    private static void AppendAudioFilter(List<string> args, TranscodeSpec spec)
    {
        if (AudioFilterChain(spec) is not { } chain)
        {
            return;
        }

        // The filter is its own argument, so the chain never reaches a shell string.
        args.Add("-af");
        args.Add(chain);
    }

    private static void AppendAudioArguments(List<string> args, TranscodeSpec spec)
    {
        // Preserve all tags/metadata and re-encode only the audio. Any embedded cover art is
        // an attached-picture video stream, copied through untouched so album art survives.
        args.Add("-map_metadata");
        args.Add("0");

        // The final-image smoke test proves MP3/APIC artwork retention with the shipped FFmpeg;
        // M4A keeps its pictures as covr, mapped after the audio below. Opus candidates with
        // attached pictures are rejected before dispatch because this build cannot translate
        // inherited picture streams into Ogg comments. Map MP3's picture before the audio and
        // target its output stream explicitly.
        if (!spec.AudioSampleOnly && Path.GetExtension(spec.OutputPath).Equals(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-map");
            args.Add("0:v?");
            args.Add("-c:v:0");
            // Normalise artwork to the universally supported APIC/MP4 cover codec so both JPEG
            // and PNG source pictures have one deterministic representation across players.
            args.Add("mjpeg");
            args.Add("-disposition:v:0");
            args.Add("attached_pic");
        }

        args.Add("-map");
        args.Add("0:a");
        args.Add("-c:a");
        args.Add(spec.AudioEncoder ?? AudioTarget.Resolve(AudioTarget.DefaultCodec).Encoder);

        if (spec.AudioBitrateKbps is { } bitrate)
        {
            args.Add("-b:a");
            args.Add($"{bitrate}k");
        }

        AppendDownmix(args, spec);
        AppendAudioFilter(args, spec);

        // MP4 keeps cover art in its iTunes covr atom, which FFmpeg writes from attached pictures
        // that are JPEG, PNG or BMP. They are copied, so the picture's bytes are the source's own.
        if (!spec.AudioSampleOnly && WritesTagsAfterEncode(spec))
        {
            args.Add("-map");
            args.Add("0:v?");
            args.Add("-c:v");
            args.Add("copy");
            args.Add("-disposition:v");
            args.Add("attached_pic");
        }

        // M4A can retain a timed-lyrics/subtitle stream as mov_text. The other supported audio
        // containers cannot, and their candidates are rejected when such a stream exists.
        if (!spec.AudioSampleOnly && Path.GetExtension(spec.OutputPath).Equals(".m4a", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-map");
            args.Add("0:s?");
            args.Add("-c:s");
            args.Add("mov_text");
        }
    }

    /// <summary>
    /// How a stream copy cuts its window. MP3 seeks its input, which lands on a frame at or just
    /// before the target; its cover art is in the ID3 tag put back after the copy, so the seek loses
    /// no picture. An Ogg seek lands hundreds of milliseconds early and the copy would keep all of it,
    /// so Ogg drops the frames before the window on the way out instead. Lengths are durations from
    /// the first kept frame, since a seek restarts the output timeline at zero.
    /// </summary>
    private sealed record TrimOnlyCopyCut(string? InputSeekSeconds, string? OutputSeekSeconds, string? DurationSeconds);

    private static TrimOnlyCopyCut? ResolveTrimOnlyCopyCut(TranscodeSpec spec)
    {
        if (spec.Kind != MediaKind.Audio || spec.AudioTrimOnly is not { } trimOnly) return null;
        // Never write a file that is the source over again under a trim's name.
        if (spec.SilenceTrim is not { } trim || !trim.TrimsStart && !trim.TrimsEnd)
            throw new InvalidOperationException("A trim-only audio job needs the silence to trim.");
        if (trimOnly.Method != AudioTrimOnlyMethod.StreamCopy) return null;

        var start = Seconds(trim.StartSample, trim.SampleRate);
        var duration = trim.EndSample is { } end ? Seconds(end - trim.StartSample, trim.SampleRate) : null;
        var seeksInput = Path.GetExtension(spec.OutputPath).Equals(".mp3", StringComparison.OrdinalIgnoreCase);
        return seeksInput
            ? new(trim.TrimsStart ? start : null, null, duration)
            : new(null, trim.TrimsStart ? start : null, duration);
    }

    private static string Seconds(long samples, int sampleRate) =>
        ((double)samples / sampleRate).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture);

    private static void AppendTrimOnlyAudioArguments(List<string> args, TranscodeSpec spec, TrimOnlyCopyCut? copyCut)
    {
        var extension = Path.GetExtension(spec.OutputPath).ToLowerInvariant();
        var writesId3After = WritesId3AfterEncode(spec);
        args.Add("-map_metadata");
        args.Add(writesId3After ? "-1" : "0");

        // Cover art is copied as it is; an MP3's goes back with the rest of its ID3 tag. Ogg and WAV
        // cannot carry it, so such files are never trimmed without converting (see AudioTrimOnly).
        if (!writesId3After && extension is not (".opus" or ".ogg" or ".wav"))
        {
            args.Add("-map");
            args.Add("0:v?");
            args.Add("-c:v");
            args.Add("copy");
        }

        args.Add("-map");
        args.Add("0:a");
        args.Add("-c:a");
        args.Add(spec.AudioEncoder ?? "copy");
        // FFmpeg's strongest FLAC setting, so a file encoded again rarely comes out larger.
        if (spec.AudioEncoder == "flac")
        {
            args.Add("-compression_level");
            args.Add("12");
        }

        if (copyCut is null)
        {
            // The exact samples, as a conversion trims them.
            AppendAudioFilter(args, spec);
            return;
        }

        // No ID3v2 or ID3v1 tag at all: the source's own go around the audio after the copy. FFmpeg
        // still writes the LAME header frame, which is audio, and carries the cut's encoder delay.
        if (writesId3After) args.AddRange(["-id3v2_version", "0", "-write_id3v1", "0"]);

        if (copyCut.OutputSeekSeconds is { } outputSeek)
        {
            args.Add("-ss");
            args.Add(outputSeek);
        }

        if (copyCut.DurationSeconds is { } duration)
        {
            args.Add("-t");
            args.Add(duration);
        }
    }

    private static void AppendImageArguments(List<string> args, TranscodeSpec spec)
    {
        var encoder = spec.ImageEncoder ?? ImageTarget.Resolve(ImageTarget.DefaultFormat).Encoder;

        // Fail loudly before emitting a command for an unknown encoder, rather than producing a
        // malformed encode. Resolving the quality args up front validates the encoder is wired.
        var quality = spec.ImageQuality ?? ImageTarget.DefaultQuality;
        var qualityArgs = ImageQualityArguments(encoder, quality);

        // Carry the source image's EXIF/ICC profile and other metadata into the output. (Some
        // encoders, e.g. libwebp, drop it anyway; the portable marker is re-applied post-encode.)
        args.Add("-map_metadata");
        args.Add("0");

        if (spec.ImageTileGridGroupIndex is { } tileGridIndex)
        {
            // Tiled still containers (such as Apple HEIC) store the full image as a Tile Grid stream
            // group; -map 0:v:0 would select only the first tile (e.g. 512x512) and silently crop the
            // photo. Routing the group through -filter_complex stitches every tile, applies its
            // clean-aperture crop and Display Matrix rotation, and chains any downscale cleanly.
            var filter = string.IsNullOrWhiteSpace(spec.ImageScaleFilter)
                ? $"[0:g:{tileGridIndex}]null[outv]"
                : $"[0:g:{tileGridIndex}]{spec.ImageScaleFilter}[outv]";
            args.Add("-filter_complex");
            args.Add(filter);
            args.Add("-map");
            args.Add("[outv]");
        }
        else
        {
            // Take just the primary picture stream (an animated GIF is one multi-frame stream),
            // ignoring any embedded thumbnail.
            args.Add("-map");
            args.Add("0:v:0");

            // An optional downscale runs before the encoder; the resolver builds the scale expression.
            if (!string.IsNullOrWhiteSpace(spec.ImageScaleFilter))
            {
                args.Add("-vf");
                args.Add(spec.ImageScaleFilter);
            }
        }

        args.Add("-c:v");
        args.Add(encoder);

        if (encoder == "libwebp" && spec.ImageLossless)
        {
            args.Add("-lossless");
            args.Add("1");
        }

        args.AddRange(qualityArgs);
    }

    // Each still encoder names and scales its quality control differently. Optimisarr exposes a
    // single 0–100 quality (higher = better) per library; map it onto each encoder's native scale.
    private static IReadOnlyList<string> ImageQualityArguments(string encoder, int quality)
    {
        var q = Math.Clamp(quality, 0, 100);
        return encoder switch
        {
            // libwebp takes 0–100 directly (higher is better).
            "libwebp" => new[] { "-quality", q.ToString() },
            // mjpeg uses -q:v 2 (best) … 31 (worst); invert and scale our 0–100 onto that range.
            "mjpeg" => new[] { "-q:v", JpegQuantizer(q).ToString() },
            _ => throw new NotSupportedException(
                $"Image encoding for encoder '{encoder}' is not implemented yet.")
        };
    }

    internal static int JpegQuantizer(int quality) => MapToRange(quality, bestAt100: 2, worstAt0: 31);

    // Linearly map a 0–100 quality (higher = better) onto an encoder scale where a lower number is
    // better: quality 100 → bestAt100, quality 0 → worstAt0.
    private static int MapToRange(int quality, int bestAt100, int worstAt0) =>
        (int)Math.Round(worstAt0 + (bestAt100 - worstAt0) * (quality / 100.0));

    private static bool IsMp4Family(string outputPath) => Mp4TagReader.IsMp4Family(outputPath);

    /// <summary>
    /// A music file written as MP4, whose marker and the tags FFmpeg has no iTunes atom for are
    /// written into its tag list after the encode (see <see cref="Mp4TagCarryOver"/>).
    /// </summary>
    public static bool WritesTagsAfterEncode(TranscodeSpec spec) => spec.Kind == MediaKind.Audio && IsMp4Family(spec.OutputPath);

    /// <summary>
    /// A video whose source's own tags and cover art are written into it after the encode, on this
    /// server, in place of the tags FFmpeg would write (see <see cref="TranscodeSpec.CopiesSourceMp4Tags"/>).
    /// A picture-only comparison carries no tags.
    /// </summary>
    public static bool CopiesSourceMp4TagsAfterEncode(TranscodeSpec spec) =>
        spec.CopiesSourceMp4Tags && !spec.VideoOnly && spec.Kind is not (MediaKind.Audio or MediaKind.Image) && IsMp4Family(spec.OutputPath);

    /// <summary>
    /// A trim-only MP3 copy is written with no tags, and its source's own ID3 tags and the marker are
    /// put around it before it is verified (see <see cref="Id3TagSplice"/>).
    /// </summary>
    public static bool WritesId3AfterEncode(TranscodeSpec spec) =>
        spec.Kind == MediaKind.Audio
        && spec.AudioTrimOnly is { Method: AudioTrimOnlyMethod.StreamCopy }
        && Path.GetExtension(spec.OutputPath).Equals(".mp3", StringComparison.OrdinalIgnoreCase);

    // The hardware family is inferred from the resolved encoder name, so quality and device
    // arguments stay correct whatever codec was selected (e.g. h264_vaapi vs hevc_vaapi).
    private enum EncoderFamily { Cpu, Nvenc, Qsv, Vaapi, VideoToolbox, Amf }

    private static EncoderFamily FamilyOf(string encoder) =>
        encoder.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase) ? EncoderFamily.Nvenc
        : encoder.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase) ? EncoderFamily.Qsv
        : encoder.EndsWith("_vaapi", StringComparison.OrdinalIgnoreCase) ? EncoderFamily.Vaapi
        : encoder.EndsWith("_videotoolbox", StringComparison.OrdinalIgnoreCase) ? EncoderFamily.VideoToolbox
        : encoder.EndsWith("_amf", StringComparison.OrdinalIgnoreCase) ? EncoderFamily.Amf
        : EncoderFamily.Cpu;

    // Apple's encoders take constant quality as -q:v on a 1–100 scale where higher is better, the
    // inverse of CRF. A straight line through the two ranges keeps the operator's number meaning
    // "lower is better" everywhere else; the VMAF gate, not this mapping, is what guarantees the
    // result, and real-hardware calibration of the line is still owed (see the roadmap).
    private static int VideoToolboxQuality(int crf) => Math.Clamp(100 - 2 * crf, 1, 100);

    // VAAPI/QSV need a hardware device declared before the input. The render node is the
    // conventional default; CUDA uses the first GPU exposed to the container.
    private const string DefaultRenderDevice = "/dev/dri/renderD128";

    private static void AppendHardwareDeviceInit(List<string> args, EncoderFamily family, bool hardwareDecode)
    {
        switch (family)
        {
            case EncoderFamily.Nvenc when hardwareDecode:
                // Let FFmpeg select the source codec's NVDEC implementation and keep its CUDA
                // frames on the GPU for NVENC. This is the NVIDIA-documented zero-copy path;
                // forcing a *_cuvid decoder would unnecessarily couple the command to the codec.
                args.Add("-hwaccel");
                args.Add("cuda");
                args.Add("-hwaccel_output_format");
                args.Add("cuda");
                break;
            case EncoderFamily.VideoToolbox when hardwareDecode:
                // Decode with VideoToolbox but leave the frames in system memory: without an
                // output format ffmpeg downloads them, so every software filter here still works
                // and the encoder uploads once. Apple's zero-copy path is not needed for the
                // encoder to be fast, and a proven software-filter graph is worth more.
                args.Add("-hwaccel");
                args.Add("videotoolbox");
                break;
            case EncoderFamily.Vaapi:
                args.Add("-vaapi_device");
                args.Add(DefaultRenderDevice);
                if (hardwareDecode)
                {
                    // Decode on the GPU and keep the frames there as VAAPI surfaces so the
                    // encoder consumes them directly (no software decode, no upload).
                    args.Add("-hwaccel");
                    args.Add("vaapi");
                    args.Add("-hwaccel_output_format");
                    args.Add("vaapi");
                }
                break;
            case EncoderFamily.Qsv:
                args.Add("-init_hw_device");
                args.Add("qsv=hw");
                args.Add("-filter_hw_device");
                args.Add("hw");
                if (hardwareDecode)
                {
                    // As above, but for QSV: decoded frames stay on the GPU as QSV surfaces.
                    args.Add("-hwaccel");
                    args.Add("qsv");
                    args.Add("-hwaccel_output_format");
                    args.Add("qsv");
                }
                break;
            case EncoderFamily.Amf:
                // AMF on Windows initialises its device implicitly from the first AMD adapter the
                // ffmpeg build finds, so no -init_hw_device is required. AMF encodes from system-memory
                // frames (software decode + GPU encode, the proven path), which is why this family is
                // not included in the hardware-decode set and needs no device declaration at all.
                break;
        }
    }

    /// <summary>
    /// The GOP length, as <c>-g</c>, which libx264, libx265, SVT-AV1, NVENC, QSV, VA-API,
    /// VideoToolbox and AMD AMF each read as their maximum keyframe distance. No minimum and no
    /// scene-cut option go with it, so each encoder handles cuts as it always has: most add a
    /// keyframe there, VideoToolbox does not and places them only at the interval. With the
    /// encoder default, VideoToolbox alone still receives a length, because FFmpeg would give it 12
    /// frames (see <see cref="KeyframeInterval.VideoToolboxDefaultFrames"/>).
    /// </summary>
    internal static void AppendKeyframeInterval(List<string> args, string encoder, TranscodeSpec spec)
    {
        if ((spec.KeyframeIntervalFrames ?? EncoderDefaultFrames(encoder)) is not { } frames)
        {
            return;
        }

        if (frames is < 1 or > KeyframeInterval.MaximumFrames)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), frames, "The keyframe interval is outside the supported range.");
        }

        args.Add("-g");
        args.Add(frames.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static int? EncoderDefaultFrames(string encoder) =>
        FamilyOf(encoder) == EncoderFamily.VideoToolbox ? KeyframeInterval.VideoToolboxDefaultFrames : null;

    // A single 0-51-ish quality knob per encoder family. Software x264/x265/SVT-AV1 take -crf;
    // NVENC VBR + -cq with -b:v 0 and no -maxrate passes maxBitRate = 0 to the NVIDIA SDK, which
    // silently applies an internal ~10-12 Mbps bitrate ceiling on 1080p streams (#666). Passing an
    // explicit high ceiling lifts that hidden cap while leaving simple scenes untouched and still
    // yielding to any operator-configured MaxBitrateKbps.
    private const string NvencUncappedMaxRate = "500000k";

    // the hardware encoders each name constant quality differently and reject -crf.
    internal static void AppendQualityArguments(List<string> args, string encoder, int? crf, bool hasExplicitMaxBitrate = false)
    {
        if (crf is not { } quality)
        {
            return;
        }

        var q = quality.ToString();
        switch (FamilyOf(encoder))
        {
            case EncoderFamily.Nvenc:
                // Constant-quality VBR with no target bitrate cap.
                args.AddRange(["-rc", "vbr", "-cq", q, "-b:v", "0"]);
                if (!hasExplicitMaxBitrate)
                {
                    args.AddRange(["-maxrate", NvencUncappedMaxRate]);
                }
                break;
            case EncoderFamily.Qsv:
                args.AddRange(["-global_quality", q]);
                break;
            case EncoderFamily.Vaapi when string.Equals(encoder, "av1_vaapi", StringComparison.OrdinalIgnoreCase):
                // av1_vaapi has no -qp option, so FFmpeg would ignore it and encode at its own default
                // whatever the library asked for (#605). It reads constant quality from
                // -global_quality on AV1's 0-255 quantiser index instead.
                args.AddRange(["-rc_mode", "CQP", "-global_quality", Av1QuantiserIndex(quality)]);
                break;
            case EncoderFamily.Vaapi:
                args.AddRange(["-rc_mode", "CQP", "-qp", q]);
                break;
            case EncoderFamily.Amf:
                // Constant quantisation, the only AMF mode that maps a 0-51 quality number faithfully;
                // -rc cqp with the same QP on I and P frames, mirroring the VAAPI CQP path.
                args.AddRange(["-rc", "cqp", "-qp_i", q, "-qp_p", q]);
                break;
            case EncoderFamily.VideoToolbox:
                args.AddRange(["-q:v", VideoToolboxQuality(quality).ToString()]);
                break;
            default:
                args.AddRange(["-crf", q]);
                break;
        }
    }

    // Four index steps per quality step: SVT-AV1 maps its own 0-63 CRF onto the AV1 index the same
    // way, and Intel VA-API output measured at 4x tracked SVT-AV1's size and VMAF at equal numbers.
    // FFmpeg treats 0 as "unset" and falls back to its default, so the floor is 1.
    private static string Av1QuantiserIndex(int quality) =>
        Math.Clamp(quality * 4, 1, 255).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string EncoderFor(string videoCodec) => videoCodec.Trim().ToLowerInvariant() switch
    {
        "hevc" or "h265" or "x265" => "libx265",
        "h264" or "avc" or "x264" => "libx264",
        "av1" => "libsvtav1",
        var other => throw new ArgumentOutOfRangeException(
            nameof(videoCodec), other, "No known ffmpeg encoder for this target codec.")
    };
}
