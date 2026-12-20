using Optimisarr.Api.Workers;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Settings;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Verification;
using Optimisarr.Data;
using System.Globalization;
using System.Text.Json;

namespace Optimisarr.Api.Library;

public enum WorkloadConcurrencyMode { Automatic, Manual }

public sealed record QueueSettings(
    int MaxConcurrentJobs,
    long MinFreeDiskBytes,
    int CpuThreadLimit,
    int LibraryScanIntervalHours,
    EncoderMode EncoderMode,
    bool HardwareDecode,
    HdrToneMapMode HdrToneMapMode,
    VerificationPolicy VerificationPolicy,
    bool ReplacementAllowCrossFilesystem,
    bool DryRunMode,
    int ReplacementQuarantineRetentionDays,
    bool RemoteWorkersEnabled = false,
    bool WorkerVerificationRequired = true,
    WorkloadConcurrencyMode WorkloadConcurrencyMode = WorkloadConcurrencyMode.Automatic,
    int NonVideoSlots = 0,
    int EvidenceValidationSlots = 2)
{
    public WorkloadSlots EffectiveWorkloadSlots(int processors, long availableMemoryBytes) =>
        WorkloadConcurrencyMode == WorkloadConcurrencyMode.Automatic
            ? WorkloadSlots.Automatic(MaxConcurrentJobs, processors, availableMemoryBytes)
            : new WorkloadSlots(Math.Max(1, MaxConcurrentJobs), Math.Clamp(NonVideoSlots, 0, 4),
                Math.Clamp(EvidenceValidationSlots, 1, 4));
}

/// <summary>Reads and writes well-known application settings in the database.</summary>
public sealed class SettingsStore(OptimisarrDbContext db, RemoteWorkersFeature? remoteWorkers = null)
{
    /// <summary>
    /// Whether this deployment offers remote workers at all. The stored switch decides whether an
    /// operator has turned them on; this decides whether the switch exists.
    /// </summary>
    public bool RemoteWorkersAvailable => remoteWorkers?.Available ?? false;

    private static readonly string[] LegacyVerificationSettingKeys =
    [
        "verification.qualityGateEnabled",
        "verification.minimumVmafHarmonicMean",
        "verification.minimumVmafMin",
        "verification.minimumVmafCatastrophicMin",
        "verification.clipVmafEnabled",
        "verification.vmafFrameSubsample",
        SettingKeys.VerificationDurationTolerancePercent,
        SettingKeys.VerificationRequireAudioRetained,
        SettingKeys.VerificationRequireSubtitlesRetained,
        SettingKeys.VerificationRequireSizeReduction,
        SettingKeys.VerificationAudioLoudnessGateEnabled,
        SettingKeys.VerificationMaxLoudnessDriftLufs,
        SettingKeys.VerificationAudioClippingGateEnabled,
        SettingKeys.VerificationMaxTruePeakDbtp,
        SettingKeys.VerificationImageQualityGateEnabled,
        SettingKeys.VerificationMinimumImageSsim,
        SettingKeys.VerificationImageMetadataGateEnabled
    ];

    /// <summary>Conservative default: process one job at a time until the user opts in to more.</summary>
    public const int DefaultMaxConcurrentJobs = 1;

    public const long DefaultMinFreeDiskBytes = 10L * 1024 * 1024 * 1024;
    public const int DefaultLibraryScanIntervalHours = 1;

    /// <summary>
    /// The setting keys that may be exported and imported. Deliberately excludes
    /// secrets and machine-local identifiers (e.g. the Plex client identifier) so an
    /// exported config file carries no credentials and is safe to store or share.
    /// </summary>
    public static readonly IReadOnlySet<string> PortableSettingKeys = new HashSet<string>
    {
        SettingKeys.MaxConcurrentJobs,
        SettingKeys.WorkloadConcurrencyMode,
        SettingKeys.NonVideoSlots,
        SettingKeys.EvidenceValidationSlots,
        SettingKeys.MinFreeDiskBytes,
        SettingKeys.CpuThreadLimit,
        SettingKeys.LibraryScanIntervalHours,
        SettingKeys.EncoderMode,
        SettingKeys.HardwareDecode,
        SettingKeys.HdrToneMapMode,
        SettingKeys.ReplacementAllowCrossFilesystem,
        SettingKeys.DryRunMode,
        SettingKeys.ReplacementQuarantineRetentionDays,
        SettingKeys.RemoteWorkersEnabled,
        SettingKeys.WorkerVerificationRequired,
        SettingKeys.BrandStyle,
        SettingKeys.ColourScheme,
        SettingKeys.LoggingLevel,
        SettingKeys.LoggingKeepDays,
        SettingKeys.LoggingMaxMegabytes,
        SettingKeys.RealCuganPreset,
        SettingKeys.RealCuganScale,
        SettingKeys.RealCuganNoiseLevel
    };

    /// <summary>
    /// Super-resolution values that belong to this machine: whether it runs the experimental engine
    /// at all, which GPU it uses, since device numbers mean nothing on another machine, and which
    /// executables and model files it trusts. A backup naming them is accepted, but they are never
    /// exported or restored.
    /// </summary>
    private static readonly string[] HostLocalSuperResolutionKeys =
    [
        SettingKeys.RealCuganEnabled,
        SettingKeys.RealCuganDevice,
        SettingKeys.RealCuganBinaryPath,
        SettingKeys.RealCuganModelsPath,
        SettingKeys.RealEsrganBinaryPath,
        SettingKeys.RealEsrganModelsPath
    ];

    /// <summary>
    /// Setting keys accepted while reading a backup. Legacy verification keys remain recognised so
    /// backups made before policy became per-library can be upgraded during import, but they are
    /// deliberately absent from <see cref="PortableSettingKeys"/> and are never persisted again.
    /// </summary>
    public static readonly IReadOnlySet<string> RecognizedImportSettingKeys = new HashSet<string>(
        PortableSettingKeys.Concat(LegacyVerificationSettingKeys).Concat(HostLocalSuperResolutionKeys));

    /// <summary>
    /// The legacy single library root, if one was configured before the
    /// multi-library model existed. Used once by the seeder to migrate it.
    /// </summary>
    public async Task<string?> GetLibraryRootAsync(CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.LibraryRoot, cancellationToken);

        return setting?.Value;
    }

    public async Task<int> GetMaxConcurrentJobsAsync(CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.MaxConcurrentJobs, cancellationToken);

        return int.TryParse(setting?.Value, out var value) && value >= 1
            ? value
            : DefaultMaxConcurrentJobs;
    }

    public async Task<SetupState> InitialiseSetupStateAsync(
        bool databaseExistedBeforeStartup,
        CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings
            .FirstOrDefaultAsync(candidate => candidate.Key == SettingKeys.SetupState, cancellationToken);
        var existing = ParseSetupState(setting?.Value);
        var state = SetupState.Initialise(existing, databaseExistedBeforeStartup);
        var initialValues = new Dictionary<string, string>();
        if (existing is null)
        {
            initialValues[SettingKeys.SetupState] = JsonSerializer.Serialize(state);
            if (!databaseExistedBeforeStartup)
            {
                initialValues[SettingKeys.DryRunMode] = bool.TrueString;
            }
        }

        // Preserve the old disabled default on upgrades, including databases without a key.
        // Only a genuinely new deployment with workers available starts ready for pairing.
        if (!await db.AppSettings.AnyAsync(
                candidate => candidate.Key == SettingKeys.RemoteWorkersEnabled,
                cancellationToken))
        {
            initialValues[SettingKeys.RemoteWorkersEnabled] =
                (!databaseExistedBeforeStartup && RemoteWorkersAvailable).ToString(CultureInfo.InvariantCulture);
        }

        // The old implicit value was false. An upgraded database may have no saved key at all,
        // so materialise that old choice before the new true fallback can take effect.
        if (!await db.AppSettings.AnyAsync(
                candidate => candidate.Key == SettingKeys.WorkerVerificationRequired,
                cancellationToken))
        {
            initialValues[SettingKeys.WorkerVerificationRequired] =
                (!databaseExistedBeforeStartup).ToString(CultureInfo.InvariantCulture);
        }

        if (initialValues.Count > 0)
        {
            await UpsertManyAsync(initialValues, cancellationToken);
        }

        return state;
    }

    public async Task<SetupState> GetSetupStateAsync(CancellationToken cancellationToken)
    {
        var value = await db.AppSettings
            .AsNoTracking()
            .Where(setting => setting.Key == SettingKeys.SetupState)
            .Select(setting => setting.Value)
            .FirstOrDefaultAsync(cancellationToken);

        // Missing or malformed state must never force an upgraded installation into setup.
        return ParseSetupState(value) ?? SetupState.CompletedUpgrade;
    }

    public Task SetSetupStateAsync(SetupState state, CancellationToken cancellationToken) =>
        UpsertAsync(SettingKeys.SetupState, JsonSerializer.Serialize(state), cancellationToken);

    public async Task<QueueSettings> GetQueueSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await db.AppSettings
            .AsNoTracking()
            .Where(setting => setting.Key == SettingKeys.MaxConcurrentJobs
                || setting.Key == SettingKeys.WorkloadConcurrencyMode
                || setting.Key == SettingKeys.NonVideoSlots
                || setting.Key == SettingKeys.EvidenceValidationSlots
                || setting.Key == SettingKeys.MinFreeDiskBytes
                || setting.Key == SettingKeys.CpuThreadLimit
                || setting.Key == SettingKeys.LibraryScanIntervalHours
                || setting.Key == SettingKeys.EncoderMode
                || setting.Key == SettingKeys.HardwareDecode
                || setting.Key == SettingKeys.HdrToneMapMode
                || setting.Key == SettingKeys.ReplacementAllowCrossFilesystem
                || setting.Key == SettingKeys.DryRunMode
                || setting.Key == SettingKeys.ReplacementQuarantineRetentionDays
                || setting.Key == SettingKeys.RemoteWorkersEnabled
                || setting.Key == SettingKeys.WorkerVerificationRequired)
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Value, cancellationToken);

        return new QueueSettings(
            ParseInt(settings.GetValueOrDefault(SettingKeys.MaxConcurrentJobs), DefaultMaxConcurrentJobs, min: 1),
            ParseLong(settings.GetValueOrDefault(SettingKeys.MinFreeDiskBytes), DefaultMinFreeDiskBytes, min: 0),
            ParseInt(settings.GetValueOrDefault(SettingKeys.CpuThreadLimit), fallback: 0, min: 0),
            ParseInt(settings.GetValueOrDefault(SettingKeys.LibraryScanIntervalHours), DefaultLibraryScanIntervalHours, min: 1),
            ParseEnum(settings.GetValueOrDefault(SettingKeys.EncoderMode), EncoderMode.Auto),
            // Default on: when a hardware encoder is selected, decode on the GPU too. The
            // builder skips it where it cannot apply, and the dispatcher falls back to
            // software decode if a given source cannot be hardware-decoded.
            ParseBool(settings.GetValueOrDefault(SettingKeys.HardwareDecode), fallback: true),
            // Opt-in because the established software path is the compatibility baseline.
            ParseEnum(settings.GetValueOrDefault(SettingKeys.HdrToneMapMode), HdrToneMapMode.Software),
            VerificationPolicy.Default,
            ParseBool(settings.GetValueOrDefault(SettingKeys.ReplacementAllowCrossFilesystem), fallback: true),
            ParseBool(settings.GetValueOrDefault(SettingKeys.DryRunMode), fallback: false),
            ParseInt(settings.GetValueOrDefault(SettingKeys.ReplacementQuarantineRetentionDays), fallback: 0, min: 0),
            // Startup records the fresh-install default or preserves the historical choice.
            // A missing/malformed key still fails closed.
            ParseBool(settings.GetValueOrDefault(SettingKeys.RemoteWorkersEnabled), fallback: false),
            ParseBool(settings.GetValueOrDefault(SettingKeys.WorkerVerificationRequired), fallback: true),
            ParseEnum(settings.GetValueOrDefault(SettingKeys.WorkloadConcurrencyMode), WorkloadConcurrencyMode.Automatic),
            Math.Clamp(ParseInt(settings.GetValueOrDefault(SettingKeys.NonVideoSlots), fallback: 0, min: 0), 0, 4),
            Math.Clamp(ParseInt(settings.GetValueOrDefault(SettingKeys.EvidenceValidationSlots), fallback: 2, min: 1), 1, 4));
    }

    /// <summary>
    /// Returns the stable client identifier Optimisarr presents to Plex, creating and
    /// persisting one on first use. Plex ties the issued token to this identifier, so
    /// it must stay constant across the create-PIN and poll steps and across restarts.
    /// </summary>
    public async Task<string> GetOrCreatePlexClientIdentifierAsync(CancellationToken cancellationToken)
    {
        var existing = await db.AppSettings
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.PlexClientIdentifier, cancellationToken);
        if (!string.IsNullOrWhiteSpace(existing?.Value))
        {
            return existing.Value;
        }

        var identifier = Guid.NewGuid().ToString("N");
        await UpsertAsync(SettingKeys.PlexClientIdentifier, identifier, cancellationToken);
        return identifier;
    }

    /// <summary>Whether the operator manually paused the queue (persists across restarts).</summary>
    public async Task<bool> GetQueuePausedAsync(CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.QueuePaused, cancellationToken);

        return ParseBool(setting?.Value, fallback: false);
    }

    public Task SetQueuePausedAsync(bool paused, CancellationToken cancellationToken) =>
        UpsertAsync(SettingKeys.QueuePaused, paused.ToString(CultureInfo.InvariantCulture), cancellationToken);

    /// <summary>Normalise writes from older browsers for portable backups and downgrades.</summary>
    public Task SaveCurrentBrandAsync(CancellationToken cancellationToken) =>
        UpsertAsync(SettingKeys.BrandStyle, BrandStyles.Current, cancellationToken);

    public async Task<string> GetColourSchemeAsync(CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SettingKeys.ColourScheme, cancellationToken);

        return ColourSchemes.Normalise(setting?.Value);
    }

    public Task SetColourSchemeAsync(string colourScheme, CancellationToken cancellationToken) =>
        UpsertAsync(SettingKeys.ColourScheme, ColourSchemes.Normalise(colourScheme), cancellationToken);

    /// <summary>Sets the global concurrency limit. Clamped to at least 1.</summary>
    public async Task SetMaxConcurrentJobsAsync(int value, CancellationToken cancellationToken)
    {
        var clamped = Math.Max(1, value);
        await UpsertAsync(SettingKeys.MaxConcurrentJobs, clamped.ToString(), cancellationToken);
    }

    public async Task SetQueueSettingsAsync(QueueSettings settings, CancellationToken cancellationToken)
    {
        await UpsertManyAsync(new Dictionary<string, string>
        {
            [SettingKeys.MaxConcurrentJobs] = Math.Max(1, settings.MaxConcurrentJobs).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.WorkloadConcurrencyMode] = settings.WorkloadConcurrencyMode.ToString(),
            [SettingKeys.NonVideoSlots] = Math.Clamp(settings.NonVideoSlots, 0, 4).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.EvidenceValidationSlots] = Math.Clamp(settings.EvidenceValidationSlots, 1, 4).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.MinFreeDiskBytes] = Math.Max(0, settings.MinFreeDiskBytes).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.CpuThreadLimit] = Math.Max(0, settings.CpuThreadLimit).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.LibraryScanIntervalHours] = Math.Max(1, settings.LibraryScanIntervalHours).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.EncoderMode] = settings.EncoderMode.ToString(),
            [SettingKeys.HardwareDecode] = settings.HardwareDecode.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.HdrToneMapMode] = settings.HdrToneMapMode.ToString(),
            [SettingKeys.ReplacementAllowCrossFilesystem] =
                settings.ReplacementAllowCrossFilesystem.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.DryRunMode] =
                settings.DryRunMode.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.ReplacementQuarantineRetentionDays] =
                Math.Max(0, settings.ReplacementQuarantineRetentionDays).ToString(CultureInfo.InvariantCulture),
            [SettingKeys.RemoteWorkersEnabled] =
                settings.RemoteWorkersEnabled.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.WorkerVerificationRequired] = settings.WorkerVerificationRequired.ToString(CultureInfo.InvariantCulture)
        }, cancellationToken);
    }

    /// <summary>
    /// Reads the super-resolution engine options. Missing or unparseable values — an old
    /// database, a foreign backup — fall back per field to the documented defaults, so what the
    /// API returns is the configuration that would actually take effect, never a half-read one.
    /// </summary>
    public async Task<SuperResolutionOptions> GetSuperResolutionOptionsAsync(CancellationToken cancellationToken)
    {
        var settings = await db.AppSettings
            .AsNoTracking()
            .Where(setting => setting.Key == SettingKeys.RealCuganEnabled
                || setting.Key == SettingKeys.RealCuganPreset
                || setting.Key == SettingKeys.RealCuganScale
                || setting.Key == SettingKeys.RealCuganNoiseLevel
                || setting.Key == SettingKeys.RealCuganDevice
                || setting.Key == SettingKeys.RealCuganBinaryPath
                || setting.Key == SettingKeys.RealCuganModelsPath)
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Value, cancellationToken);

        var defaults = SuperResolutionOptions.Defaults;
        return new SuperResolutionOptions(
            ParseBool(settings.GetValueOrDefault(SettingKeys.RealCuganEnabled), defaults.Enabled),
            ParseChoice(settings.GetValueOrDefault(SettingKeys.RealCuganPreset), defaults.Preset,
                RealCuganModelCatalog.Presets),
            ParseInt(settings.GetValueOrDefault(SettingKeys.RealCuganScale), defaults.Scale,
                min: SuperResolutionOptions.Scales.Min(), max: SuperResolutionOptions.Scales.Max()),
            ParseInt(settings.GetValueOrDefault(SettingKeys.RealCuganNoiseLevel), defaults.NoiseLevel, min: -1, max: 3),
            ParseDevice(settings.GetValueOrDefault(SettingKeys.RealCuganDevice), defaults.Device),
            settings.GetValueOrDefault(SettingKeys.RealCuganBinaryPath, defaults.BinaryPath),
            settings.GetValueOrDefault(SettingKeys.RealCuganModelsPath, defaults.ModelsPath));
    }

    /// <summary>Where this machine keeps Real-ESRGAN. Empty paths mean the bundled engine.</summary>
    public async Task<SuperResolutionEnginePaths> GetRealEsrganPathsAsync(CancellationToken cancellationToken)
    {
        var settings = await db.AppSettings
            .AsNoTracking()
            .Where(setting => setting.Key == SettingKeys.RealEsrganBinaryPath || setting.Key == SettingKeys.RealEsrganModelsPath)
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Value, cancellationToken);
        return new SuperResolutionEnginePaths(
            settings.GetValueOrDefault(SettingKeys.RealEsrganBinaryPath, string.Empty),
            settings.GetValueOrDefault(SettingKeys.RealEsrganModelsPath, string.Empty));
    }

    public Task SetRealEsrganPathsAsync(SuperResolutionEnginePaths paths, CancellationToken cancellationToken) =>
        UpsertManyAsync(new Dictionary<string, string>
        {
            [SettingKeys.RealEsrganBinaryPath] = paths.BinaryPath,
            [SettingKeys.RealEsrganModelsPath] = paths.ModelsPath,
        }, cancellationToken);

    /// <summary>The run a library's choice makes on this machine.</summary>
    public async Task<SuperResolutionOptions> GetSuperResolutionOptionsForAsync(
        string? engine, string? model, int? scale, CancellationToken cancellationToken)
    {
        var server = await GetSuperResolutionOptionsAsync(cancellationToken);
        return engine is null
            ? server
            : server.ForEngine(await GetRealEsrganPathsAsync(cancellationToken), engine, model, scale);
    }

    /// <summary>
    /// Persists the super-resolution options verbatim. Callers validate first — the settings API
    /// rejects unsupported combinations with a clear error rather than storing them.
    /// </summary>
    public Task SetSuperResolutionOptionsAsync(SuperResolutionOptions options, CancellationToken cancellationToken) =>
        UpsertManyAsync(new Dictionary<string, string>
        {
            [SettingKeys.RealCuganEnabled] = options.Enabled.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.RealCuganPreset] = options.Preset,
            [SettingKeys.RealCuganScale] = options.Scale.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.RealCuganNoiseLevel] = options.NoiseLevel.ToString(CultureInfo.InvariantCulture),
            [SettingKeys.RealCuganDevice] = options.Device,
            [SettingKeys.RealCuganBinaryPath] = options.BinaryPath,
            [SettingKeys.RealCuganModelsPath] = options.ModelsPath,
        }, cancellationToken);

    /// <summary>Reads the exportable settings as raw key/value pairs. Secrets are never included.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ExportSettingsAsync(CancellationToken cancellationToken)
    {
        var keys = PortableSettingKeys;
        return await db.AppSettings
            .AsNoTracking()
            .Where(setting => keys.Contains(setting.Key))
            .OrderBy(setting => setting.Key)
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Value, cancellationToken);
    }

    /// <summary>
    /// Upserts imported settings, ignoring any key that is not exportable. Values are
    /// stored verbatim; an out-of-range value falls back to its default when read, so a
    /// bad import can never produce unsafe behaviour.
    /// </summary>
    public async Task<int> ImportSettingsAsync(
        IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken)
    {
        var portable = values
            .Where(pair => PortableSettingKeys.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        if (portable.Count == 0)
        {
            return 0;
        }

        await UpsertManyAsync(portable, cancellationToken);
        return portable.Count;
    }

    private async Task UpsertAsync(string key, string value, CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = DateTimeOffset.UtcNow });
        }
        else
        {
            setting.Value = value;
            setting.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static SetupState? ParseSetupState(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<SetupState>(value);
            return state is
            {
                Version: SetupState.CurrentVersion,
                CompletedStep: >= 0 and <= SetupState.StepCount
            }
                && (state.Completed
                    ? state.CompletedStep == SetupState.StepCount
                    : state.CompletedStep < SetupState.StepCount)
                ? state
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task UpsertManyAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var keys = values.Keys.ToArray();
        var existing = await db.AppSettings
            .Where(setting => keys.Contains(setting.Key))
            .ToDictionaryAsync(setting => setting.Key, cancellationToken);

        foreach (var (key, value) in values)
        {
            if (existing.TryGetValue(key, out var setting))
            {
                setting.Value = value;
                setting.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = DateTimeOffset.UtcNow });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<SavedLogging> GetSavedLoggingAsync(CancellationToken cancellationToken)
    {
        var values = await db.AppSettings.AsNoTracking()
            .Where(setting => setting.Key.StartsWith("logging."))
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Value, cancellationToken);
        return new(LoggingOptions.ParseLevel(values.GetValueOrDefault(SettingKeys.LoggingLevel)),
            values.GetValueOrDefault(SettingKeys.LoggingFolder),
            Number(SettingKeys.LoggingKeepDays), Number(SettingKeys.LoggingMaxMegabytes));

        int? Number(string key) => int.TryParse(values.GetValueOrDefault(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Stores only the values given, so saving one setting never overwrites another.</summary>
    public Task SaveLoggingAsync(SavedLogging saved, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>();
        if (saved.Level is { } level) values[SettingKeys.LoggingLevel] = level.ToString();
        if (saved.Folder is { } folder) values[SettingKeys.LoggingFolder] = folder;
        if (saved.KeepDays is { } days) values[SettingKeys.LoggingKeepDays] = days.ToString(CultureInfo.InvariantCulture);
        if (saved.MaxMegabytes is { } megabytes) values[SettingKeys.LoggingMaxMegabytes] = megabytes.ToString(CultureInfo.InvariantCulture);
        return UpsertManyAsync(values, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetLogFoldersUsedAsync(CancellationToken cancellationToken)
    {
        var value = await db.AppSettings.AsNoTracking().Where(setting => setting.Key == SettingKeys.LoggingFoldersUsed)
            .Select(setting => setting.Value).FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(value)) return [];
        try { return JsonSerializer.Deserialize<string[]>(value) ?? []; }
        catch (JsonException) { return []; }
    }

    public Task SetLogFoldersUsedAsync(IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        UpsertAsync(SettingKeys.LoggingFoldersUsed, JsonSerializer.Serialize(folders), cancellationToken);

    /// <summary>The moment job logs began on this server, recorded the first time it is asked for.</summary>
    public async Task<DateTimeOffset> GetOrSetLoggingStartedAtAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        var value = await db.AppSettings.AsNoTracking().Where(setting => setting.Key == SettingKeys.LoggingStartedAt)
            .Select(setting => setting.Value).FirstOrDefaultAsync(cancellationToken);
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started)) return started;
        await UpsertAsync(SettingKeys.LoggingStartedAt, nowUtc.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
        return nowUtc;
    }

    private static int ParseInt(string? value, int fallback, int min, int max = int.MaxValue) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= min
            && parsed <= max
            ? parsed
            : fallback;

    private static long ParseLong(string? value, long fallback, long min) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= min
            ? parsed
            : fallback;

    private static double ParseDouble(string? value, double fallback, double min) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed >= min
            ? parsed
            : fallback;

    // The true-peak ceiling is legitimately negative (e.g. -1 dBTP), so it has no floor.
    private static double ParseDouble(string? value, double fallback) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? parsed
            : fallback;

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;

    /// <summary>A stored choice that must be one of a fixed set; anything else reads as the fallback.</summary>
    private static string ParseChoice(string? value, string fallback, IReadOnlyList<string> choices) =>
        value is not null && choices.Contains(value) ? value : fallback;

    private static string ParseDevice(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (value is "auto" or "cpu") return value;
        if (value.StartsWith("gpu:", StringComparison.Ordinal)
            && int.TryParse(value["gpu:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)
            && index >= 0)
        {
            return value;
        }
        return fallback;
    }

    private static T ParseEnum<T>(string? value, T fallback)
        where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
}
