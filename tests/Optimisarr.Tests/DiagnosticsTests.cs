using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Library;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;
using Optimisarr.Data;
using Optimisarr.Tests.Logging;

namespace Optimisarr.Tests;

public sealed class DiagnosticsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;

    public DiagnosticsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(_connection).Options;
        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();
    }

    [Fact]
    public void Redaction_keeps_names_types_and_flags_but_omits_secrets()
    {
        var watcher = new ActivityWatcher
        {
            Name = "Living room Plex", Type = ActivityWatcherType.Plex, BaseUrl = "http://plex.local:32400",
            ApiToken = "PLEX-SECRET-TOKEN", Enabled = true, RefreshOnReplace = true
        };
        var target = new NotificationTarget
        {
            Name = "Alerts", Type = NotificationType.Discord,
            Url = "https://discord.com/api/webhooks/123/WEBHOOK-SECRET", Token = "TARGET-SECRET",
            Enabled = true, NotifyOnReplacement = false, NotifyOnFailure = true
        };
        var arr = new ArrConnection
        {
            Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr.local:8989",
            ApiKey = "SONARR-API-KEY", Enabled = true
        };

        var summary = DiagnosticsRedaction.Summarise([watcher], [target], [arr]);

        // Safe fields survive.
        Assert.Equal("Living room Plex", summary.ActivityWatchers[0].Name);
        Assert.True(summary.ActivityWatchers[0].RefreshOnReplace);
        Assert.Equal("Discord", summary.NotificationTargets[0].Type);
        Assert.True(summary.NotificationTargets[0].NotifyOnFailure);
        Assert.Equal("Sonarr", summary.ArrConnections[0].Name);

        // No secret (token, api key, webhook URL, or base URL) appears anywhere in the serialized form.
        var json = JsonSerializer.Serialize(summary);
        foreach (var secret in new[]
                 {
                     "PLEX-SECRET-TOKEN", "WEBHOOK-SECRET", "TARGET-SECRET", "SONARR-API-KEY",
                     "discord.com", "plex.local", "sonarr.local"
                 })
        {
            Assert.DoesNotContain(secret, json);
        }
    }

    [Fact]
    public async Task BuildAsync_assembles_a_secret_free_bundle_with_libraries_and_failures()
    {
        await using (var db = new OptimisarrDbContext(_options))
        {
            var library = new Library { Name = "Films", Path = "/data/films" };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();

            var fileA = new MediaFile { LibraryId = library.Id, Path = "/data/films/a.mkv", RelativePath = "a.mkv", SizeBytes = 1, Status = MediaFileStatus.Probed };
            db.MediaFiles.Add(fileA);
            db.MediaFiles.Add(new MediaFile { LibraryId = library.Id, Path = "/data/films/b.mkv", RelativePath = "b.mkv", SizeBytes = 1, Status = MediaFileStatus.Probed });
            await db.SaveChangesAsync();

            db.Jobs.Add(new Job { MediaFileId = fileA.Id, LibraryId = library.Id, Status = JobStatus.Failed, ErrorMessage = "Verification failed: Size saving", FinishedAt = DateTimeOffset.UtcNow });
            db.Jobs.Add(new Job { MediaFileId = fileA.Id, LibraryId = library.Id, Status = JobStatus.Failed, ErrorMessage = "Conversion failed!", ProcessLog = "[mp4 @ 0x1] Could not find tag for codec none\nConversion failed!", FinishedAt = DateTimeOffset.UtcNow });
            db.ArrConnections.Add(new ArrConnection { Name = "Sonarr", Type = ArrConnectionType.Sonarr, BaseUrl = "http://sonarr.local", ApiKey = "TOP-SECRET-KEY", Enabled = true });
            await db.SaveChangesAsync();
        }

        await using var readDb = new OptimisarrDbContext(_options);
        var environment = new DiagnosticsEnvironment("TestOS", ".NET", "/config", true);
        var hardware = new HardwareCapabilityResult([], [], NvidiaRuntimeAvailable: false, DriDeviceAvailable: false, Error: null);
        var bundle = await DiagnosticsQueries.BuildAsync(
            readDb, new SettingsStore(readDb), new LifetimeStatsStore(readDb),
            toolChecks: [], hardware, environment, "1.2.3.4", CancellationToken.None);

        Assert.Equal("1.2.3.4", bundle.Version);
        var film = Assert.Single(bundle.Libraries);
        Assert.Equal("Films", film.Name);
        Assert.Equal(2, film.FileCount);
        Assert.Equal("Sonarr", Assert.Single(bundle.Integrations.ArrConnections).Name);
        Assert.Contains(bundle.Failures, group => group.Category == "SizeSaving");
        Assert.Empty(bundle.Tools);                                   // the stub passed in
        // Only the failed job that captured a log appears, with its ffmpeg stderr.
        var log = Assert.Single(bundle.RecentLogs);
        Assert.Contains("Could not find tag", log.Log);

        // The whole bundle, serialized, must never carry the Arr API key.
        Assert.DoesNotContain("TOP-SECRET-KEY", JsonSerializer.Serialize(bundle));
    }

    [Fact]
    public async Task BuildAsync_reads_recent_failed_logs_from_job_log_store_and_falls_back_to_legacy_process_log()
    {
        await using var host = await LogTestHost.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        int newJobId;
        int legacyJobId;
        await using (var db = new OptimisarrDbContext(_options))
        {
            var library = new Library { Name = "TV", Path = "/data/tv" };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            var file = new MediaFile { LibraryId = library.Id, Path = "/data/tv/ep1.mkv", RelativePath = "ep1.mkv", SizeBytes = 1, Status = MediaFileStatus.Probed };
            db.MediaFiles.Add(file);
            await db.SaveChangesAsync();

            var newJob = new Job { MediaFileId = file.Id, LibraryId = library.Id, Status = JobStatus.Failed, ErrorMessage = "Encode failed", EnqueuedAt = now.AddMinutes(-5), FinishedAt = now };
            var legacyJob = new Job { MediaFileId = file.Id, LibraryId = library.Id, Status = JobStatus.Failed, ErrorMessage = "Old failure", ProcessLog = "legacy stderr output", EnqueuedAt = now.AddMinutes(-10), FinishedAt = now.AddMinutes(-1) };
            db.Jobs.AddRange(newJob, legacyJob);
            await db.SaveChangesAsync();
            newJobId = newJob.Id;
            legacyJobId = legacyJob.Id;
        }

        host.Store.Begin(newJobId, now.AddMinutes(-5), isNew: true);
        host.Store.Append(newJobId, new(now, 1, JobLogEntry.ServerSource, JobLogLevel.Error, JobLogKind.Step, "job.failed", "ffmpeg failed with exit code 1"));

        await using var readDb = new OptimisarrDbContext(_options);
        var environment = new DiagnosticsEnvironment("TestOS", ".NET", "/config", true);
        var hardware = new HardwareCapabilityResult([], [], NvidiaRuntimeAvailable: false, DriDeviceAvailable: false, Error: null);
        var bundle = await DiagnosticsQueries.BuildAsync(
            readDb, new SettingsStore(readDb), new LifetimeStatsStore(readDb),
            toolChecks: [], hardware, environment, "1.2.3.4", CancellationToken.None, host.Store);

        Assert.Equal(2, bundle.RecentLogs.Count);
        Assert.Equal(newJobId, bundle.RecentLogs[0].JobId);
        Assert.Contains("ffmpeg failed with exit code 1", bundle.RecentLogs[0].Log);
        Assert.Equal(legacyJobId, bundle.RecentLogs[1].JobId);
        Assert.Equal("legacy stderr output", bundle.RecentLogs[1].Log);
    }

    [Fact]
    public async Task BuildAsync_reports_structured_readiness_and_survives_database_errors()
    {
        await using var emptyConnection = new SqliteConnection("DataSource=:memory:");
        await emptyConnection.OpenAsync();
        var emptyOptions = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(emptyConnection).Options;
        await using var brokenDb = new OptimisarrDbContext(emptyOptions);

        var environment = new DiagnosticsEnvironment("TestOS", ".NET", "/config", true);
        var hardware = new HardwareCapabilityResult([], [], NvidiaRuntimeAvailable: false, DriDeviceAvailable: false, Error: null);
        IReadOnlyList<ToolCheckResult> tools =
        [
            new ToolCheckResult("FFmpeg", "ffmpeg", Available: false, Required: true, Version: null, Error: "not found"),
            new ToolCheckResult("ffprobe", "ffprobe", Available: true, Required: true, Version: "7.1", Error: null),
        ];
        IReadOnlyList<DiagnosticsReadinessPath> paths =
        [
            new DiagnosticsReadinessPath("config", "/config", Exists: true, Writable: true),
            new DiagnosticsReadinessPath("work", "/work", Exists: true, Writable: true),
            new DiagnosticsReadinessPath("quarantine", "/missing/trash", Exists: false, Writable: false),
        ];

        var bundle = await DiagnosticsQueries.BuildAsync(
            brokenDb, new SettingsStore(brokenDb), new LifetimeStatsStore(brokenDb),
            tools, hardware, environment, "1.2.3.4", CancellationToken.None,
            readinessPaths: paths);

        Assert.False(bundle.Readiness.Ready);
        Assert.False(bundle.Readiness.DatabaseAvailable);
        Assert.False(string.IsNullOrWhiteSpace(bundle.Readiness.DatabaseError));
        Assert.Equal(3, bundle.Readiness.Paths.Count);
        Assert.Equal(["FFmpeg"], bundle.Readiness.MissingRequiredTools);
        Assert.Contains(bundle.Readiness.Failures, f => f.Contains("database is unavailable", StringComparison.Ordinal));
        Assert.Contains(bundle.Readiness.Failures, f => f.Contains("/missing/trash", StringComparison.Ordinal));
        Assert.Contains(bundle.Readiness.Failures, f => f.Contains("FFmpeg", StringComparison.Ordinal));
        Assert.Null(bundle.Settings);
        Assert.Null(bundle.Stats);
        Assert.Empty(bundle.Libraries);
        Assert.Empty(bundle.Failures);
        Assert.Empty(bundle.RecentLogs);
    }

    public void Dispose() => _connection.Dispose();
}
