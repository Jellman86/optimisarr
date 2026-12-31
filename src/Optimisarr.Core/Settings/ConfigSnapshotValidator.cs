using System.Globalization;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Verification;

namespace Optimisarr.Core.Settings;

/// <summary>The outcome of validating a config snapshot: valid, or a list of reasons it was rejected.</summary>
public sealed record ConfigValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static readonly ConfigValidationResult Valid = new(true, []);
}

/// <summary>
/// Pure validation for an imported <see cref="ConfigSnapshot"/>. It checks the
/// schema version, that every setting key is one this build recognises, and that
/// every enum-valued and required field is well formed — so a malformed, tampered,
/// or newer-than-supported file is rejected in full before any of it is written.
/// </summary>
public static class ConfigSnapshotValidator
{
    public static ConfigValidationResult Validate(
        ConfigSnapshot snapshot,
        IReadOnlySet<string> allowedSettingKeys)
    {
        var errors = new List<string>();

        if (snapshot.Version < 1)
        {
            errors.Add($"Unsupported config version {snapshot.Version}.");
        }
        else if (snapshot.Version > ConfigSnapshot.CurrentVersion)
        {
            errors.Add(
                $"Config version {snapshot.Version} was exported by a newer Optimisarr " +
                $"(this build supports up to version {ConfigSnapshot.CurrentVersion}).");
        }

        foreach (var (key, value) in snapshot.Settings)
        {
            if (!allowedSettingKeys.Contains(key))
            {
                errors.Add($"Unknown setting key: {key}.");
            }
            else if (value is null)
            {
                errors.Add($"Setting {key} has no value.");
            }
        }

        var libraryPaths = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < snapshot.Libraries.Count; i++)
        {
            var library = snapshot.Libraries[i];
            var where = $"Library #{i + 1}";
            if (library is null)
            {
                errors.Add($"{where} is empty.");
                continue;
            }

            RequireText(library.Name, $"{where} name", errors);
            RequireText(library.Path, $"{where} path", errors);
            if (!string.IsNullOrWhiteSpace(library.Path) && !libraryPaths.TryAdd(library.Path.Trim(), i + 1))
            {
                errors.Add($"{where} has the same path as library #{libraryPaths[library.Path.Trim()]}.");
            }
            var validMediaType = RequireEnum<MediaType>(
                library.MediaType, $"{where} media type", errors, out var mediaType);
            var validRuleProfile = RequireEnum<RuleProfile>(
                library.RuleProfile, $"{where} rule profile", errors, out var ruleProfile);
            var validQualityStrategy = RequireEnum<VideoQualityStrategy>(
                library.VideoQualityStrategy,
                $"{where} video quality strategy",
                errors,
                out var videoQualityStrategy);
            if (validQualityStrategy && videoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf)
            {
                if (library.VmafQualityGateEnabled != true)
                {
                    errors.Add($"{where} adaptive VMAF quality requires an enabled per-library VMAF target.");
                }
                if ((validMediaType && mediaType is MediaType.Music or MediaType.Photo)
                    || (validRuleProfile
                        && RuleProfileDefaults.For(ruleProfile).TargetVideoCodec is null
                        && string.IsNullOrWhiteSpace(library.TargetVideoCodec)))
                {
                    errors.Add($"{where} adaptive VMAF quality applies only to video re-encode libraries.");
                }
            }
            if (library.AdaptiveAudioQuality == true && (mediaType is not (MediaType.Music or MediaType.Other)
                || library.AudioQualityGateEnabled != true || !AudioQualityGate.ValidLimit(library.MaximumAudioQualityDistance) || library.DownmixToStereo == true))
                errors.Add($"{where} adaptive audio requires an explicit enabled audio target in a music or mixed library.");
            if (library.AdaptiveImageQuality == true && (mediaType is not (MediaType.Photo or MediaType.Other)
                || library.ImagePerceptualGateEnabled != true || !ImagePerceptualQualityGate.ValidLimit(library.MinimumImagePerceptualScore)
                || (!string.IsNullOrWhiteSpace(library.ImageDownscaleMode) && !string.Equals(library.ImageDownscaleMode, "None", StringComparison.OrdinalIgnoreCase))))
                errors.Add($"{where} adaptive images require an explicit enabled image target and no resizing in a photo or mixed library.");
            if (library.AdaptiveSoundtrackQuality == true && (mediaType is MediaType.Music or MediaType.Photo
                || string.IsNullOrWhiteSpace(library.VideoAudioCodec) || string.Equals(library.VideoAudioCodec, "copy", StringComparison.OrdinalIgnoreCase)
                || library.SoundtrackQualityGateEnabled != true || !AudioQualityGate.ValidLimit(library.MaximumSoundtrackQualityDistance)))
                errors.Add($"{where} adaptive soundtracks require re-encoded audio and an enabled explicit soundtrack target.");
            if (library.HdrHandling is not null)
            {
                RequireEnum<HdrHandling>(library.HdrHandling, $"{where} HDR handling", errors);
            }
            if (library.AudioSilenceThresholdDb is { } silenceDb && !Optimisarr.Core.Queue.SilenceTrimSettings.ValidThreshold(silenceDb)
                || library.AudioSilenceMinimumSeconds is { } silenceSeconds && !Optimisarr.Core.Queue.SilenceTrimSettings.ValidMinimum(silenceSeconds))
                errors.Add($"{where} silence trimming: {Optimisarr.Core.Queue.SilenceTrimSettings.RangeError}");
            if (library.KeyframeIntervalSeconds is { } keyframeSeconds && !Optimisarr.Core.Queue.KeyframeInterval.IsValidSeconds(keyframeSeconds))
                errors.Add($"{where} keyframe interval must be between {Optimisarr.Core.Queue.KeyframeInterval.MinimumSeconds} and {Optimisarr.Core.Queue.KeyframeInterval.MaximumSeconds} seconds.");
            if (library.MinimumTrackRemovalSavingPercent is { } trackSavingPercent && !TrackSavingMinimum.ValidPercent(trackSavingPercent)
                || library.MinimumTrackRemovalSavingBytes is { } trackSavingBytes && !TrackSavingMinimum.ValidBytes(trackSavingBytes))
                errors.Add($"{where}: {TrackSavingMinimum.RangeError}");
            if (library.TrimAudioSilence == true
                && (library.AudioQualityReportingEnabled == true || library.AudioQualityGateEnabled == true || library.AdaptiveAudioQuality == true))
                errors.Add($"{where} trims silence, which cannot be combined with audio quality measurement yet.");
            if (library.WorkPlacement is not null)
            {
                RequireEnum<WorkPlacement>(library.WorkPlacement, $"{where} work placement", errors);
            }
            if (library.NoiseReduction is not null)
            {
                RequireEnum<Optimisarr.Core.Queue.NoiseReduction>(library.NoiseReduction, $"{where} noise reduction", errors);
            }
            if (library.SuperResolutionQualityCheck is not null)
            {
                RequireEnum<Optimisarr.Core.SuperResolution.SuperResolutionQualityCheck>(
                    library.SuperResolutionQualityCheck, $"{where} super-resolution quality check", errors);
            }
            if (Optimisarr.Core.SuperResolution.SuperResolutionModelChoice.Validate(
                    library.SuperResolutionEngine, library.SuperResolutionModel, library.SuperResolutionScale) is { } modelProblem)
            {
                errors.Add($"{where}: {modelProblem}");
            }
            if (!EncoderPresetPolicy.TryNormaliseSelection(library.EncoderPreset, out _))
            {
                errors.Add(
                    $"{where} encoder effort must be encoder default, quick, balanced, efficient, or a recognised legacy preset.");
            }
            if (!TrackLanguages.TryNormaliseLanguageList(library.KeepAudioLanguages, out _))
            {
                errors.Add(
                    $"{where} kept audio languages must be comma-separated registered individual ISO 639 codes " +
                    $"and at most {TrackLanguages.MaxLanguageListLength} characters.");
            }
            if (!TrackLanguages.TryNormaliseLanguageList(library.KeepSubtitleLanguages, out _))
            {
                errors.Add(
                    $"{where} kept subtitle languages must be comma-separated registered individual ISO 639 codes " +
                    $"and at most {TrackLanguages.MaxLanguageListLength} characters.");
            }
            if (library.TargetImageFormat is { } targetImageFormat
                && !ImageTarget.IsEncodable(targetImageFormat)
                && !targetImageFormat.Equals("avif", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(
                    $"{where} image target is not supported: {targetImageFormat}. " +
                    $"Expected one of {string.Join(", ", ImageTarget.EncodableFormats)}.");
            }
            if (RequireEnum<ImageDownscaleMode>(library.ImageDownscaleMode, $"{where} image downscale mode", errors, out var downscaleMode))
            {
                if (downscaleMode == ImageDownscaleMode.MaxLongEdge && library.ImageDownscaleValue is < 16 or > 100_000)
                {
                    errors.Add($"{where} image max long-edge must be between 16 and 100000 pixels.");
                }
                if (downscaleMode == ImageDownscaleMode.Percent && library.ImageDownscaleValue is < 1 or > 99)
                {
                    errors.Add($"{where} image downscale percentage must be between 1 and 99.");
                }
            }
            RequireWindowTime(library.AutoEnqueueWindowStart, $"{where} auto-enqueue window start", errors);
            RequireWindowTime(library.AutoEnqueueWindowEnd, $"{where} auto-enqueue window end", errors);
            RequireRange(library.MinVmafHarmonicMean, 0, 100, $"{where} VMAF harmonic-mean floor", errors);
            RequireRange(library.MinVmafMin, 0, 100, $"{where} VMAF fifth-percentile floor", errors);
            RequireRange(library.MinVmafCatastrophicMin, 0, 100, $"{where} VMAF catastrophic floor", errors);
            RequireRange(library.VmafFrameSubsample, 1, 10, $"{where} VMAF frame sampling interval", errors);
            RequireRange(library.DurationTolerancePercent, 0, double.MaxValue, $"{where} duration tolerance", errors);
            if (library.MinimumSizeSavingPercent is { } minimumSaving
                && (!double.IsFinite(minimumSaving) || minimumSaving <= 0 || minimumSaving > 99))
            {
                errors.Add($"{where} minimum useful saving must be greater than 0% and at most 99%.");
            }
            if (library.MaximumSizeSavingPercent is { } maximumSaving
                && (!double.IsFinite(maximumSaving) || maximumSaving <= 0 || maximumSaving > 99))
            {
                errors.Add($"{where} maximum allowed saving must be greater than 0% and at most 99%.");
            }
            if (library.MinimumSizeSavingPercent is { } minimumTarget
                && library.MaximumSizeSavingPercent is { } maximumTarget
                && minimumTarget > maximumTarget)
            {
                errors.Add($"{where} minimum useful saving cannot exceed maximum allowed saving.");
            }
            if (library.AudioQualityGateEnabled == true && snapshot.Version < 2)
                errors.Add($"{where} enforced audio quality requires config format version 2.");
            if ((library.MaximumAudioQualityDistance is not null && !AudioQualityGate.ValidLimit(library.MaximumAudioQualityDistance))
                || (library.AudioQualityGateEnabled == true && (!AudioQualityGate.ValidLimit(library.MaximumAudioQualityDistance)
                    || mediaType is not (MediaType.Music or MediaType.Other))))
                errors.Add($"{where} audio quality gate requires a music or mixed library and a maximum difference between 0 and 1.");
            if ((library.SoundtrackQualityReportingEnabled == true || library.SoundtrackQualityGateEnabled == true) && snapshot.Version < 3)
                errors.Add($"{where} soundtrack quality requires config format version 3.");
            if ((library.MaximumSoundtrackQualityDistance is not null && !AudioQualityGate.ValidLimit(library.MaximumSoundtrackQualityDistance))
                || (library.SoundtrackQualityGateEnabled == true && (!AudioQualityGate.ValidLimit(library.MaximumSoundtrackQualityDistance)
                    || mediaType is MediaType.Music or MediaType.Photo)))
                errors.Add($"{where} soundtrack quality gate requires a video or mixed library and a maximum difference between 0 and 1.");
            RequireRange(library.MaxLoudnessDriftLufs, 0, double.MaxValue, $"{where} loudness drift tolerance", errors);
            RequireFinite(library.MaxTruePeakDbtp, $"{where} true-peak ceiling", errors);
            if ((library.ImagePerceptualReportingEnabled == true || library.ImagePerceptualGateEnabled == true) && snapshot.Version < 4)
                errors.Add($"{where} perceptual image quality requires config format version 4.");
            if ((library.MinimumImagePerceptualScore is not null && !ImagePerceptualQualityGate.ValidLimit(library.MinimumImagePerceptualScore))
                || (library.ImagePerceptualGateEnabled == true && !ImagePerceptualQualityGate.ValidLimit(library.MinimumImagePerceptualScore))
                || ((library.ImagePerceptualReportingEnabled == true || library.ImagePerceptualGateEnabled == true)
                    && mediaType is not (MediaType.Photo or MediaType.Other)))
                errors.Add($"{where} perceptual image quality requires a photo or mixed library and an explicit gate score between 0 and 100.");
            RequireRange(library.MinimumImageSsim, 0, 1, $"{where} image SSIM floor", errors);
            if (library.MinVmafCatastrophicMin is { } catastrophic
                && library.MinVmafMin is { } fifth
                && catastrophic > fifth)
            {
                errors.Add($"{where} VMAF catastrophic floor cannot exceed the fifth-percentile floor.");
            }
            if (library.MinVmafMin is { } percentile
                && library.MinVmafHarmonicMean is { } harmonic
                && percentile > harmonic)
            {
                errors.Add($"{where} VMAF fifth-percentile floor cannot exceed the harmonic-mean floor.");
            }
            if (library.MinVmafMin is null
                && library.MinVmafCatastrophicMin is { } catastrophicFloor
                && library.MinVmafHarmonicMean is { } harmonicFloor
                && catastrophicFloor > harmonicFloor)
            {
                errors.Add($"{where} VMAF catastrophic floor cannot exceed the harmonic-mean floor.");
            }
        }

        ValidateEach(snapshot.ActivityWatchers, "Activity watcher",
            watcher => ActivityWatcherValidator.Validate(watcher).Errors, errors);
        ValidateEach(snapshot.NotificationTargets, "Notification target",
            target => NotificationTargetValidator.Validate(target).Errors, errors);
        ValidateEach(snapshot.ArrConnections, "Sonarr/Radarr connection",
            connection => ArrConnectionValidator.Validate(connection).Errors, errors);

        return errors.Count == 0 ? ConfigValidationResult.Valid : new ConfigValidationResult(false, errors);
    }

    private static void ValidateEach<T>(
        IReadOnlyList<T> entries, string label, Func<T, IReadOnlyList<string>> validate, List<string> errors)
        where T : class
    {
        for (var i = 0; i < entries.Count; i++)
        {
            var where = $"{label} #{i + 1}";
            if (entries[i] is not { } entry)
            {
                errors.Add($"{where} is empty.");
                continue;
            }

            errors.AddRange(validate(entry).Select(problem => $"{where}: {problem}"));
        }
    }

    private static void RequireText(string? value, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{label} is required.");
        }
    }

    private static void RequireFinite(double? value, string label, List<string> errors)
    {
        if (value is { } number && !double.IsFinite(number))
        {
            errors.Add($"{label} must be finite.");
        }
    }

    private static void RequireEnum<T>(string? value, string label, List<string> errors)
        where T : struct, Enum
    {
        _ = RequireEnum<T>(value, label, errors, out _);
    }

    private static bool RequireEnum<T>(string? value, string label, List<string> errors, out T parsed)
        where T : struct, Enum
    {
        if (!DefinedEnum.TryParse(value, out parsed))
        {
            errors.Add($"{label} is not valid: {value}.");
            return false;
        }

        return true;
    }

    private static void RequireWindowTime(string? value, string label, List<string> errors)
    {
        if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            errors.Add($"{label} must use HH:mm format.");
        }
    }

    private static void RequireRange(double? value, double minimum, double maximum, string label, List<string> errors)
    {
        if (value is { } number && (!double.IsFinite(number) || number < minimum || number > maximum))
        {
            errors.Add($"{label} must be between {minimum} and {maximum}.");
        }
    }
}
