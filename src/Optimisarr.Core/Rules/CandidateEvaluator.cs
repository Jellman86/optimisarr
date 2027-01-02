using System.Globalization;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Core.Rules;

/// <summary>
/// Decides whether a probed file should be optimised under a set of rules, without
/// ever running FFmpeg. Pure and deterministic so the candidate list is fully unit
/// tested. Checks run cheapest-and-most-explicit first, so the returned reason is
/// the one most useful to the operator.
/// </summary>
public static class CandidateEvaluator
{
    public static CandidateDecision Evaluate(MediaProperties media, RuleSettings rules)
    {
        // A file Optimisarr has already produced carries its fingerprint in the container
        // metadata. Honour it first and unconditionally: the mark travels with the file, so
        // this holds even on another machine or after the queue history has been cleared.
        if (!string.IsNullOrWhiteSpace(media.OptimisedMarker))
        {
            return CandidateDecision.Skipped("Already optimised by Optimisarr (file is tagged)");
        }

        // A shared inode is a reason to leave a file alone whatever kind it is and whatever the
        // profile would do to it, because every path ends in a replacement. Checked after the
        // optimised marker because that answer is terminal, while a link count can change tomorrow.
        if (rules.ExcludeHardLinkedFiles)
        {
            if (media.HardLinkCount is not { } links)
            {
                return CandidateDecision.Skipped(
                    "Hardlink count could not be determined — excluded because this library excludes hardlinked files");
            }

            if (links > 1)
            {
                return CandidateDecision.Skipped(
                    $"Hardlinked ({links} names share this file) — replacing it would change the other copies");
            }
        }

        // A codec the operator has named is left alone whatever the profile would do to it. This
        // is checked before the per-kind rules so it beats both the same-codec and the
        // already-efficient skips: those infer that a re-encode would not pay, while this records
        // that one is not wanted, and the operator's own reason is the more useful one to report.
        if (rules.SkipSourceCodecs.Count > 0
            && DefiningCodec(media) is { } sourceCodec
            && rules.SkipSourceCodecs.Any(excluded =>
                string.Equals(excluded.Trim(), sourceCodec, StringComparison.OrdinalIgnoreCase)))
        {
            return CandidateDecision.Skipped($"{sourceCodec} sources are excluded by this library's rules");
        }

        // So is a folder or name the operator has excluded: the page promises it for any file.
        var excludedSegment = rules.ExcludePathSegments.FirstOrDefault(segment =>
            media.RelativePath.Contains(segment, StringComparison.OrdinalIgnoreCase));
        if (excludedSegment is not null)
        {
            return CandidateDecision.Skipped($"Path excluded by rule: \"{excludedSegment}\"");
        }

        // Track cleanup is defined only for video containers. An "Other" library can contain
        // audio and images too, but selecting this profile must never route those files through
        // their independent lossy encode pipelines.
        if (rules.Profile == RuleProfile.TrackCleanup && media.Kind != MediaKind.Video)
        {
            return CandidateDecision.Skipped("Track cleanup applies only to video files");
        }

        // Each media kind has its own eligibility rules.
        return media.Kind switch
        {
            MediaKind.Audio => EvaluateAudio(media, rules),
            MediaKind.Image => EvaluateImage(media, rules),
            _ => EvaluateVideo(media, rules)
        };
    }

    // The codec that drives a file's eligibility, and so the one a source-codec exclusion means:
    // the audio codec for an audio file, and otherwise the video codec — which is where the probe
    // records a still image's picture codec too. Null when the file has not been probed, leaving
    // it to the per-kind rules to give their own clearer reason.
    private static string? DefiningCodec(MediaProperties media)
    {
        var codec = media.Kind == MediaKind.Audio ? media.AudioCodec : media.VideoCodec;
        return string.IsNullOrWhiteSpace(codec) ? null : codec;
    }

    private static CandidateDecision EvaluateImage(MediaProperties media, RuleSettings rules)
    {
        // An image's still-picture codec is captured as the file's VideoCodec by the probe.
        if (string.IsNullOrEmpty(media.VideoCodec))
        {
            return CandidateDecision.Skipped("No image data detected");
        }

        // Animated-capable formats must have a proven single frame. ffprobe can omit nb_frames
        // for animated WebP, and treating "unknown" as a still would flatten it silently.
        if (ImageSafety.RequiresKnownFrameCount(media.VideoCodec) && media.FrameCount is null)
        {
            return CandidateDecision.Skipped("Frame count could not be proven for an animated-capable image");
        }

        if (media.FrameCount is > 1)
        {
            return CandidateDecision.Skipped($"Animated image ({media.FrameCount} frames) — not optimised");
        }

        if (media.SizeBytes < ImageTarget.MinFileSizeBytes)
        {
            return CandidateDecision.Skipped($"Below minimum size ({FormatSize(ImageTarget.MinFileSizeBytes)})");
        }

        if (ImageTarget.IsAlreadyInFormat(media.VideoCodec, rules.TargetImageFormat))
        {
            return CandidateDecision.Skipped($"Already {rules.TargetImageFormat} (no expected saving)");
        }

        if (ImageSafety.MayContainMultiplePages(media.VideoCodec))
        {
            return CandidateDecision.Skipped("TIFF multi-page status cannot be proven safely");
        }

        var sourceIsLossless = ImageTarget.IsLossless(media.VideoCodec);
        if (!sourceIsLossless && !rules.ReencodeLossyImages)
        {
            return CandidateDecision.Skipped(
                $"{media.VideoCodec} is already a compressed (lossy) image — left untouched");
        }

        if (ImageSafety.TargetDropsAlpha(rules.TargetImageFormat)
            && ImageSafety.MayContainAlpha(media.PixelFormat))
        {
            return CandidateDecision.Skipped("Target format cannot safely preserve the source alpha channel");
        }

        if (ImageSafety.TargetDropsHighBitDepth(rules.TargetImageFormat)
            && ImageSafety.IsHighBitDepth(media.PixelFormat, media.BitsPerRawSample))
        {
            return CandidateDecision.Skipped("Target format cannot safely preserve the source bit depth");
        }

        if (sourceIsLossless)
        {
            if (ImageSafety.TargetIsLossy(rules.TargetImageFormat) && !rules.ReencodeLossyImages)
            {
                return CandidateDecision.Skipped(
                    $"{media.VideoCodec} → {rules.TargetImageFormat} is a lossy conversion; explicit opt-in required");
            }

            return CandidateDecision.Eligible($"{media.VideoCodec} → {rules.TargetImageFormat}");
        }

        return CandidateDecision.Eligible($"{media.VideoCodec} → {rules.TargetImageFormat}");
    }

    private static CandidateDecision EvaluateAudio(MediaProperties media, RuleSettings rules)
    {
        if (string.IsNullOrEmpty(media.AudioCodec))
        {
            return CandidateDecision.Skipped("No audio stream detected");
        }

        var conversion = EvaluateAudioConversion(media, media.AudioCodec, rules);
        if (conversion.IsEligible || !rules.TrimAudioSilence || !rules.TrimSilenceWithoutConverting)
        {
            return conversion;
        }

        // Every reason not to convert is about the conversion, so none of them stops a trim that
        // keeps the file's format. The size floor goes too: it asks whether a conversion saves
        // enough, and a trim is asked for to remove silence, not to save space.
        var trimOnly = AudioTrimOnly.Decide(media.AudioCodec, media.RelativePath, media.AttachedPictureCount, media.TrimOnlyTagRefusal);
        return trimOnly.Plan is null
            ? CandidateDecision.Skipped($"{conversion.Reason}. {trimOnly.Reason}")
            : CandidateDecision.Eligible(trimOnly.Reason) with { TrimsOnly = true };
    }

    /// <summary>
    /// How a music file that is not converted has its silence trimmed, or null when it is converted
    /// or not trimmed at all. The same decision as <see cref="Evaluate"/>, for the job to act on.
    /// </summary>
    public static AudioTrimOnlyPlan? TrimOnlyPlanFor(MediaProperties media, RuleSettings rules) =>
        media.Kind == MediaKind.Audio && EvaluateAudio(media, rules).TrimsOnly
            ? AudioTrimOnly.Decide(media.AudioCodec, media.RelativePath, media.AttachedPictureCount, media.TrimOnlyTagRefusal).Plan
            : null;

    private static CandidateDecision EvaluateAudioConversion(MediaProperties media, string audioCodec, RuleSettings rules)
    {
        if (media.SizeBytes < AudioTarget.MinFileSizeBytes)
        {
            return CandidateDecision.Skipped($"Below minimum size ({FormatSize(AudioTarget.MinFileSizeBytes)})");
        }

        if (string.Equals(media.AudioCodec, rules.TargetAudioCodec, StringComparison.OrdinalIgnoreCase))
        {
            return CandidateDecision.Skipped($"Already {rules.TargetAudioCodec} (no expected saving)");
        }

        // The shipped FFmpeg keeps an attached picture in MP3 (APIC) and M4A (covr). Ogg Opus would
        // need METADATA_BLOCK_PICTURE comment translation. Fail before queueing instead of relying
        // on the later verification gate to catch predictable loss.
        if (rules.TargetAudioCodec.Equals("opus", StringComparison.OrdinalIgnoreCase)
            && media.AttachedPictureCount > 0)
        {
            return CandidateDecision.Skipped(
                $"{rules.TargetAudioCodec} cannot safely preserve embedded cover art with the shipped FFmpeg; choose AAC or MP3 for this library");
        }

        if (!rules.TargetAudioCodec.Equals("aac", StringComparison.OrdinalIgnoreCase)
            && media.SubtitleTrackCount > 0)
        {
            return CandidateDecision.Skipped(
                $"{rules.TargetAudioCodec} cannot preserve the embedded timed lyrics/subtitle stream");
        }

        if (!AudioTarget.CanEncodeChannels(
                rules.TargetAudioCodec, media.MaxAudioChannels, rules.DownmixToStereo))
        {
            return CandidateDecision.Skipped(
                $"{rules.TargetAudioCodec} cannot safely encode the {media.MaxAudioChannels}-channel layout; enable stereo downmix or choose another codec");
        }

        var targetBitrate = AudioTarget.EffectiveBitrateKbps(
            rules.AudioBitrateKbps, media.MaxAudioChannels, rules.DownmixToStereo);

        // Lossless sources are always worth re-encoding: a large saving with no audible loss.
        if (AudioTarget.IsLossless(audioCodec))
        {
            return CandidateDecision.Eligible($"{media.AudioCodec} → {rules.TargetAudioCodec}");
        }

        // The source is already lossy. By default it is left untouched, since re-encoding lossy
        // audio adds generational loss for little gain.
        if (!rules.ReencodeLossyAudio)
        {
            return CandidateDecision.Skipped($"{media.AudioCodec} is already a space-efficient (lossy) codec — left untouched");
        }

        // The library has opted in to re-encoding lossy audio, but only when it genuinely saves
        // space. Without a known source bitrate we cannot prove a saving, so stay conservative.
        if (media.AudioBitrateKbps is not { } sourceKbps)
        {
            return CandidateDecision.Skipped($"{media.AudioCodec} source bitrate unknown — cannot confirm a saving, left untouched");
        }

        if (!AudioTarget.LossyReencodeSaves(sourceKbps, targetBitrate))
        {
            return CandidateDecision.Skipped(
                $"{media.AudioCodec} at {sourceKbps} kbps is not far enough above the {targetBitrate} kbps target to save space — left untouched");
        }

        return CandidateDecision.Eligible(
            $"{media.AudioCodec} {sourceKbps} kbps → {rules.TargetAudioCodec} {targetBitrate} kbps");
    }

    private static CandidateDecision EvaluateVideo(MediaProperties media, RuleSettings rules)
    {
        if (string.IsNullOrEmpty(media.VideoCodec))
        {
            return CandidateDecision.Skipped("No video stream detected (not probed, or audio-only)");
        }

        if (rules.Hdr == HdrHandling.Exclude && media.IsHdr)
        {
            return CandidateDecision.Skipped("HDR / Dolby Vision excluded by this library's rules");
        }

        // Dolby Vision needs its dynamic-metadata RPU to render correctly. Re-encoding or tone-mapping
        // it without that RPU degrades it to HDR10/SDR at best, and a Profile 5 source (no HDR10 base
        // layer) comes out green/pink. With the perceptual gate off by default there is no backstop, so
        // a DV source is left untouched unless the library opts in — even when HDR is otherwise
        // tone-mapped or preserved, because neither path carries the DV layer.
        if (rules.TargetVideoCodec is not null
            && media.IsDolbyVision
            && !rules.OptimiseDolbyVision)
        {
            return CandidateDecision.Skipped(
                "Dolby Vision — re-encoding would drop the DV layer and risk a colour shift (Profile 5); left untouched");
        }

        // Only a re-encode turns woven fields into progressive pictures. Track cleanup copies the
        // video stream, so it stays available for these files.
        if (rules.TargetVideoCodec is not null && !rules.DeinterlaceVideo && VideoFieldOrder.IsInterlaced(media.FieldOrder))
        {
            return CandidateDecision.Skipped(VideoFieldOrder.RefusalFor(media.FieldOrder!));
        }

        // The shipped FFmpeg copies a Matroska cover in as an ordinary video track, and cannot write an
        // MP4's cover art into a file of another kind, so the artwork check would refuse every such
        // result (#598). Skip before encoding, as the Opus rule does, rather than spend an encode and
        // count a failure. From one MP4-family file into another, the source's own boxes are copied.
        if (rules.TargetVideoCodec is not null && CoverArtRefusal(media, rules, "re-encoded") is { } coverArt)
        {
            return coverArt;
        }

        if (media.SizeBytes < rules.MinFileSizeBytes)
        {
            return CandidateDecision.Skipped(
                $"Below minimum size ({FormatSize(rules.MinFileSizeBytes)})");
        }

        if (rules.MaxHeight is { } maxHeight && media.Height is { } height && height > maxHeight)
        {
            return CandidateDecision.Skipped($"Resolution {height}p above limit ({maxHeight}p)");
        }

        if (IsH264(rules.TargetVideoCodec))
        {
            var sourceBitDepth = PixelFormatInfo.Parse(media.PixelFormat, media.BitsPerRawSample)?.BitDepth;
            if (sourceBitDepth is null)
            {
                return CandidateDecision.Skipped(
                    "Source bit depth could not be confirmed. Re-probe the file before using Compatibility H.264, " +
                    "or choose Balanced HEVC or Efficiency AV1");
            }

            if (sourceBitDepth is > 8)
            {
                return CandidateDecision.Skipped(
                    $"Compatibility H.264 is limited to 8-bit sources; this source is {sourceBitDepth}-bit. " +
                    "Choose Balanced HEVC or Efficiency AV1 to preserve its bit depth");
            }
        }

        // Profiles with no target codec never re-encode; they act on containers and,
        // when kept-languages rules are set, on unwanted tracks. Unknown languages stay
        // conservative: no data, no removal.
        if (rules.TargetVideoCodec is null)
        {
            // A copy keeps the Dolby Vision RPU in the video, but the shipped FFmpeg writes the
            // configuration that tells a player to use it into MP4 only under -strict unofficial,
            // and into MOV never. Copied there, the file would lose Dolby Vision and the
            // "Dolby Vision kept" check would refuse it only after a full rewrite.
            // Checked only where there is work to do, so a file with nothing to change keeps that reason.
            var copyContainer = rules.TargetContainer is null
                ? Path.GetExtension(media.RelativePath)
                : Queue.OutputContainer.For(rules.TargetContainer, media.RelativePath);
            var copyRefusal = media.IsDolbyVision && TranscodeSpecResolver.IsMp4Container(copyContainer)
                ? CandidateDecision.Skipped(
                    "Dolby Vision — copying it into an MP4 file would drop its Dolby Vision information; left untouched")
                // A copy turns a Matroska cover into an ordinary video track, or loses an MP4's cover
                // art in a file of another kind, and the artwork check would refuse the rewrite (#598).
                : CoverArtRefusal(media, rules, "copied");

            var audioRemovals = media.AudioLanguages is null
                ? (IReadOnlyList<int>)Array.Empty<int>()
                : Queue.AudioTrackSelection.SelectRemovals(media.AudioLanguages, rules.KeepAudioLanguages);
            var subtitleRemovals = media.SubtitleLanguages is null
                ? (IReadOnlyList<int>)Array.Empty<int>()
                : Queue.SubtitleTrackSelection.SelectRemovals(media.SubtitleLanguages, rules.KeepSubtitleLanguages);

            // Track cleanup: the only work this profile does is removing unwanted tracks,
            // so eligibility is exactly "is there anything to remove".
            if (rules.TargetContainer is null)
            {
                if (rules.KeepAudioLanguages.Count == 0 && rules.KeepSubtitleLanguages.Count == 0)
                {
                    return CandidateDecision.Skipped(
                        "No kept audio or subtitle languages configured — nothing to remove");
                }

                if (audioRemovals.Count + subtitleRemovals.Count > 0)
                {
                    return copyRefusal ?? RemovalDecision(media, rules, audioRemovals, subtitleRemovals);
                }

                var languagesUnknown =
                    (rules.KeepAudioLanguages.Count > 0 && media.AudioLanguages is null)
                    || (rules.KeepSubtitleLanguages.Count > 0 && media.SubtitleLanguages is null);
                return CandidateDecision.Skipped(languagesUnknown
                    ? "Track languages not captured yet — re-probe the file to evaluate the kept-languages rule"
                    : "No removable tracks (all tracks match the kept languages or are unknown)");
            }

            var targetContainer = Queue.OutputContainer.For(rules.TargetContainer, media.RelativePath)!;
            var removalPlanKnown =
                (rules.KeepAudioLanguages.Count == 0 || media.AudioLanguages is not null)
                && (rules.KeepSubtitleLanguages.Count == 0 || media.SubtitleLanguages is not null);
            if (rules.VideoAudioCodec is null && TranscodeSpecResolver.IsMp4Container(targetContainer)
                && removalPlanKnown && audioRemovals.Count + subtitleRemovals.Count == 0
                && media.Container?.Contains("matroska", StringComparison.OrdinalIgnoreCase) == true
                && AudioContainerCompatibility.CopiedAlacNeedsMatroska(Path.GetExtension(media.RelativePath),
                    media.AudioCodecSummary?.Split(',', StringSplitOptions.TrimEntries), []))
                return CandidateDecision.Skipped(AudioContainerCompatibility.AlacRemuxNoChangeReason);

            var keyword = ContainerKeyword(targetContainer);
            var alreadyClean = media.Container is not null &&
                media.Container.Contains(keyword, StringComparison.OrdinalIgnoreCase);

            if (!alreadyClean)
            {
                return copyRefusal ?? CandidateDecision.Eligible($"Remux to {targetContainer} ({media.Container} → {targetContainer})");
            }

            // A container-clean file can still carry tracks the kept-languages rules remove;
            // stripping them (a stream copy, no re-encode) is part of this profile's cleanup.
            return audioRemovals.Count + subtitleRemovals.Count > 0
                ? copyRefusal ?? RemovalDecision(media, rules, audioRemovals, subtitleRemovals)
                : CandidateDecision.Skipped($"Already in the target container ({targetContainer})");
        }

        if (string.Equals(media.VideoCodec, rules.TargetVideoCodec, StringComparison.OrdinalIgnoreCase))
        {
            // A file already in the target codec normally has nothing to gain. But an oversized
            // same-codec file (e.g. a huge HEVC remux under an HEVC target) can still shrink a lot
            // when re-encoded at the profile's CRF, so a library may opt in by size. The size-saving
            // verification gate still rejects an output that fails to shrink, so the original is safe.
            if (rules.ReencodeSameCodecAboveBytes is { } threshold && media.SizeBytes >= threshold)
            {
                return CandidateDecision.Eligible(
                    $"Already {rules.TargetVideoCodec} but {FormatSize(media.SizeBytes)} ≥ {FormatSize(threshold)} — re-encoding to shrink");
            }

            return CandidateDecision.Skipped($"Already {rules.TargetVideoCodec} (no expected saving)");
        }

        // A source already encoded so efficiently that re-encoding it to the target codec is unlikely
        // to shrink it is skipped here, rather than transcoded and then rejected by the size-saving
        // gate (wasting GPU/CPU time). Measured as bits per pixel-second so it holds across
        // resolutions and frame rates; only applied when the profile sets a floor and the bitrate can
        // actually be measured.
        if (rules.MinSourceBitsPerPixelSecond is { } floor
            && BitsPerPixelSecond(media) is { } density
            && density < floor)
        {
            return CandidateDecision.Skipped(
                $"Already efficiently encoded ({FormatBitrate(media)} at {media.Height}p) — re-encoding is unlikely to save space");
        }

        return CandidateDecision.Eligible($"{media.VideoCodec} → {rules.TargetVideoCodec}");
    }

    /// <summary>
    /// True when optimising the file would only remove tracks, copying every kept stream as it is:
    /// track cleanup, or a remux clean-up of a file already in its target container whose audio is
    /// copied. These are the jobs a library's minimum track-removal saving governs, since rewriting
    /// the whole file is all they cost and the removed tracks are all they save.
    /// </summary>
    public static bool OnlyRemovesTracks(MediaProperties media, RuleSettings rules)
    {
        if (rules.TargetVideoCodec is not null || rules.VideoAudioCodec is not null)
        {
            return false;
        }

        if (rules.TargetContainer is null)
        {
            return true;
        }

        var target = Queue.OutputContainer.For(rules.TargetContainer, media.RelativePath);
        return target is not null
            && media.Container?.Contains(ContainerKeyword(target), StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>What removing these tracks would save, from the sizes the inventory recorded.</summary>
    public static TrackRemovalSaving RemovalSavingOf(
        MediaProperties media, IReadOnlyList<int> audioRemovals, IReadOnlyList<int> subtitleRemovals) =>
        TrackRemovalSaving.Measure(media.SizeBytes, media.AudioTrackBytes, audioRemovals, media.SubtitleTrackBytes, subtitleRemovals);

    // A file with tracks to remove is offered unless the library sets a minimum saving that this
    // rewrite does not meet — or that cannot be checked, because a guess is no reason to rewrite.
    private static CandidateDecision RemovalDecision(
        MediaProperties media, RuleSettings rules, IReadOnlyList<int> audioRemovals, IReadOnlyList<int> subtitleRemovals)
    {
        var reason = RemovalReason(media, audioRemovals, subtitleRemovals);
        var minimum = TrackSavingMinimum.Of(rules);
        if (!minimum.IsSet || !OnlyRemovesTracks(media, rules))
        {
            return CandidateDecision.Eligible(reason);
        }

        var saving = RemovalSavingOf(media, audioRemovals, subtitleRemovals);
        return minimum.Refusal(saving) is { } refusal
            ? CandidateDecision.Skipped(refusal)
            : CandidateDecision.Eligible($"{reason} — saves {saving.Describe()}");
    }

    // Names the languages being removed, not just counts, so the inventory and the
    // queue answer "why is this file here?" at a glance.
    private static string RemovalReason(
        MediaProperties media, IReadOnlyList<int> audioRemovals, IReadOnlyList<int> subtitleRemovals)
    {
        var parts = new List<string>(2);
        if (audioRemovals.Count > 0)
        {
            parts.Add(DescribeRemovals("audio", media.AudioLanguages!, audioRemovals));
        }
        if (subtitleRemovals.Count > 0)
        {
            parts.Add(DescribeRemovals("subtitle", media.SubtitleLanguages!, subtitleRemovals));
        }

        return $"Remove {string.Join(" + ", parts)} not in the kept languages";
    }

    private static string DescribeRemovals(string kind, IReadOnlyList<string?> languages, IReadOnlyList<int> removals) =>
        $"{removals.Count} {kind} track(s) ({string.Join(", ", removals.Select(index => languages[index] ?? "und"))})";

    // The source bitrate normalised by pixel count (bits per pixel-second): file bitrate ÷
    // (width × height). Null when the duration or resolution needed to compute it is missing, so the
    // caller stays conservative and lets the encode run. The total-file bitrate is used, which
    // slightly overstates the video bitrate and so only ever errs toward keeping a file eligible.
    private static double? BitsPerPixelSecond(MediaProperties media)
    {
        if (media.DurationSeconds is not { } duration || duration <= 0)
        {
            return null;
        }

        if (media.Width is not { } width || media.Height is not { } height || width <= 0 || height <= 0)
        {
            return null;
        }

        return media.SizeBytes * 8.0 / duration / ((double)width * height);
    }

    private static string FormatBitrate(MediaProperties media)
    {
        var megabitsPerSecond = media.SizeBytes * 8.0 / media.DurationSeconds!.Value / 1_000_000.0;
        return $"~{megabitsPerSecond.ToString("0.0", CultureInfo.InvariantCulture)} Mbps";
    }

    // ffprobe reports the demuxer's format_name (e.g. "matroska,webm"), which uses
    // long names rather than the file extension the operator picks as the target.
    private static string ContainerKeyword(string targetContainer) =>
        targetContainer.Trim().ToLowerInvariant() switch
        {
            "mkv" => "matroska",
            "mka" => "matroska",
            "m4v" => "mp4",
            var other => other
        };

    private static bool IsH264(string? codec) => codec?.Trim().ToLowerInvariant() is "h264" or "avc" or "x264";

    private static string FormatSize(long bytes)
    {
        const long megabyte = 1024L * 1024L;
        const long gigabyte = megabyte * 1024L;

        return bytes >= gigabyte
            ? $"{(bytes / (double)gigabyte).ToString("0.#", CultureInfo.InvariantCulture)} GB"
            : $"{(bytes / (double)megabyte).ToString("0.#", CultureInfo.InvariantCulture)} MB";
    }

    /// <summary>
    /// Why a video's cover art would not come through, or null. From one MP4-family file into
    /// another, the source's own tags and cover art are copied in (see
    /// <see cref="Queue.Mp4MovieTagCarryOver"/>), unless reading them showed they cannot be; the
    /// container is the one the resolver will choose, which can fall back to Matroska.
    /// </summary>
    private static CandidateDecision? CoverArtRefusal(MediaProperties media, RuleSettings rules, string work)
    {
        if (media.AttachedPictureCount == 0) return null;
        var source = Path.GetExtension(media.RelativePath);
        var audioCodecs = media.AudioCodecSummary?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var removedAudio = media.AudioLanguages is null ? [] : AudioTrackSelection.SelectRemovals(media.AudioLanguages, rules.KeepAudioLanguages);
        var output = TranscodeSpecResolver.VideoContainer(rules, media.RelativePath, sourceHasImageSubtitles: false,
            AudioContainerCompatibility.ContainsMp4Incompatible(media.AudioCodecSummary), audioCodecs, removedAudio);
        if (!TranscodeSpecResolver.IsMp4Container(source) || !TranscodeSpecResolver.IsMp4Container(output))
            return CandidateDecision.Skipped(
                $"Embedded cover art — only an MP4, M4V or MOV {work} into MP4 or MOV can keep it, so the file is left untouched (#598)");
        return media.Mp4TagRefusal is { } refusal
            ? CandidateDecision.Skipped($"Embedded cover art — {refusal}, so the file is left untouched (#598)")
            : null;
    }
}
