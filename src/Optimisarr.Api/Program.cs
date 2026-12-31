using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Workers;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Metrics;
using Optimisarr.Api.OpenApi;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Setup;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Security;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Settings;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

var builder = WebApplication.CreateBuilder(args);
var adminToken = Environment.GetEnvironmentVariable(AdminTokenAuth.EnvironmentVariable)?.Trim();

builder.Services.AddOpenApi(options => options.AddDocumentTransformer<OptimisarrOpenApiTransformer>());
builder.Services.AddSignalR();
// Long encodes should survive a routine container update. QueueDispatcher drains active work and
// only cancels it when this bounded shutdown window is exhausted.
builder.Services.Configure<HostOptions>(options =>
    options.ShutdownTimeout = TimeSpan.FromHours(2));
// The transcoding/detection ffmpeg. Defaults to "ffmpeg" on PATH, but can be pointed at a
// hardware-capable build (e.g. jellyfin-ffmpeg, which bundles Intel iHD + oneVPL and NVENC)
// via OPTIMISARR_FFMPEG. Detection and transcode share it so the encoder list never lies
// about what the encoder actually is.
var transcodeFfmpeg = MediaToolCommands.ResolveFfmpeg(
    Environment.GetEnvironmentVariable("OPTIMISARR_FFMPEG"));
var ffprobe = MediaToolCommands.ResolveFfprobe(
    Environment.GetEnvironmentVariable("OPTIMISARR_FFPROBE"), transcodeFfmpeg);
// VMAF/loudness/image-SSIM measurement needs an ffmpeg built with libvmaf, which may be a
// different binary from the transcoding ffmpeg (e.g. jellyfin-ffmpeg). Point it via
// OPTIMISARR_FFMPEG_VMAF; falls back to "ffmpeg" on PATH. Still-image encoding also prefers it
// when configured because newer static builds decode HEIF Tile Grids natively without relying on
// hardware encoders.
var vmafFfmpeg = Environment.GetEnvironmentVariable("OPTIMISARR_FFMPEG_VMAF");
var vmafFfprobe = Environment.GetEnvironmentVariable("OPTIMISARR_FFPROBE_VMAF");
var cudaVmafFfmpeg = Environment.GetEnvironmentVariable("OPTIMISARR_FFMPEG_VMAF_CUDA");
var imageFfmpeg = string.IsNullOrWhiteSpace(vmafFfmpeg) ? transcodeFfmpeg : vmafFfmpeg;
builder.Services.AddSingleton(new TranscodeOptions(transcodeFfmpeg, imageFfmpeg));
builder.Services.AddSingleton(new HardwareCapabilityService(transcodeFfmpeg));
builder.Services.AddSingleton<LibraryScanner>();
builder.Services.AddSingleton<Optimisarr.Api.Workers.WorkerPairingService>();
var mediaProbe = new MediaProbeService(ffprobe, vmafFfprobe);
builder.Services.AddSingleton(mediaProbe);
builder.Services.AddSingleton<IMediaProbeService>(mediaProbe);
builder.Services.AddSingleton<Optimisarr.Core.SuperResolution.ISuperResolutionSourceProbe>(
    new Optimisarr.Core.SuperResolution.SuperResolutionSourceProbe(ffprobe));
builder.Services.AddSingleton(new SubtitleTimelineProbe(ffprobe));
builder.Services.AddSingleton<SubtitleTimelineVerdicts>();
builder.Services.AddSingleton(new InputTimestampOffset(ffprobe));
builder.Services.AddSingleton(new SourceTimestampFacts(ffprobe));
builder.Services.AddSingleton(new DecodeHealthCheck(transcodeFfmpeg));
// Black-bar detection is a decode-only pass, so it uses the transcoding ffmpeg like the decode check.
builder.Services.AddSingleton(new CropDetectService(transcodeFfmpeg));
builder.Services.AddSingleton(new SilenceDetectService(transcodeFfmpeg));
builder.Services.AddSingleton(new KeptAudioComparisonService(transcodeFfmpeg));
builder.Services.AddSingleton<MusicTagService>();
var timestampIntegrity = new TimestampIntegrityCheck(ffprobe, transcodeFfmpeg);
builder.Services.AddSingleton(timestampIntegrity);
builder.Services.AddSingleton<ISourceTimelinePreflight>(
    new SourceTimelinePreflight(mediaProbe, timestampIntegrity, ffprobe));
builder.Services.AddSingleton(new ReferenceFrameAlignmentProbe(ffprobe));
builder.Services.AddSingleton<ISourceWindowBytesProbe>(new SourceWindowBytesProbe(ffprobe));
builder.Services.AddSingleton(new ToolDetectionService(transcodeFfmpeg, vmafFfmpeg, ffprobe, cudaVmafFfmpeg));
builder.Services.AddSingleton<IRequiredToolsGate, RequiredToolsGate>();
builder.Services.AddSingleton(new QualityScoreService(vmafFfmpeg, cudaVmafFfmpeg));
// Explicit research opt-in: this adds server CPU scoring even for sidecar-verified candidates.
// It never supplies gate evidence or substitutes for a missing worker measurement.
builder.Services.AddSingleton(services => new VmafShadowService(
    string.Equals(Environment.GetEnvironmentVariable("OPTIMISARR_VMAF_SHADOW_SERVER"), "1", StringComparison.Ordinal),
    (source, candidate, context, token) => services.GetRequiredService<QualityScoreService>()
        .MeasureAsync(source, candidate, context, token)));
builder.Services.AddSingleton(new LoudnessService(vmafFfmpeg));
builder.Services.AddSingleton(new ImageQualityService(vmafFfmpeg));
var imageExiftool = Environment.GetEnvironmentVariable("OPTIMISARR_EXIFTOOL") ?? "exiftool";
builder.Services.AddSingleton(_ =>
{
    var metric = Environment.GetEnvironmentVariable("OPTIMISARR_IMAGE_QUALITY")
        ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows()
            ? "optimisarr-image-quality.exe" : "optimisarr-image-quality");
    var service = File.Exists(metric)
        ? new ImagePerceptualQualityService(metric, imageFfmpeg, mediaProbe, imageExiftool)
        : null;
    return new ImagePerceptualObservationService(service is null ? null : service.MeasureAsync);
});
builder.Services.AddSingleton(new ImageComparisonReferenceService(imageFfmpeg));
// The portable image marker is written/read with exiftool (ffmpeg's still encoders drop
// -metadata). Point at a specific binary via OPTIMISARR_EXIFTOOL; falls back to "exiftool" on PATH.
builder.Services.AddSingleton(new ImageMarkerService(Environment.GetEnvironmentVariable("OPTIMISARR_EXIFTOOL")));
builder.Services.AddSingleton(new ImageMetadataService(Environment.GetEnvironmentVariable("OPTIMISARR_EXIFTOOL")));
builder.Services.AddSingleton(_ =>
{
    var metric = Environment.GetEnvironmentVariable("OPTIMISARR_AUDIO_QUALITY");
    var service = AudioQualityTools.Create(transcodeFfmpeg, ffprobe, metric,
        Path.Combine(Path.GetTempPath(), "optimisarr-audio-quality"));
    return new AudioQualityObservationService(service is null ? null : service.MeasureAsync);
});
builder.Services.AddSingleton<VerificationService>();
builder.Services.AddSingleton<IWorkerSampleSource, WorkerSampleSource>();
builder.Services.AddSingleton<WorkerSamplePreparations>();
builder.Services.AddSingleton<WorkerSoundtrackSelections>();
builder.Services.AddSingleton(_ =>
{
    var service = AudioQualityTools.Create(transcodeFfmpeg, ffprobe, Environment.GetEnvironmentVariable("OPTIMISARR_AUDIO_QUALITY"),
        Path.Combine(Path.GetTempPath(), "optimisarr-soundtrack-quality"));
    return new SoundtrackQualityObservationService(null, service is null ? null : service.MeasureTracksAsync);
});
builder.Services.AddSingleton(LoggingEnvironment.Read(Environment.GetEnvironmentVariable));
builder.Services.AddSingleton<LoggingSettings>();
builder.Services.AddSingleton(services => new LogSecrets(services.GetRequiredService<IServiceScopeFactory>(), adminToken));
builder.Services.AddSingleton<JobLogStore>();
builder.Services.AddSingleton<LogHousekeeping>();
builder.Services.AddSingleton<IJobActivitySink, JobLogFeed>();
builder.Services.AddSingleton<LogFileLoggerProvider>();
builder.Services.AddSingleton<ILoggerProvider>(services => services.GetRequiredService<LogFileLoggerProvider>());
// The provider decides for itself whether the level is Verbose; the container log keeps its own filter.
builder.Logging.AddFilter<LogFileLoggerProvider>("Optimisarr", LogLevel.Debug);
builder.Services.AddHostedService<LogHousekeepingWorker>();
builder.Services.AddSingleton(RemoteWorkersFeature.FromEnvironment());
builder.Services.AddSingleton<WorkerUploadOptions>();
builder.Services.AddScoped<SettingsStore>();
builder.Services.AddScoped<ConfigPortabilityService>();
builder.Services.AddSingleton<LibraryInventoryLocks>();
builder.Services.AddScoped<LibraryInventoryService>();
builder.Services.AddSingleton<Optimisarr.Api.Deduplication.FileOperationClaims>();
builder.Services.AddSingleton<IFileReservationKeys>(sp => sp.GetRequiredService<Optimisarr.Api.Deduplication.FileOperationClaims>());
builder.Services.AddSingleton<Optimisarr.Api.Deduplication.DedupeJournalStore>();
builder.Services.AddSingleton<Optimisarr.Api.Deduplication.DedupeQuarantineService>();
builder.Services.AddSingleton<Optimisarr.Api.Deduplication.DedupeCleanupRunner>(services => new Optimisarr.Api.Deduplication.DedupeCleanupRunner(
    services.GetRequiredService<IServiceScopeFactory>(),
    services.GetRequiredService<ExactDuplicateStore>(),
    services.GetRequiredService<Optimisarr.Api.Deduplication.DedupeJournalStore>(),
    services.GetRequiredService<Optimisarr.Api.Deduplication.DedupeQuarantineService>(),
    services.GetRequiredService<IHostApplicationLifetime>(),
    services.GetRequiredService<ILogger<Optimisarr.Api.Deduplication.DedupeCleanupRunner>>()));
builder.Services.AddHostedService<Optimisarr.Api.Deduplication.DedupeJournalRecovery>();
builder.Services.AddSingleton<ExactDuplicateStore>();
builder.Services.AddSingleton<ExactDuplicateScanner>();
builder.Services.AddSingleton<ExactDuplicateCoordinator>();
builder.Services.AddHostedService(s => s.GetRequiredService<ExactDuplicateCoordinator>());
builder.Services.AddSingleton(services => new Optimisarr.Api.Deduplication.AutoDedupeService(
    services.GetRequiredService<IServiceScopeFactory>(),
    services.GetRequiredService<ExactDuplicateCoordinator>(),
    services.GetRequiredService<Optimisarr.Api.Deduplication.DedupeCleanupRunner>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<Optimisarr.Api.Deduplication.AutoDedupeService>>()));
builder.Services.AddHostedService<Optimisarr.Api.Deduplication.AutoDedupeWorker>();
builder.Services.AddScoped<CandidateService>();
builder.Services.AddScoped<InventoryQueries>();
builder.Services.AddScoped<ArrActivityService>();
builder.Services.AddHttpClient(ArrTrackedFilesService.ClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<ArrTrackedFilesService>(services => new ArrTrackedFilesService(
    services.GetRequiredService<OptimisarrDbContext>(),
    services.GetRequiredService<IHttpClientFactory>(),
    services.GetRequiredService<ILogger<ArrTrackedFilesService>>()));
builder.Services.AddScoped<JobEnqueueService>();
builder.Services.AddSingleton<ArrWebhookSettlingQueue>();
builder.Services.AddSingleton<ArrWebhookGate>();
builder.Services.AddSingleton<ArrWebhookIntakeOptions>();
builder.Services.AddScoped<ArrWebhookService>();
builder.Services.AddScoped<PreviewService>();
builder.Services.AddScoped<LibraryRemovalService>();
builder.Services.AddSingleton<ICalibrationRandomizer, CryptographicCalibrationRandomizer>();
builder.Services.AddSingleton<BlindCalibrationService>();
builder.Services.AddScoped<ArrRescanService>();
builder.Services.AddScoped<LibraryRefreshService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<ProviderConnectService>();
builder.Services.AddSingleton<ReplacementCoordinator>();
builder.Services.AddScoped<ReplacementService>();
builder.Services.AddScoped<LifetimeStatsStore>();
builder.Services.AddScoped<TimedCleanupService>();
builder.Services.AddHttpClient();
// Telegram bot tokens and some webhook secrets live in request URLs. Suppress the framework's
// full-URL HTTP logging for notification delivery; NotificationService emits secret-safe status logs.
builder.Services.AddHttpClient(NotificationService.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
// Artwork is fetched only from explicitly configured services. Do not follow redirects to an
// untrusted host, do not log token-bearing image URLs, and retain the existing 10-second UI budget.
builder.Services.AddHttpClient(ArtworkService.HttpClientName, client =>
    client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ActivityMonitor>();
builder.Services.AddSingleton<ActiveEncodeRegistry>();
builder.Services.AddSingleton<IProcessSignals, PosixProcessSignals>();
builder.Services.AddSingleton<QueuePauseControl>();
builder.Services.AddSingleton<IQueuePauseStateStore, QueuePauseStateStore>();
builder.Services.AddSingleton<QueuePauseManager>();
// Singleton so its resolved-artwork cache survives across requests.
builder.Services.AddSingleton<ArtworkService>();
builder.Services.AddSingleton<INotificationArtworkProvider>(
    services => services.GetRequiredService<ArtworkService>());
builder.Services.AddSingleton(new PerceptualResourceAdmission(
    root => NativeWorkingVolume.Read(root, LinuxMemoryAvailability.ReadCurrent), PerceptualJobResourcePool.Shared));
builder.Services.AddSingleton<QueueDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<QueueDispatcher>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlindCalibrationService>());
builder.Services.AddHostedService<SystemMetricsBroadcaster>();
builder.Services.AddHostedService<TimedCleanupWorker>();
builder.Services.AddHostedService<AutoEnqueueWorker>();
builder.Services.AddHostedService<LibraryScanWorker>();
builder.Services.AddHostedService<MediaProbeWorker>();
builder.Services.AddHostedService<ArrWebhookSettlingWorker>();
builder.Services.AddSingleton<MediaProbeBatches>();
builder.Services.AddHostedService<MediaProbeBatchWorker>();

var configDirectory = ResolveConfigDirectory(builder.Environment);
Directory.CreateDirectory(configDirectory);
builder.Services.AddSingleton(LogPaths.Resolve(configDirectory, builder.Environment));

var databasePath = Path.Combine(configDirectory, "optimisarr.db");
var databaseExistedBeforeStartup = File.Exists(databasePath);
builder.Services.AddDbContext<OptimisarrDbContext>(options =>
{
    options.UseSqlite($"Data Source={databasePath}");
});

// The queue feed of a large library is several MB of JSON per poll; it compresses about
// tenfold. Only text types are listed, so media, previews and worker transfers are sent as they are.
builder.Services.AddResponseCompression(options =>
{
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    options.MimeTypes = ["application/json", "application/problem+json", "text/javascript", "application/javascript", "text/css", "text/html"];
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(
    options => options.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(
    options => options.Level = System.IO.Compression.CompressionLevel.Fastest);

var app = builder.Build();
app.Services.GetRequiredService<LogFileLoggerProvider>().WriteTo(app.Services.GetRequiredService<JobLogStore>());

if (!AdminTokenAuth.Required(adminToken))
{
    app.Logger.LogWarning(
        "{EnvironmentVariable} is not set. Optimisarr has no built-in authentication; keep it on a trusted network or behind an authenticated reverse proxy.",
        AdminTokenAuth.EnvironmentVariable);
}

using (var scope = app.Services.CreateScope())
{
    // Migrations are versioned and idempotent: applying an up-to-date database
    // is a no-op, so this is safe to run on every startup.
    var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
    await db.Database.MigrateAsync();

    var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
    await settings.InitialiseSetupStateAsync(databaseExistedBeforeStartup, CancellationToken.None);
    await LibrarySeeder.MigrateLegacyLibraryRootAsync(db, settings, CancellationToken.None);

    // One-time: re-probe files left as Unknown by databases predating media-kind classification.
    await MediaKindBackfill.ResetUnknownProbedFilesAsync(db, CancellationToken.None);
    await JobSourceSizeBackfill.FillFromReportsAsync(db, CancellationToken.None);

    await app.Services.GetRequiredService<LogHousekeeping>().StartAsync(CancellationToken.None);

    // Replacement and rollback intent is recorded before the first filesystem move. Reconcile any
    // interrupted operation before queue workers start so no job can race its own recovery.
    var replacement = scope.ServiceProvider.GetRequiredService<ReplacementService>();
    await replacement.RecoverPendingAsync(CancellationToken.None);
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Content-hashed assets (Vite output under /assets) can cache forever; index.html and the
// unhashed theme-boot.js entry script must never be cached, or a browser keeps loading the
// previous deploy's boot code or asset hashes and never sees new UI.
var staticFileOptions = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var headers = ctx.Context.Response.Headers;
        if (ctx.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase)
            || ctx.File.Name.Equals("theme-boot.js", StringComparison.OrdinalIgnoreCase))
        {
            headers.CacheControl = "no-cache, no-store, must-revalidate";
        }
        else if (ctx.Context.Request.Path.StartsWithSegments("/assets"))
        {
            headers.CacheControl = "public, max-age=31536000, immutable";
        }
    },
};

app.UseSecurityHeaders();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(staticFileOptions);

app.Use(async (context, next) =>
{
    if (!AdminTokenAuth.Required(adminToken)
        || AdminTokenAuth.IsOpenPath(context.Request.Path)
        || !AdminTokenAuth.IsProtectedPath(context.Request.Path))
    {
        await next();
        return;
    }

    if (AdminTokenAuth.IsAuthorized(context.Request, adminToken!))
    {
        if (AdminTokenAuth.HasBearerToken(context.Request))
        {
            // Media elements cannot attach an Authorization header. Establish an HttpOnly,
            // same-site cookie from a successful bearer request so their plain content URLs stay
            // authenticated without putting the admin token in query strings or browser history.
            var forwardedScheme = context.Request.Headers["X-Forwarded-Proto"]
                .ToString()
                .Split(',', 2)[0]
                .Trim();
            var secureCookie = context.Request.IsHttps
                || string.Equals(forwardedScheme, "https", StringComparison.OrdinalIgnoreCase);
            AdminTokenAuth.SetSessionCookie(context.Response, adminToken!, secureCookie);
        }
        await next();
        return;
    }

    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    await context.Response.WriteAsJsonAsync(
        new ApiError("auth.required", "Admin token required."),
        context.RequestAborted);
});

app.Use(async (context, next) =>
{
    try { await next(); }
    catch (DedupeReservationConflictException exception) when (!context.Response.HasStarted)
    {
        await ApiErrors.Conflict("dedupe.reserved", exception.Message).ExecuteAsync(context);
    }
    catch (FileCleanupDeferredException exception) when (!context.Response.HasStarted)
    {
        await ApiErrors.Conflict("work.cleanupDeferred", exception.Message).ExecuteAsync(context);
    }
});
app.MapHealthEndpoints(adminToken, configDirectory);

app.MapSystemEndpoints();

app.MapLibraryEndpoints();

app.MapArrWebhookEndpoints();

app.MapCalibrationEndpoints();

app.MapMediaAndQueueEndpoints();
app.MapLoggingEndpoints();
app.MapBatchEndpoints();
app.MapExactDuplicateEndpoints();

app.MapStatsEndpoints(configDirectory);

app.MapReplacementEndpoints();

app.MapWorkerEndpoints();

app.MapWorkerLeaseEndpoints();
app.MapWorkerLogEndpoints();

app.MapWorkerPerceptualSearchEndpoints();

app.MapWorkerSourceEndpoints();

app.MapWorkerResultEndpoints();

app.MapHub<JobsHub>("/hubs/jobs");

app.MapFallbackToFile("index.html", staticFileOptions);

await app.RunAsync();


static string ResolveConfigDirectory(IHostEnvironment environment)
{
    var configured = Environment.GetEnvironmentVariable("OPTIMISARR_CONFIG_DIR");
    if (!string.IsNullOrWhiteSpace(configured))
    {
        return configured;
    }

    return Directory.Exists("/config")
        ? "/config"
        : Path.Combine(environment.ContentRootPath, "config");
}

internal sealed record SettingsDto(
    int MaxConcurrentJobs,
    long MinFreeDiskBytes,
    int CpuThreadLimit,
    int LibraryScanIntervalHours,
    string EncoderMode,
    bool HardwareDecode,
    string? HdrToneMapMode,
    bool ReplacementAllowCrossFilesystem,
    bool DryRunMode,
    int ReplacementQuarantineRetentionDays,
    bool RemoteWorkersEnabled = false,
    bool RemoteWorkersAvailable = false,
    bool? WorkerVerificationRequired = null,
    string? WorkloadConcurrencyMode = null,
    int? NonVideoSlots = null,
    int? EvidenceValidationSlots = null,
    int? AutomaticNonVideoSlots = null,
    int? AutomaticEvidenceValidationSlots = null,
    SuperResolutionSettingsDto? SuperResolution = null)
{
    public static SettingsDto From(
        QueueSettings settings,
        bool remoteWorkersAvailable = false,
        SuperResolutionOptions? superResolution = null,
        SuperResolutionEnginePaths? realEsrgan = null) => new(
        settings.MaxConcurrentJobs,
        settings.MinFreeDiskBytes,
        settings.CpuThreadLimit,
        settings.LibraryScanIntervalHours,
        settings.EncoderMode.ToString(),
        settings.HardwareDecode,
        settings.HdrToneMapMode.ToString(),
        settings.ReplacementAllowCrossFilesystem,
        settings.DryRunMode,
        settings.ReplacementQuarantineRetentionDays,
        settings.RemoteWorkersEnabled,
        remoteWorkersAvailable,
        settings.WorkerVerificationRequired,
        settings.WorkloadConcurrencyMode.ToString(),
        settings.NonVideoSlots,
        settings.EvidenceValidationSlots,
        WorkloadSlots.Automatic(settings.MaxConcurrentJobs, Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes).NonVideo,
        WorkloadSlots.Automatic(settings.MaxConcurrentJobs, Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes).Evidence,
        superResolution is null ? null : SuperResolutionSettingsDto.From(superResolution, realEsrgan ?? SuperResolutionEnginePaths.Bundled));
}

/// <summary>
/// The super-resolution section of the settings. The preset, scale, denoise level and paths
/// describe Real-CUGAN, which a library uses unless it chooses another engine; the device is this
/// machine's for every engine, and Real-ESRGAN adds only where it is installed.
/// </summary>
internal sealed record SuperResolutionSettingsDto(
    bool Enabled,
    string Preset,
    int Scale,
    int NoiseLevel,
    string Device,
    string BinaryPath,
    string ModelsPath,
    string? RealEsrganBinaryPath = null,
    string? RealEsrganModelsPath = null)
{
    public const string Engine = "realcugan";

    public static SuperResolutionSettingsDto From(SuperResolutionOptions options, SuperResolutionEnginePaths realEsrgan) => new(
        options.Enabled,
        options.Preset,
        options.Scale,
        options.NoiseLevel,
        options.Device,
        options.BinaryPath,
        options.ModelsPath,
        realEsrgan.BinaryPath,
        realEsrgan.ModelsPath);

    /// <summary>A path a client left out keeps what is saved; an empty one returns to the bundled engine.</summary>
    public SuperResolutionEnginePaths ToRealEsrganPaths(SuperResolutionEnginePaths saved) =>
        new(RealEsrganBinaryPath ?? saved.BinaryPath, RealEsrganModelsPath ?? saved.ModelsPath);

    public SuperResolutionOptions ToOptions() => new(
        Enabled, Preset, Scale, NoiseLevel, Device, BinaryPath, ModelsPath);
}

internal sealed record QueueStatusDto(
    bool CanStart,
    string? BlockedReason,
    bool ManuallyPaused,
    string ManualPauseMode,
    bool RunningEncodesSuspended,
    int SuspendedEncodeCount,
    int PauseFailedEncodeCount,
    int RunningJobs,
    int MaxConcurrentJobs,
    long MinFreeDiskBytes,
    int CpuThreadLimit,
    string EncoderMode,
    bool HardwareAccelerated,
    long? FreeDiskBytes,
    string WorkRoot,
    string? WaitingReason,
    IReadOnlyList<WorkloadLaneStatus>? WorkloadLanes = null,
    IReadOnlyList<PlaybackHoldDto>? PlaybackHolds = null)
{
    public static QueueStatusDto From(QueueDispatchStatus status) => new(
        status.CanStart,
        status.BlockedReason,
        status.ManuallyPaused,
        status.ManualPauseMode,
        status.RunningEncodesSuspended,
        status.SuspendedEncodeCount,
        status.PauseFailedEncodeCount,
        status.RunningJobs,
        status.MaxConcurrentJobs,
        status.MinFreeDiskBytes,
        status.CpuThreadLimit,
        status.EncoderMode.ToString(),
        status.HardwareAccelerated,
        status.FreeDiskBytes,
        status.WorkRoot,
        status.WaitingReason,
        status.WorkloadLanes,
        status.PlaybackHolds ?? []);
}

internal sealed record JellyfinConnectRequest(string? BaseUrl);

internal sealed record JellyfinPollRequest(string? BaseUrl, string? Secret);

internal sealed record PlexServersRequest(string? Token);

internal sealed record ConnectionTestRequest(string? Type, string? BaseUrl, string? Token, int? Id);

internal sealed record DirectoryEntry(string Name, string Path);

internal sealed record BrowseResponse(string Path, string? Parent, IReadOnlyList<DirectoryEntry> Directories);

internal sealed record SaveLibraryRequest(
    string? Name,
    string? Path,
    string? MediaType,
    string? RuleProfile,
    bool? Enabled,
    int? Priority,
    long? MinFileSizeBytes,
    int? MaxHeight,
    int? VideoDownscaleHeight,
    int? MaxFrameRate,
    bool? CropBlackBars,
    long? ReencodeSameCodecAboveBytes,
    bool? SkipEfficientSources,
    string? TargetVideoCodec,
    string? TargetContainer,
    string? HdrHandling,
    bool? OptimiseDolbyVision,
    string? ExcludePaths,
    bool? ExcludeHardLinkedFiles,
    string? SkipSourceCodecs,
    string? ContentTune,
    int? MaxBitrateKbps,
    int? MinBitrateKbps,
    bool? StrongerAdaptiveQuantisation,
    int? QualityCrf,
    string? EncoderPreset,
    string? AudioTargetCodec,
    int? AudioBitrateKbps,
    string? VideoAudioCodec,
    int? VideoAudioBitrateKbps,
    bool? DownmixToStereo,
    string? KeepAudioLanguages,
    string? KeepSubtitleLanguages,
    bool? ReencodeLossyAudio,
    string? TargetImageFormat,
    int? ImageQuality,
    bool? ReencodeLossyImages,
    string? ImageDownscaleMode,
    int? ImageDownscaleValue,
    bool? MoveOnComplete,
    string? TargetFolder,
    bool? MoveOverwrite,
    double? MinVmafHarmonicMean,
    double? MinVmafMin,
    bool? VmafQualityGateEnabled,
    double? MinVmafCatastrophicMin,
    bool? ClipVmafEnabled,
    int? VmafFrameSubsample,
    bool? AutoEnqueueEnabled,
    string? AutoEnqueueWindowStart,
    string? AutoEnqueueWindowEnd,
    bool? AutoReplace,
    string? VideoQualityStrategy = null,
    string? WorkPlacement = null,
    double? DurationTolerancePercent = null,
    bool? RequireAudioRetained = null,
    bool? RequireSubtitlesRetained = null,
    bool? RequireSizeReduction = null,
    double? MinimumSizeSavingPercent = null,
    double? MaximumSizeSavingPercent = null,
    bool? AudioLoudnessGateEnabled = null,
    double? MaxLoudnessDriftLufs = null,
    bool? AudioClippingGateEnabled = null,
    double? MaxTruePeakDbtp = null,
    bool? ImageQualityGateEnabled = null,
    double? MinimumImageSsim = null,
    bool? ImageMetadataGateEnabled = null,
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
    bool? NormalizeOpusChannelLayout = null,
    bool? AdaptiveSoundtrackQuality = null,
    bool? TrimAudioSilence = null,
    double? AudioSilenceThresholdDb = null,
    double? AudioSilenceMinimumSeconds = null,
    bool? TrimSilenceWithoutConverting = null,
    bool? SuperResolutionEnabled = null,
    string? SuperResolutionQualityCheck = null,
    string? SuperResolutionEngine = null,
    string? SuperResolutionModel = null,
    int? SuperResolutionScale = null,
    bool? DeinterlaceVideo = null,
    string? NoiseReduction = null,
    // Null sets no minimum, so a client that leaves these out saves a library without one.
    double? MinimumTrackRemovalSavingPercent = null,
    long? MinimumTrackRemovalSavingBytes = null,
    // Null keeps the encoder's own keyframe interval, so a client that leaves it out saves none.
    int? KeyframeIntervalSeconds = null);

internal sealed record ExcludeRequest(int MediaFileId, string? Reason);

internal sealed record ExclusionDto(
    int Id,
    string Path,
    int? LibraryId,
    string? RelativePath,
    string? Reason,
    string Source,
    DateTimeOffset CreatedAt);

internal sealed record LibraryDto(
    int Id,
    string Name,
    string Path,
    string MediaType,
    string RuleProfile,
    bool Enabled,
    int Priority,
    long? MinFileSizeBytes,
    int? MaxHeight,
    int? VideoDownscaleHeight,
    int? MaxFrameRate,
    bool CropBlackBars,
    long? ReencodeSameCodecAboveBytes,
    bool SkipEfficientSources,
    string? TargetVideoCodec,
    string? TargetContainer,
    string? HdrHandling,
    bool OptimiseDolbyVision,
    string? ExcludePaths,
    bool ExcludeHardLinkedFiles,
    string? SkipSourceCodecs,
    string? ContentTune,
    int? MaxBitrateKbps,
    int? MinBitrateKbps,
    bool StrongerAdaptiveQuantisation,
    int? QualityCrf,
    string? EncoderPreset,
    string? AudioTargetCodec,
    int? AudioBitrateKbps,
    string? VideoAudioCodec,
    int? VideoAudioBitrateKbps,
    bool DownmixToStereo,
    string? KeepAudioLanguages,
    string? KeepSubtitleLanguages,
    bool ReencodeLossyAudio,
    string? TargetImageFormat,
    int? ImageQuality,
    bool ReencodeLossyImages,
    string ImageDownscaleMode,
    int ImageDownscaleValue,
    bool MoveOnComplete,
    string? TargetFolder,
    bool MoveOverwrite,
    double? MinVmafHarmonicMean,
    double? MinVmafMin,
    bool? VmafQualityGateEnabled,
    double? MinVmafCatastrophicMin,
    bool? ClipVmafEnabled,
    int? VmafFrameSubsample,
    double DurationTolerancePercent,
    bool RequireAudioRetained,
    bool RequireSubtitlesRetained,
    bool RequireSizeReduction,
    double? MinimumSizeSavingPercent,
    double? MaximumSizeSavingPercent,
    bool AudioLoudnessGateEnabled,
    double MaxLoudnessDriftLufs,
    bool AudioClippingGateEnabled,
    double MaxTruePeakDbtp,
    bool ImageQualityGateEnabled,
    double MinimumImageSsim,
    bool ImageMetadataGateEnabled,
    bool AudioQualityReportingEnabled,
    bool AudioQualityGateEnabled,
    double? MaximumAudioQualityDistance,
    bool SoundtrackQualityReportingEnabled,
    bool SoundtrackQualityGateEnabled,
    double? MaximumSoundtrackQualityDistance,
    string VideoQualityStrategy,
    string WorkPlacement,
    bool AutoEnqueueEnabled,
    string AutoEnqueueWindowStart,
    string AutoEnqueueWindowEnd,
    DateTimeOffset? LastAutoEnqueueAt,
    bool AutoReplace,
    int FileCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool ImagePerceptualReportingEnabled,
    bool ImagePerceptualGateEnabled,
    double? MinimumImagePerceptualScore,
    bool AdaptiveAudioQuality,
    bool AdaptiveImageQuality,
    bool NormalizeOpusChannelLayout,
    bool AdaptiveSoundtrackQuality,
    bool SuperResolutionEnabled,
    string SuperResolutionQualityCheck,
    string? SuperResolutionEngine,
    string? SuperResolutionModel,
    int? SuperResolutionScale,
    bool DeinterlaceVideo,
    string NoiseReduction,
    bool TrimAudioSilence,
    double AudioSilenceThresholdDb,
    double AudioSilenceMinimumSeconds,
    bool TrimSilenceWithoutConverting,
    double? MinimumTrackRemovalSavingPercent,
    long? MinimumTrackRemovalSavingBytes,
    int? KeyframeIntervalSeconds)
{
    public static LibraryDto From(Library library, int fileCount) => new(
        library.Id,
        library.Name,
        library.Path,
        library.MediaType.ToString(),
        library.RuleProfile.ToString(),
        library.Enabled,
        library.Priority,
        library.MinFileSizeBytes,
        library.MaxHeight,
        library.VideoDownscaleHeight,
        library.MaxFrameRate,
        library.CropBlackBars,
        library.ReencodeSameCodecAboveBytes,
        library.SkipEfficientSources,
        library.TargetVideoCodec,
        library.TargetContainer,
        library.HdrHandling?.ToString(),
        library.OptimiseDolbyVision,
        library.ExcludePaths,
        library.ExcludeHardLinkedFiles,
        library.SkipSourceCodecs,
        library.ContentTune.ToString(),
        library.MaxBitrateKbps,
        library.MinBitrateKbps,
        library.StrongerAdaptiveQuantisation,
        library.QualityCrf,
        NormaliseEncoderPreset(library.EncoderPreset),
        library.AudioTargetCodec,
        library.AudioBitrateKbps,
        library.VideoAudioCodec,
        library.VideoAudioBitrateKbps,
        library.DownmixToStereo,
        library.KeepAudioLanguages,
        library.KeepSubtitleLanguages,
        library.ReencodeLossyAudio,
        library.TargetImageFormat,
        library.ImageQuality,
        library.ReencodeLossyImages,
        library.ImageDownscaleMode.ToString(),
        library.ImageDownscaleValue,
        library.MoveOnComplete,
        library.TargetFolder,
        library.MoveOverwrite,
        library.MinVmafHarmonicMean,
        library.MinVmafMin,
        library.VmafQualityGateEnabled,
        library.MinVmafCatastrophicMin,
        library.ClipVmafEnabled,
        library.VmafFrameSubsample,
        library.DurationTolerancePercent,
        library.RequireAudioRetained,
        library.RequireSubtitlesRetained,
        library.RequireSizeReduction,
        library.MinimumSizeSavingPercent,
        library.MaximumSizeSavingPercent,
        library.AudioLoudnessGateEnabled,
        library.MaxLoudnessDriftLufs,
        library.AudioClippingGateEnabled,
        library.MaxTruePeakDbtp,
        library.ImageQualityGateEnabled,
        library.MinimumImageSsim,
        library.ImageMetadataGateEnabled,
        library.AudioQualityReportingEnabled,
        library.AudioQualityGateEnabled,
        library.MaximumAudioQualityDistance,
        library.SoundtrackQualityReportingEnabled,
        library.SoundtrackQualityGateEnabled,
        library.MaximumSoundtrackQualityDistance,
        library.VideoQualityStrategy.ToString(),
        library.WorkPlacement.ToString(),
        library.AutoEnqueueEnabled,
        library.AutoEnqueueWindowStart.ToString("HH:mm", CultureInfo.InvariantCulture),
        library.AutoEnqueueWindowEnd.ToString("HH:mm", CultureInfo.InvariantCulture),
        library.LastAutoEnqueueAt,
        library.AutoReplace,
        fileCount,
        library.CreatedAt,
        library.UpdatedAt,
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
}

// Exposed so the test host (WebApplicationFactory) and EF tooling can locate the entry assembly.
public partial class Program;
