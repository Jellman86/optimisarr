namespace Optimisarr.Core.Settings;

/// <summary>
/// A portable representation of Optimisarr's configuration. It includes provider
/// secrets so a backup can restore a working configuration; it must therefore be
/// treated as sensitive material and never committed or shared. Ids and timestamps
/// are excluded — a snapshot describes configuration, not a specific database.
/// </summary>
public sealed record ConfigSnapshot(
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<LibrarySnapshot> Libraries,
    IReadOnlyList<ActivityWatcherSnapshot> ActivityWatchers,
    IReadOnlyList<NotificationTargetSnapshot> NotificationTargets,
    IReadOnlyList<ArrConnectionSnapshot> ArrConnections)
{
    /// <summary>The current snapshot schema version. Bump when the shape changes incompatibly.</summary>
    public const int CurrentVersion = 4;
}

/// <summary>A library definition, matched on its unique <see cref="Path"/> when imported.</summary>
public sealed record LibrarySnapshot(
    string Name,
    string Path,
    string MediaType,
    string RuleProfile,
    bool Enabled,
    int Priority,
    long? MinFileSizeBytes,
    int? MaxHeight,
    string? TargetVideoCodec,
    string? TargetContainer,
    string? HdrHandling,
    string? ExcludePaths,
    int? QualityCrf,
    string? EncoderPreset,
    bool MoveOnComplete,
    string? TargetFolder,
    double? MinVmafHarmonicMean = null,
    double? MinVmafMin = null,
    bool AutoEnqueueEnabled = false,
    string AutoEnqueueWindowStart = "00:00",
    string AutoEnqueueWindowEnd = "00:00",
    string? AudioTargetCodec = null,
    int? AudioBitrateKbps = null,
    string? VideoAudioCodec = null,
    int? VideoAudioBitrateKbps = null,
    bool DownmixToStereo = false,
    bool ReencodeLossyAudio = false,
    string? TargetImageFormat = null,
    int? ImageQuality = null,
    bool ReencodeLossyImages = false,
    string ImageDownscaleMode = "None",
    int ImageDownscaleValue = 0,
    bool MoveOverwrite = false,
    bool AutoReplace = false,
    bool? SkipEfficientSources = null,
    bool? OptimiseDolbyVision = null,
    string? KeepAudioLanguages = null,
    bool? VmafQualityGateEnabled = null,
    double? MinVmafCatastrophicMin = null,
    bool? ClipVmafEnabled = null,
    int? VmafFrameSubsample = null,
    string? KeepSubtitleLanguages = null,
    string VideoQualityStrategy = "Fixed",
    double? DurationTolerancePercent = null,
    bool? RequireAudioRetained = null,
    bool? RequireSubtitlesRetained = null,
    bool? RequireSizeReduction = null,
    bool? AudioLoudnessGateEnabled = null,
    double? MaxLoudnessDriftLufs = null,
    bool? AudioClippingGateEnabled = null,
    double? MaxTruePeakDbtp = null,
    bool? ImageQualityGateEnabled = null,
    double? MinimumImageSsim = null,
    bool? ImageMetadataGateEnabled = null,
    // Appended, and nullable, so a snapshot taken before this existed still imports and leaves
    // the exclusion off — which is also its default for a new library.
    bool? ExcludeHardLinkedFiles = null,
    string? SkipSourceCodecs = null,
    string? ContentTune = null,
    int? MaxBitrateKbps = null,
    bool? StrongerAdaptiveQuantisation = null,
    int? MinBitrateKbps = null,
    int? VideoDownscaleHeight = null,
    bool? CropBlackBars = null,
    int? MaxFrameRate = null,
    // Null on an older snapshot means "anywhere", the placement every library had before it existed.
    string? WorkPlacement = null,
    double? MinimumSizeSavingPercent = null,
    double? MaximumSizeSavingPercent = null,
    bool? AudioQualityReportingEnabled = null,
    bool? AudioQualityGateEnabled = null,
    double? MaximumAudioQualityDistance = null,
    bool? SoundtrackQualityReportingEnabled = null,
    bool? SoundtrackQualityGateEnabled = null,
    double? MaximumSoundtrackQualityDistance = null,
    bool? ImagePerceptualReportingEnabled = null,
    bool? ImagePerceptualGateEnabled = null,
    double? MinimumImagePerceptualScore = null,
    bool? AdaptiveAudioQuality = null,
    bool? AdaptiveImageQuality = null,
    // Absent from backups made before the setting existed; importing those keeps the stored choice.
    bool? NormalizeOpusChannelLayout = null,
    bool? AdaptiveSoundtrackQuality = null,
    // Same: null on an older snapshot keeps the stored per-library switch — the Real-CUGAN
    // super-resolution pipeline must not silently activate (or deactivate) on a config restore.
    bool? SuperResolutionEnabled = null,
    // Null on an older snapshot keeps the stored check.
    string? SuperResolutionQualityCheck = null,
    // A library's model choice travels with it, unlike the engine's location on this machine.
    string? SuperResolutionEngine = null,
    string? SuperResolutionModel = null,
    int? SuperResolutionScale = null,
    // Null on an older snapshot means off, as those libraries left interlaced files untouched.
    bool? DeinterlaceVideo = null,
    // Null on an older snapshot means off, as those libraries never reduced noise.
    string? NoiseReduction = null,
    // Null on an older snapshot means off, as those libraries never cleaned duplicates on a schedule.
    bool? AutoDedupeEnabled = null,
    // Null on an older snapshot means off with the default threshold and length.
    bool? TrimAudioSilence = null,
    double? AudioSilenceThresholdDb = null,
    double? AudioSilenceMinimumSeconds = null,
    // Null on an older snapshot means off.
    bool? TrimSilenceWithoutConverting = null,
    // Null on an older snapshot means no minimum, which is how those libraries behaved.
    double? MinimumTrackRemovalSavingPercent = null,
    long? MinimumTrackRemovalSavingBytes = null,
    // Null, including on an older snapshot, means the encoder default those libraries always used.
    int? KeyframeIntervalSeconds = null);

/// <summary>An activity watcher definition, matched by <see cref="ImportedIntegrationMatcher"/> when imported.</summary>
public sealed record ActivityWatcherSnapshot(
    string Name,
    string Type,
    string BaseUrl,
    bool Enabled,
    bool RefreshOnReplace,
    string? ApiToken = null,
    // Absent from backups made before the setting existed; importing those keeps the stored choice.
    bool? ShowViewerNames = null);

/// <summary>A notification target definition, matched by <see cref="ImportedIntegrationMatcher"/> when imported.</summary>
public sealed record NotificationTargetSnapshot(
    string Name,
    string Type,
    string Url,
    bool Enabled,
    bool NotifyOnReplacement,
    bool NotifyOnFailure,
    string? Token = null);

/// <summary>
/// A Sonarr/Radarr connection definition, matched by <see cref="ImportedIntegrationMatcher"/> when imported. The webhook
/// password is deliberately absent: only its fingerprint is stored, the webhook URL names the connection's
/// id, which a restore onto another server does not keep, so the manager has to be given a new URL and
/// password there anyway, and a backup file should not widen who can feed files into the queue.
/// </summary>
public sealed record ArrConnectionSnapshot(
    string Name,
    string Type,
    string BaseUrl,
    bool Enabled,
    string? ApiKey = null,
    bool? RescanAfterChanges = null,
    string? RemotePathPrefix = null,
    string? LocalPathPrefix = null);
