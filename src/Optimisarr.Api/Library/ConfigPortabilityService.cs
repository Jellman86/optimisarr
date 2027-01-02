using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Activity;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Settings;
using Optimisarr.Core.Verification;
using Optimisarr.Data;

// This namespace's leaf segment shadows the Library entity type, so refer to it
// through this alias throughout the file.
using LibraryEntity = Optimisarr.Data.Library;

namespace Optimisarr.Api.Library;

/// <summary>What an import changed. <see cref="Applied"/> is false when validation rejected the file.</summary>
public sealed record ConfigImportResult(
    bool Applied,
    IReadOnlyList<string> Errors,
    int LibrariesCreated,
    int LibrariesUpdated,
    int WatchersCreated,
    int WatchersUpdated,
    int TargetsCreated,
    int TargetsUpdated,
    int ArrConnectionsCreated,
    int ArrConnectionsUpdated,
    int SettingsApplied)
{
    /// <summary>Entries whose stored token or key was dropped, because the file changed their address or provider without giving one.</summary>
    public IReadOnlyList<string> SecretsCleared { get; init; } = [];

    /// <summary>Entries added next to a saved one of the same name, because they are a different service or cannot be told apart.</summary>
    public IReadOnlyList<string> AddedBesideSameName { get; init; } = [];
}

/// <summary>
/// Exports and imports Optimisarr's configuration as a secret-bearing
/// <see cref="ConfigSnapshot"/>. Import is validated in full first (nothing is
/// written if any part is invalid), then applied as a non-destructive merge:
/// libraries are matched on path, watchers and targets on name, so importing never
/// deletes existing configuration. The exported file contains credentials and must
/// be treated as sensitive backup material.
/// </summary>
public sealed class ConfigPortabilityService(
    OptimisarrDbContext db,
    SettingsStore settings,
    TimeProvider clock,
    IHostEnvironment? environment = null)
{
    private const string LegacyVmafEnabled = "verification.qualityGateEnabled";
    private const string LegacyVmafHarmonic = "verification.minimumVmafHarmonicMean";
    private const string LegacyVmafFifth = "verification.minimumVmafMin";
    private const string LegacyVmafCatastrophic = "verification.minimumVmafCatastrophicMin";
    private const string LegacyVmafClip = "verification.clipVmafEnabled";
    private const string LegacyVmafFrameSubsample = "verification.vmafFrameSubsample";
    private const string LegacyDurationTolerance = "verification.durationTolerancePercent";
    private const string LegacyRequireAudio = "verification.requireAudioRetained";
    private const string LegacyRequireSubtitles = "verification.requireSubtitlesRetained";
    private const string LegacyRequireSizeReduction = "verification.requireSizeReduction";
    private const string LegacyLoudnessEnabled = "verification.audioLoudnessGateEnabled";
    private const string LegacyLoudnessDrift = "verification.maxLoudnessDriftLufs";
    private const string LegacyClippingEnabled = "verification.audioClippingGateEnabled";
    private const string LegacyTruePeak = "verification.maxTruePeakDbtp";
    private const string LegacyImageQualityEnabled = "verification.imageQualityGateEnabled";
    private const string LegacyImageSsim = "verification.minimumImageSsim";
    private const string LegacyImageMetadataEnabled = "verification.imageMetadataGateEnabled";

    public async Task<ConfigSnapshot> ExportAsync(CancellationToken cancellationToken)
    {
        var settingsMap = await settings.ExportSettingsAsync(cancellationToken);

        var libraries = await db.Libraries.AsNoTracking()
            .OrderBy(library => library.Name).ToListAsync(cancellationToken);
        var watchers = await db.ActivityWatchers.AsNoTracking()
            .OrderBy(watcher => watcher.Name).ToListAsync(cancellationToken);
        var targets = await db.NotificationTargets.AsNoTracking()
            .OrderBy(target => target.Name).ToListAsync(cancellationToken);
        var arrConnections = await db.ArrConnections.AsNoTracking()
            .OrderBy(connection => connection.Name).ToListAsync(cancellationToken);

        return new ConfigSnapshot(
            ConfigSnapshot.CurrentVersion,
            clock.GetUtcNow(),
            settingsMap,
            libraries.Select(ToSnapshot).ToList(),
            watchers.Select(ToSnapshot).ToList(),
            targets.Select(ToSnapshot).ToList(),
            arrConnections.Select(ToSnapshot).ToList());
    }

    public async Task<ConfigImportResult> ImportAsync(ConfigSnapshot snapshot, CancellationToken cancellationToken)
    {
        // A file may leave out a whole section, which reads as null. It has nothing to import.
        snapshot = snapshot with
        {
            Settings = snapshot.Settings ?? new Dictionary<string, string>(),
            Libraries = snapshot.Libraries ?? [],
            ActivityWatchers = snapshot.ActivityWatchers ?? [],
            NotificationTargets = snapshot.NotificationTargets ?? [],
            ArrConnections = snapshot.ArrConnections ?? []
        };
        var legacyVerificationPolicy = ReadLegacyVerificationPolicy(snapshot.Settings);
        // An empty entry passes through untouched for validation to report by its number.
        var materialisedLibraries = snapshot.Libraries
            .Select(library => library is null ? library! : MaterialiseVerificationPolicy(library, legacyVerificationPolicy))
            .ToList();
        var validation = ConfigSnapshotValidator.Validate(
            snapshot with { Libraries = materialisedLibraries },
            SettingsStore.RecognizedImportSettingKeys);
        if (!validation.IsValid)
        {
            return new ConfigImportResult(false, validation.Errors, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        var refusedFolders = await RefusedSaveFoldersAsync(materialisedLibraries, cancellationToken);
        if (refusedFolders.Count > 0)
        {
            return new ConfigImportResult(false, refusedFolders, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var notices = new ImportNotices([], []);

        var (librariesCreated, librariesUpdated) = await ImportLibrariesAsync(
            materialisedLibraries,
            legacyVerificationPolicy,
            cancellationToken);
        var (watchersCreated, watchersUpdated) = await ImportWatchersAsync(snapshot.ActivityWatchers, notices, cancellationToken);
        var (targetsCreated, targetsUpdated) = await ImportTargetsAsync(snapshot.NotificationTargets, notices, cancellationToken);
        var (arrCreated, arrUpdated) = await ImportArrConnectionsAsync(snapshot.ArrConnections, notices, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        var settingsApplied = await settings.ImportSettingsAsync(snapshot.Settings, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new ConfigImportResult(
            true, [],
            librariesCreated, librariesUpdated,
            watchersCreated, watchersUpdated,
            targetsCreated, targetsUpdated,
            arrCreated, arrUpdated,
            settingsApplied)
        {
            SecretsCleared = notices.SecretsCleared,
            AddedBesideSameName = notices.AddedBesideSameName
        };
    }

    /// <summary>What a person has to look at after an import, by entry name and provider.</summary>
    private sealed record ImportNotices(List<string> SecretsCleared, List<string> AddedBesideSameName)
    {
        public void Added(IntegrationIdentity entry, IEnumerable<IntegrationIdentity> saved)
        {
            if (saved.Any(other => other.Name == entry.Name))
            {
                AddedBesideSameName.Add(Describe(entry));
            }
        }

        public void SecretStored(IntegrationIdentity entry, string? before, string? after)
        {
            // An older version could store a blank token, which is nothing to enter again.
            if (!string.IsNullOrWhiteSpace(before) && after is null)
            {
                SecretsCleared.Add(Describe(entry));
            }
        }

        private static string Describe(IntegrationIdentity entry) => $"{entry.Name} ({entry.Provider})";
    }

    /// <summary>
    /// The save-folder rule the library editor applies, applied to a backup: a folder inside any
    /// library this server would have after the import, its working space or Quarantine is
    /// refused, so an import cannot bring in what Save would not accept.
    /// </summary>
    private async Task<List<string>> RefusedSaveFoldersAsync(
        IReadOnlyList<LibrarySnapshot> snapshots,
        CancellationToken cancellationToken)
    {
        var saving = snapshots.Where(snapshot => snapshot.MoveOnComplete && !string.IsNullOrWhiteSpace(snapshot.TargetFolder)).ToList();
        if (saving.Count == 0)
        {
            return [];
        }

        var imported = snapshots.Select(snapshot => new LibraryFolder(snapshot.Name.Trim(), snapshot.Path.Trim())).ToList();
        var kept = (await db.Libraries.AsNoTracking()
                .Select(library => new LibraryFolder(library.Name, library.Path))
                .ToListAsync(cancellationToken))
            .Where(saved => imported.All(incoming => incoming.Path != saved.Path));
        var libraries = imported.Concat(kept)
            .Where(library => TargetFolderRule.IsUsablePath(library.Path))
            .Select(library => library with { Path = TargetFolderRule.ResolveLinks(library.Path) })
            .ToList();
        var workRoot = environment is null ? string.Empty : TargetFolderRule.ResolveLinks(WorkPaths.Resolve(environment));
        var quarantineRoot = environment is null ? string.Empty : TargetFolderRule.ResolveLinks(TrashPaths.Resolve(environment));

        var errors = new List<string>();
        foreach (var snapshot in saving)
        {
            var folder = snapshot.TargetFolder!.Trim();
            if (!TargetFolderRule.IsUsablePath(folder))
            {
                errors.Add($"Library '{snapshot.Name}': the target folder is not a path this server can use.");
                continue;
            }

            var verdict = TargetFolderRule.Check(TargetFolderRule.ResolveLinks(folder), libraries, workRoot, quarantineRoot);
            if (!verdict.IsAllowed)
            {
                errors.Add($"Library '{snapshot.Name}': {verdict.Describe(folder)}");
            }
        }

        return errors;
    }

    private async Task<(int Created, int Updated)> ImportLibrariesAsync(
        IReadOnlyList<LibrarySnapshot> snapshots,
        LegacyVerificationPolicy legacyVerificationPolicy,
        CancellationToken cancellationToken)
    {
        var created = 0;
        var updated = 0;
        foreach (var snapshot in snapshots)
        {
            var path = snapshot.Path.Trim();
            var library = await db.Libraries.FirstOrDefaultAsync(l => l.Path == path, cancellationToken);
            if (library is null)
            {
                library = new LibraryEntity { Path = path };
                db.Libraries.Add(library);
                created++;
            }
            else
            {
                library.UpdatedAt = clock.GetUtcNow();
                updated++;
            }

            library.Name = snapshot.Name.Trim();
            library.MediaType = ParseEnum<MediaType>(snapshot.MediaType);
            library.RuleProfile = ParseEnum<RuleProfile>(snapshot.RuleProfile);
            library.Enabled = snapshot.Enabled;
            library.Priority = snapshot.Priority;
            library.MinFileSizeBytes = snapshot.MinFileSizeBytes;
            library.MaxHeight = snapshot.MaxHeight;
            library.VideoDownscaleHeight = snapshot.VideoDownscaleHeight;
            library.CropBlackBars = snapshot.CropBlackBars ?? false;
            library.MaxFrameRate = snapshot.MaxFrameRate;
            library.SkipEfficientSources = snapshot.SkipEfficientSources ?? true;
            library.TargetVideoCodec = snapshot.TargetVideoCodec;
            library.TargetContainer = snapshot.TargetContainer;
            library.HdrHandling = snapshot.HdrHandling is null ? null : ParseEnum<HdrHandling>(snapshot.HdrHandling);
            library.OptimiseDolbyVision = snapshot.OptimiseDolbyVision ?? false;
            library.DeinterlaceVideo = snapshot.DeinterlaceVideo ?? false;
            library.NoiseReduction = snapshot.NoiseReduction is null ? NoiseReduction.Off : ParseEnum<NoiseReduction>(snapshot.NoiseReduction);
            library.TrimAudioSilence = snapshot.TrimAudioSilence ?? false;
            library.AudioSilenceThresholdDb = snapshot.AudioSilenceThresholdDb ?? SilenceTrimSettings.DefaultThresholdDb;
            library.AudioSilenceMinimumSeconds = snapshot.AudioSilenceMinimumSeconds ?? SilenceTrimSettings.DefaultMinimumSeconds;
            library.TrimSilenceWithoutConverting = snapshot.TrimSilenceWithoutConverting ?? false;
            library.AutoDedupeEnabled = snapshot.AutoDedupeEnabled ?? false;
            library.ExcludePaths = snapshot.ExcludePaths;
            library.ExcludeHardLinkedFiles = snapshot.ExcludeHardLinkedFiles ?? false;
            library.SkipSourceCodecs = snapshot.SkipSourceCodecs;
            // Enum.Parse accepts a bare number for any enum and returns it whether or not it is a
            // member, so a snapshot carrying "999" would restore a ContentTune that does not exist.
            // An unreadable tune falls back to None — no tuning is the safe answer, and one
            // cosmetic field should not fail an entire configuration restore.
            library.ContentTune =
                Enum.TryParse<Optimisarr.Core.Queue.ContentTune>(
                    snapshot.ContentTune, ignoreCase: true, out var restoredTune)
                && Enum.IsDefined(restoredTune)
                    ? restoredTune
                    : Optimisarr.Core.Queue.ContentTune.None;
            library.MaxBitrateKbps = snapshot.MaxBitrateKbps;
            library.MinBitrateKbps = snapshot.MinBitrateKbps;
            library.StrongerAdaptiveQuantisation = snapshot.StrongerAdaptiveQuantisation ?? false;
            library.QualityCrf = snapshot.QualityCrf;
            _ = EncoderPresetPolicy.TryNormaliseSelection(snapshot.EncoderPreset, out var encoderPreset);
            library.EncoderPreset = encoderPreset;
            library.AudioTargetCodec = snapshot.AudioTargetCodec;
            library.AudioBitrateKbps = snapshot.AudioBitrateKbps;
            library.VideoAudioCodec = snapshot.VideoAudioCodec;
            library.VideoAudioBitrateKbps = snapshot.VideoAudioBitrateKbps;
            library.DownmixToStereo = snapshot.DownmixToStereo;
            // Validation has already accepted the lists; store the same lower-case, de-duplicated
            // representation as the library API so imports cannot create a second shape.
            _ = TrackLanguages.TryNormaliseLanguageList(snapshot.KeepAudioLanguages, out var keepAudioLanguages);
            library.KeepAudioLanguages = keepAudioLanguages;
            _ = TrackLanguages.TryNormaliseLanguageList(snapshot.KeepSubtitleLanguages, out var keepSubtitleLanguages);
            library.KeepSubtitleLanguages = keepSubtitleLanguages;
            library.MinimumTrackRemovalSavingPercent = snapshot.MinimumTrackRemovalSavingPercent;
            library.MinimumTrackRemovalSavingBytes = snapshot.MinimumTrackRemovalSavingBytes;
            library.KeyframeIntervalSeconds = snapshot.KeyframeIntervalSeconds;
            library.ReencodeLossyAudio = snapshot.ReencodeLossyAudio;
            // Configs exported before AVIF was withdrawn remain importable; move the stale target
            // to the same proven WebP fallback as the database migration.
            library.TargetImageFormat = snapshot.TargetImageFormat?.Equals(
                "avif", StringComparison.OrdinalIgnoreCase) == true
                ? "webp"
                : snapshot.TargetImageFormat;
            library.ImageQuality = snapshot.ImageQuality;
            library.ReencodeLossyImages = snapshot.ReencodeLossyImages;
            library.ImageDownscaleMode = ParseEnum<ImageDownscaleMode>(snapshot.ImageDownscaleMode);
            library.ImageDownscaleValue = snapshot.ImageDownscaleValue;
            library.MoveOnComplete = snapshot.MoveOnComplete;
            library.TargetFolder = snapshot.TargetFolder;
            library.MoveOverwrite = snapshot.MoveOverwrite;
            // Version-one backups could express verification policy through global settings.
            // Materialise that effective policy for fields absent from the library snapshot, then
            // discard the obsolete global keys when the remaining settings are imported.
            library.MinVmafHarmonicMean = snapshot.MinVmafHarmonicMean
                ?? legacyVerificationPolicy.HarmonicMean;
            library.MinVmafMin = snapshot.MinVmafMin
                ?? legacyVerificationPolicy.FifthPercentile;
            library.VmafQualityGateEnabled = snapshot.VmafQualityGateEnabled
                ?? legacyVerificationPolicy.Enabled;
            library.MinVmafCatastrophicMin = snapshot.MinVmafCatastrophicMin
                ?? legacyVerificationPolicy.Catastrophic;
            library.ClipVmafEnabled = snapshot.ClipVmafEnabled
                ?? legacyVerificationPolicy.ClipEnabled;
            library.VmafFrameSubsample = snapshot.VmafFrameSubsample
                ?? legacyVerificationPolicy.FrameSubsample;
            library.DurationTolerancePercent = snapshot.DurationTolerancePercent
                ?? legacyVerificationPolicy.DurationTolerancePercent;
            library.RequireAudioRetained = snapshot.RequireAudioRetained
                ?? legacyVerificationPolicy.RequireAudioRetained;
            library.RequireSubtitlesRetained = snapshot.RequireSubtitlesRetained
                ?? legacyVerificationPolicy.RequireSubtitlesRetained;
            library.RequireSizeReduction = snapshot.RequireSizeReduction
                ?? legacyVerificationPolicy.RequireSizeReduction;
            library.MinimumSizeSavingPercent = snapshot.MinimumSizeSavingPercent;
            library.MaximumSizeSavingPercent = snapshot.MaximumSizeSavingPercent;
            library.AudioLoudnessGateEnabled = snapshot.AudioLoudnessGateEnabled
                ?? legacyVerificationPolicy.AudioLoudnessGateEnabled;
            library.MaxLoudnessDriftLufs = snapshot.MaxLoudnessDriftLufs
                ?? legacyVerificationPolicy.MaxLoudnessDriftLufs;
            library.AudioClippingGateEnabled = snapshot.AudioClippingGateEnabled
                ?? legacyVerificationPolicy.AudioClippingGateEnabled;
            library.AudioQualityReportingEnabled = snapshot.AudioQualityReportingEnabled ?? false;
            library.AudioQualityGateEnabled = snapshot.AudioQualityGateEnabled
                ?? (library.MediaType is MediaType.Music or MediaType.Other && library.AudioQualityGateEnabled);
            library.MaximumAudioQualityDistance = snapshot.MaximumAudioQualityDistance ?? library.MaximumAudioQualityDistance;
            library.SoundtrackQualityReportingEnabled = library.MediaType is not (MediaType.Music or MediaType.Photo)
                && (snapshot.SoundtrackQualityReportingEnabled ?? library.SoundtrackQualityReportingEnabled);
            library.SoundtrackQualityGateEnabled = library.MediaType is not (MediaType.Music or MediaType.Photo)
                && (snapshot.SoundtrackQualityGateEnabled ?? library.SoundtrackQualityGateEnabled);
            library.MaximumSoundtrackQualityDistance = snapshot.MaximumSoundtrackQualityDistance ?? library.MaximumSoundtrackQualityDistance;
            library.MaxTruePeakDbtp = snapshot.MaxTruePeakDbtp
                ?? legacyVerificationPolicy.MaxTruePeakDbtp;
            var imageSupported = library.MediaType is MediaType.Photo or MediaType.Other;
            library.ImagePerceptualReportingEnabled = imageSupported && (snapshot.ImagePerceptualReportingEnabled ?? library.ImagePerceptualReportingEnabled);
            library.ImagePerceptualGateEnabled = imageSupported && (snapshot.ImagePerceptualGateEnabled ?? library.ImagePerceptualGateEnabled);
            library.MinimumImagePerceptualScore = snapshot.MinimumImagePerceptualScore ?? library.MinimumImagePerceptualScore;
            // A backup taken before the setting existed leaves it out, which means the library
            // keeps its stored choice.
            library.NormalizeOpusChannelLayout = snapshot.NormalizeOpusChannelLayout ?? library.NormalizeOpusChannelLayout;
            // A backup taken before the Real-CUGAN pipeline existed leaves the per-library switch
            // out, which means the library keeps its stored choice either way.
            library.SuperResolutionEnabled = snapshot.SuperResolutionEnabled ?? library.SuperResolutionEnabled;
            library.SuperResolutionQualityCheck = snapshot.SuperResolutionQualityCheck is null
                ? library.SuperResolutionQualityCheck
                : ParseEnum<Optimisarr.Core.SuperResolution.SuperResolutionQualityCheck>(snapshot.SuperResolutionQualityCheck);
            library.SuperResolutionEngine = snapshot.SuperResolutionEngine;
            library.SuperResolutionModel = snapshot.SuperResolutionModel;
            library.SuperResolutionScale = snapshot.SuperResolutionScale;
            library.ImageQualityGateEnabled = snapshot.ImageQualityGateEnabled
                ?? legacyVerificationPolicy.ImageQualityGateEnabled;
            library.MinimumImageSsim = snapshot.MinimumImageSsim
                ?? legacyVerificationPolicy.MinimumImageSsim;
            library.ImageMetadataGateEnabled = snapshot.ImageMetadataGateEnabled
                ?? legacyVerificationPolicy.ImageMetadataGateEnabled;
            library.VideoQualityStrategy = ParseEnum<VideoQualityStrategy>(snapshot.VideoQualityStrategy);
            library.AdaptiveAudioQuality = snapshot.AdaptiveAudioQuality ?? library.AdaptiveAudioQuality;
            library.AdaptiveImageQuality = snapshot.AdaptiveImageQuality ?? library.AdaptiveImageQuality;
            library.AdaptiveSoundtrackQuality = snapshot.AdaptiveSoundtrackQuality ?? library.AdaptiveSoundtrackQuality;
            library.WorkPlacement = snapshot.WorkPlacement is null
                ? WorkPlacement.Anywhere
                : ParseEnum<WorkPlacement>(snapshot.WorkPlacement);
            library.AutoEnqueueEnabled = snapshot.AutoEnqueueEnabled;
            library.AutoEnqueueWindowStart = ParseWindowTime(snapshot.AutoEnqueueWindowStart);
            library.AutoEnqueueWindowEnd = ParseWindowTime(snapshot.AutoEnqueueWindowEnd);
            // Saving elsewhere and replacing must not both be on; saving elsewhere wins, as on Save.
            library.AutoReplace = AutoReplacePolicy.ReplacesAutomatically(snapshot.AutoReplace, snapshot.MoveOnComplete);
        }

        return (created, updated);
    }

    private static TimeOnly ParseWindowTime(string value) =>
        TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private static LegacyVerificationPolicy ReadLegacyVerificationPolicy(
        IReadOnlyDictionary<string, string> values)
    {
        var fifth = ParseDouble(values.GetValueOrDefault(LegacyVmafFifth), fallback: 80);
        return new LegacyVerificationPolicy(
            ParseBool(values.GetValueOrDefault(LegacyVmafEnabled), fallback: false),
            ParseDouble(values.GetValueOrDefault(LegacyVmafHarmonic), fallback: 93),
            fifth,
            ParseDouble(values.GetValueOrDefault(LegacyVmafCatastrophic), fallback: Math.Max(0, fifth - 30)),
            ParseBool(values.GetValueOrDefault(LegacyVmafClip), fallback: false),
            ParseInt(values.GetValueOrDefault(LegacyVmafFrameSubsample), fallback: 1),
            ParseNonNegativeDouble(
                values.GetValueOrDefault(LegacyDurationTolerance),
                VerificationPolicy.Default.DurationTolerancePercent),
            ParseBool(
                values.GetValueOrDefault(LegacyRequireAudio),
                VerificationPolicy.Default.RequireAudioRetained),
            ParseBool(
                values.GetValueOrDefault(LegacyRequireSubtitles),
                VerificationPolicy.Default.RequireSubtitlesRetained),
            ParseBool(
                values.GetValueOrDefault(LegacyRequireSizeReduction),
                VerificationPolicy.Default.RequireSizeReduction),
            ParseBool(
                values.GetValueOrDefault(LegacyLoudnessEnabled),
                VerificationPolicy.Default.AudioLoudnessGateEnabled),
            ParseNonNegativeDouble(
                values.GetValueOrDefault(LegacyLoudnessDrift),
                VerificationPolicy.Default.MaxLoudnessDriftLufs),
            ParseBool(
                values.GetValueOrDefault(LegacyClippingEnabled),
                VerificationPolicy.Default.AudioClippingGateEnabled),
            ParseFiniteDouble(
                values.GetValueOrDefault(LegacyTruePeak),
                VerificationPolicy.Default.MaxTruePeakDbtp),
            ParseBool(
                values.GetValueOrDefault(LegacyImageQualityEnabled),
                VerificationPolicy.Default.ImageQualityGateEnabled),
            ParseRangeDouble(
                values.GetValueOrDefault(LegacyImageSsim),
                VerificationPolicy.Default.MinimumImageSsim,
                0,
                1),
            ParseBool(
                values.GetValueOrDefault(LegacyImageMetadataEnabled),
                VerificationPolicy.Default.ImageMetadataGateEnabled));
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static double ParseDouble(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            && parsed is >= 0 and <= 100
                ? parsed
                : fallback;

    private static double ParseNonNegativeDouble(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            && parsed >= 0
                ? parsed
                : fallback;

    private static double ParseFiniteDouble(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
                ? parsed
                : fallback;

    private static double ParseRangeDouble(
        string? value,
        double fallback,
        double minimum,
        double maximum) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            && parsed >= minimum
            && parsed <= maximum
                ? parsed
                : fallback;

    private static LibrarySnapshot MaterialiseVerificationPolicy(
        LibrarySnapshot library,
        LegacyVerificationPolicy policy) =>
        library with
        {
            VmafQualityGateEnabled = library.VmafQualityGateEnabled ?? policy.Enabled,
            MinVmafHarmonicMean = library.MinVmafHarmonicMean ?? policy.HarmonicMean,
            MinVmafMin = library.MinVmafMin ?? policy.FifthPercentile,
            MinVmafCatastrophicMin = library.MinVmafCatastrophicMin ?? policy.Catastrophic,
            ClipVmafEnabled = library.ClipVmafEnabled ?? policy.ClipEnabled,
            VmafFrameSubsample = library.VmafFrameSubsample ?? policy.FrameSubsample,
            DurationTolerancePercent = library.DurationTolerancePercent ?? policy.DurationTolerancePercent,
            RequireAudioRetained = library.RequireAudioRetained ?? policy.RequireAudioRetained,
            RequireSubtitlesRetained = library.RequireSubtitlesRetained ?? policy.RequireSubtitlesRetained,
            RequireSizeReduction = library.RequireSizeReduction ?? policy.RequireSizeReduction,
            AudioLoudnessGateEnabled = library.AudioLoudnessGateEnabled ?? policy.AudioLoudnessGateEnabled,
            MaxLoudnessDriftLufs = library.MaxLoudnessDriftLufs ?? policy.MaxLoudnessDriftLufs,
            AudioClippingGateEnabled = library.AudioClippingGateEnabled ?? policy.AudioClippingGateEnabled,
            MaxTruePeakDbtp = library.MaxTruePeakDbtp ?? policy.MaxTruePeakDbtp,
            ImageQualityGateEnabled = library.ImageQualityGateEnabled ?? policy.ImageQualityGateEnabled,
            MinimumImageSsim = library.MinimumImageSsim ?? policy.MinimumImageSsim,
            ImageMetadataGateEnabled = library.ImageMetadataGateEnabled ?? policy.ImageMetadataGateEnabled
        };

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed is >= 1 and <= 10
                ? parsed
                : fallback;

    private sealed record LegacyVerificationPolicy(
        bool Enabled,
        double HarmonicMean,
        double FifthPercentile,
        double Catastrophic,
        bool ClipEnabled,
        int FrameSubsample,
        double DurationTolerancePercent,
        bool RequireAudioRetained,
        bool RequireSubtitlesRetained,
        bool RequireSizeReduction,
        bool AudioLoudnessGateEnabled,
        double MaxLoudnessDriftLufs,
        bool AudioClippingGateEnabled,
        double MaxTruePeakDbtp,
        bool ImageQualityGateEnabled,
        double MinimumImageSsim,
        bool ImageMetadataGateEnabled);

    private async Task<(int Created, int Updated)> ImportWatchersAsync(
        IReadOnlyList<ActivityWatcherSnapshot> snapshots, ImportNotices notices, CancellationToken cancellationToken)
    {
        var created = 0;
        var updated = 0;
        var entries = snapshots.Select(snapshot => ActivityWatcherValidator.Validate(snapshot).Value!).ToList();
        var saved = await db.ActivityWatchers.OrderBy(watcher => watcher.Id).ToListAsync(cancellationToken);
        var known = saved.Select(Identify).ToList();
        var matches = ImportedIntegrationMatcher.Match(known, entries.Select(Identify).ToList());
        foreach (var (snapshot, accepted, match) in snapshots.Zip(entries, matches))
        {
            var watcher = match is { } index ? saved[index] : null;
            if (watcher is null)
            {
                watcher = new ActivityWatcher { Name = accepted.Name };
                db.ActivityWatchers.Add(watcher);
                notices.Added(Identify(accepted), known);
                created++;
            }
            else
            {
                watcher.UpdatedAt = clock.GetUtcNow();
                updated++;
            }

            var token = ImportedIntegrationMatcher.ResolveSecret(
                watcher.ApiToken, accepted.ApiToken, Identify(watcher), Identify(accepted));
            notices.SecretStored(Identify(accepted), watcher.ApiToken, token);
            watcher.ApiToken = token;
            watcher.Type = accepted.Type;
            watcher.BaseUrl = accepted.BaseUrl;
            watcher.Enabled = snapshot.Enabled;
            watcher.RefreshOnReplace = snapshot.RefreshOnReplace;
            watcher.ShowViewerNames = snapshot.ShowViewerNames ?? watcher.ShowViewerNames;
        }

        return (created, updated);
    }

    private async Task<(int Created, int Updated)> ImportTargetsAsync(
        IReadOnlyList<NotificationTargetSnapshot> snapshots, ImportNotices notices, CancellationToken cancellationToken)
    {
        var created = 0;
        var updated = 0;
        var entries = snapshots.Select(snapshot => NotificationTargetValidator.Validate(snapshot).Value!).ToList();
        var saved = await db.NotificationTargets.OrderBy(target => target.Id).ToListAsync(cancellationToken);
        var known = saved.Select(Identify).ToList();
        var matches = ImportedIntegrationMatcher.Match(known, entries.Select(Identify).ToList());
        foreach (var (snapshot, accepted, match) in snapshots.Zip(entries, matches))
        {
            var target = match is { } index ? saved[index] : null;
            if (target is null)
            {
                target = new NotificationTarget { Name = accepted.Name };
                db.NotificationTargets.Add(target);
                notices.Added(Identify(accepted), known);
                created++;
            }
            else
            {
                target.UpdatedAt = clock.GetUtcNow();
                updated++;
            }

            // A bot token only ever goes to Telegram, whichever chat it posts in.
            var kept = target.Type == NotificationType.Telegram
                ? target.Token
                : ImportedIntegrationMatcher.ResolveSecret(target.Token, null, Identify(target), Identify(accepted));
            var token = NotificationTargetValidator.ResolveTokenForUpdate(target.Type, kept, accepted.Type, accepted.Token);
            if (accepted.Type != NotificationType.Discord)
            {
                notices.SecretStored(Identify(accepted), target.Token, token);
            }

            target.Token = token;
            target.Type = accepted.Type;
            target.Url = accepted.Url;
            target.Enabled = snapshot.Enabled;
            target.NotifyOnReplacement = snapshot.NotifyOnReplacement;
            target.NotifyOnFailure = snapshot.NotifyOnFailure;
        }

        return (created, updated);
    }

    private async Task<(int Created, int Updated)> ImportArrConnectionsAsync(
        IReadOnlyList<ArrConnectionSnapshot> snapshots, ImportNotices notices, CancellationToken cancellationToken)
    {
        var created = 0;
        var updated = 0;
        var entries = snapshots.Select(snapshot => ArrConnectionValidator.Validate(snapshot).Value!).ToList();
        var saved = await db.ArrConnections.OrderBy(connection => connection.Id).ToListAsync(cancellationToken);
        var known = saved.Select(Identify).ToList();
        var matches = ImportedIntegrationMatcher.Match(known, entries.Select(Identify).ToList());
        foreach (var (snapshot, accepted, match) in snapshots.Zip(entries, matches))
        {
            var connection = match is { } index ? saved[index] : null;
            if (connection is null)
            {
                // A backup from before the setting existed recreates the connection with it off, the
                // same as the migration left every connection that was saved then.
                connection = new ArrConnection { Name = accepted.Name, RescanAfterChanges = false };
                db.ArrConnections.Add(connection);
                notices.Added(Identify(accepted), known);
                created++;
            }
            else
            {
                connection.UpdatedAt = clock.GetUtcNow();
                updated++;
            }

            var key = ImportedIntegrationMatcher.ResolveSecret(
                connection.ApiKey, accepted.ApiKey, Identify(connection), Identify(accepted));
            notices.SecretStored(Identify(accepted), connection.ApiKey, key);
            connection.ApiKey = key;
            connection.Type = accepted.Type;
            connection.BaseUrl = accepted.BaseUrl;
            connection.Enabled = snapshot.Enabled;
            connection.RescanAfterChanges = snapshot.RescanAfterChanges ?? connection.RescanAfterChanges;
            // A backup from before path mappings existed leaves any mapping saved here alone.
            if (snapshot.RemotePathPrefix is not null || snapshot.LocalPathPrefix is not null)
            {
                connection.RemotePathPrefix = accepted.PathMapping?.RemotePrefix;
                connection.LocalPathPrefix = accepted.PathMapping?.LocalPrefix;
            }
        }

        return (created, updated);
    }

    private static LibrarySnapshot ToSnapshot(LibraryEntity library) => new(
        library.Name,
        library.Path,
        library.MediaType.ToString(),
        library.RuleProfile.ToString(),
        library.Enabled,
        library.Priority,
        library.MinFileSizeBytes,
        library.MaxHeight,
        library.TargetVideoCodec,
        library.TargetContainer,
        library.HdrHandling?.ToString(),
        library.ExcludePaths,
        library.QualityCrf,
        NormaliseEncoderPreset(library.EncoderPreset),
        library.MoveOnComplete,
        library.TargetFolder,
        library.MinVmafHarmonicMean,
        library.MinVmafMin,
        library.AutoEnqueueEnabled,
        library.AutoEnqueueWindowStart.ToString("HH:mm", CultureInfo.InvariantCulture),
        library.AutoEnqueueWindowEnd.ToString("HH:mm", CultureInfo.InvariantCulture),
        library.AudioTargetCodec,
        library.AudioBitrateKbps,
        library.VideoAudioCodec,
        library.VideoAudioBitrateKbps,
        library.DownmixToStereo,
        library.ReencodeLossyAudio,
        library.TargetImageFormat,
        library.ImageQuality,
        library.ReencodeLossyImages,
        library.ImageDownscaleMode.ToString(),
        library.ImageDownscaleValue,
        library.MoveOverwrite,
        library.AutoReplace,
        library.SkipEfficientSources,
        library.OptimiseDolbyVision,
        library.KeepAudioLanguages,
        library.VmafQualityGateEnabled,
        library.MinVmafCatastrophicMin,
        library.ClipVmafEnabled,
        library.VmafFrameSubsample,
        library.KeepSubtitleLanguages,
        library.VideoQualityStrategy.ToString(),
        library.DurationTolerancePercent,
        library.RequireAudioRetained,
        library.RequireSubtitlesRetained,
        library.RequireSizeReduction,
        library.AudioLoudnessGateEnabled,
        library.MaxLoudnessDriftLufs,
        library.AudioClippingGateEnabled,
        library.MaxTruePeakDbtp,
        library.ImageQualityGateEnabled,
        library.MinimumImageSsim,
        library.ImageMetadataGateEnabled,
        library.ExcludeHardLinkedFiles,
        library.SkipSourceCodecs,
        library.ContentTune.ToString(),
        library.MaxBitrateKbps,
        library.StrongerAdaptiveQuantisation,
        library.MinBitrateKbps,
        library.VideoDownscaleHeight,
        library.CropBlackBars,
        library.MaxFrameRate,
        library.WorkPlacement.ToString(),
        library.MinimumSizeSavingPercent,
        library.MaximumSizeSavingPercent,
        library.AudioQualityReportingEnabled,
        library.AudioQualityGateEnabled,
        library.MaximumAudioQualityDistance,
        library.SoundtrackQualityReportingEnabled,
        library.SoundtrackQualityGateEnabled,
        library.MaximumSoundtrackQualityDistance,
        library.ImagePerceptualReportingEnabled,
        library.ImagePerceptualGateEnabled,
        library.MinimumImagePerceptualScore,
        library.AdaptiveAudioQuality,
        library.AdaptiveImageQuality,
        library.NormalizeOpusChannelLayout,
        library.AdaptiveSoundtrackQuality,
        library.SuperResolutionEnabled,
        library.SuperResolutionQualityCheck.ToString(),
        library.SuperResolutionEngine,
        library.SuperResolutionModel,
        library.SuperResolutionScale,
        library.DeinterlaceVideo,
        library.NoiseReduction.ToString(),
        library.AutoDedupeEnabled,
        library.TrimAudioSilence,
        library.AudioSilenceThresholdDb,
        library.AudioSilenceMinimumSeconds,
        library.TrimSilenceWithoutConverting,
        library.MinimumTrackRemovalSavingPercent,
        library.MinimumTrackRemovalSavingBytes,
        library.KeyframeIntervalSeconds);

    private static string? NormaliseEncoderPreset(string? value) =>
        EncoderPresetPolicy.TryNormaliseSelection(value, out var normalised)
            ? normalised
            : value;

    private static ActivityWatcherSnapshot ToSnapshot(ActivityWatcher watcher) => new(
        watcher.Name,
        watcher.Type.ToString(),
        watcher.BaseUrl,
        watcher.Enabled,
        watcher.RefreshOnReplace,
        watcher.ApiToken,
        watcher.ShowViewerNames);

    private static NotificationTargetSnapshot ToSnapshot(NotificationTarget target) => new(
        target.Name,
        target.Type.ToString(),
        target.Url,
        target.Enabled,
        target.NotifyOnReplacement,
        target.NotifyOnFailure,
        target.Token);

    private static ArrConnectionSnapshot ToSnapshot(ArrConnection connection) => new(
        connection.Name,
        connection.Type.ToString(),
        connection.BaseUrl,
        connection.Enabled,
        connection.ApiKey,
        connection.RescanAfterChanges,
        connection.RemotePathPrefix,
        connection.LocalPathPrefix);

    private static IntegrationIdentity Identify(ActivityWatcher watcher) =>
        new(watcher.Name, watcher.Type.ToString(), watcher.BaseUrl);

    private static IntegrationIdentity Identify(ValidatedActivityWatcher watcher) =>
        new(watcher.Name, watcher.Type.ToString(), watcher.BaseUrl);

    private static IntegrationIdentity Identify(NotificationTarget target) =>
        new(target.Name, target.Type.ToString(), target.Url);

    private static IntegrationIdentity Identify(ValidatedNotificationTarget target) =>
        new(target.Name, target.Type.ToString(), target.Url);

    private static IntegrationIdentity Identify(ArrConnection connection) =>
        new(connection.Name, connection.Type.ToString(), connection.BaseUrl);

    private static IntegrationIdentity Identify(ValidatedArrConnection connection) =>
        new(connection.Name, connection.Type.ToString(), connection.BaseUrl);

    // Snapshots are validated before import, so these parses cannot fail here.
    private static T ParseEnum<T>(string value) where T : struct, Enum =>
        Enum.Parse<T>(value, ignoreCase: true);
}
