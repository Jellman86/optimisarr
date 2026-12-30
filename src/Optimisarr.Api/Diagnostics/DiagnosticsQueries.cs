using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;
using Optimisarr.Data;

namespace Optimisarr.Api.Diagnostics;

internal static class DiagnosticsQueries
{
    private const int RecentLogCount = 3;

    /// <summary>
    /// Probes the three required server directories (config, work, quarantine) shared by both
    /// public /api/ready and admin-protected /api/diagnostics.
    /// </summary>
    public static IReadOnlyList<DiagnosticsReadinessPath> ProbeReadinessPaths(
        string configDirectory,
        IHostEnvironment environment) =>
        [
            ProbePath("config", configDirectory),
            ProbePath("work", WorkPaths.Resolve(environment)),
            ProbePath("quarantine", TrashPaths.Resolve(environment)),
        ];

    private static DiagnosticsReadinessPath ProbePath(string role, string path)
    {
        var exists = Directory.Exists(path);
        var writable = exists && PathAccessProbe.CanWrite(path);
        return new DiagnosticsReadinessPath(role, path, exists, writable);
    }

    /// <summary>
    /// Assembles the admin diagnostics bundle from read-only, non-secret sources: environment,
    /// structured readiness checks, settings, lifetime stats, per-library summaries, redacted
    /// integration summaries, and the failure summary. Handles database failures gracefully so
    /// operators still receive readiness, path, and tool details when SQLite has a problem.
    /// </summary>
    public static async Task<DiagnosticsBundle> BuildAsync(
        OptimisarrDbContext db,
        SettingsStore settings,
        LifetimeStatsStore lifetimeStats,
        IReadOnlyList<ToolCheckResult> toolChecks,
        HardwareCapabilityResult hardwareCapability,
        DiagnosticsEnvironment environment,
        string? version,
        CancellationToken cancellationToken,
        JobLogStore? logStore = null,
        IReadOnlyList<DiagnosticsReadinessPath>? readinessPaths = null)
    {
        var paths = readinessPaths
            ?? [new DiagnosticsReadinessPath("config", environment.ConfigPath, Directory.Exists(environment.ConfigPath), environment.ConfigWritable)];

        var databaseAvailable = false;
        string? databaseError = null;
        try
        {
            databaseAvailable = await db.Database.CanConnectAsync(cancellationToken);
            if (!databaseAvailable)
            {
                databaseError = "Database connection check returned false.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            databaseError = $"{exception.GetType().Name}: {exception.Message}";
        }

        SettingsDto? settingsDto = null;
        StatsDto? stats = null;
        var libraries = new List<DiagnosticsLibrary>();
        var integrations = new DiagnosticsIntegrations([], [], []);
        IReadOnlyList<FailureGroupDto> failures = [];
        var recentLogs = new List<DiagnosticsLog>(RecentLogCount);

        if (databaseAvailable)
        {
            try
            {
                var queue = await settings.GetQueueSettingsAsync(cancellationToken);
                settingsDto = SettingsDto.From(queue, settings.RemoteWorkersAvailable);
                var lifetime = await lifetimeStats.GetAsync(cancellationToken);
                stats = await StatsQueries.GetAsync(db, lifetime, cancellationToken);

                var fileCounts = (await db.MediaFiles
                        .AsNoTracking()
                        .Where(file => file.LibraryId != null)
                        .GroupBy(file => file.LibraryId!.Value)
                        .Select(group => new { LibraryId = group.Key, Count = group.Count() })
                        .ToListAsync(cancellationToken))
                    .ToDictionary(row => row.LibraryId, row => row.Count);

                libraries = (await db.Libraries
                        .AsNoTracking()
                        .OrderBy(library => library.Name)
                        .Select(library => new { library.Id, library.Name, library.MediaType, library.RuleProfile, library.Enabled })
                        .ToListAsync(cancellationToken))
                    .Select(library => new DiagnosticsLibrary(
                        library.Id,
                        library.Name,
                        library.MediaType.ToString(),
                        library.RuleProfile.ToString(),
                        library.Enabled,
                        fileCounts.GetValueOrDefault(library.Id)))
                    .ToList();

                var watchers = await db.ActivityWatchers.AsNoTracking().OrderBy(w => w.Name).ToListAsync(cancellationToken);
                var targets = await db.NotificationTargets.AsNoTracking().OrderBy(t => t.Name).ToListAsync(cancellationToken);
                var connections = await db.ArrConnections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(cancellationToken);
                integrations = DiagnosticsRedaction.Summarise(watchers, targets, connections);

                failures = await JobQueries.SummariseFailuresAsync(db, cancellationToken);

                // A few most-recent failed job logs. New jobs read from their job log file (already filtered
                // for secrets); older jobs that predate job logs fall back to their legacy ProcessLog.
                var recentFailed = (await db.Jobs
                        .AsNoTracking()
                        .Where(job => job.Status == JobStatus.Failed)
                        .Select(job => new
                        {
                            job.Id,
                            RelativePath = job.MediaFile != null ? job.MediaFile.RelativePath : null,
                            job.EnqueuedAt,
                            job.ProcessLog,
                            job.FinishedAt
                        })
                        .ToListAsync(cancellationToken))
                    .OrderByDescending(job => job.FinishedAt)
                    .ToList();

                if (logStore is not null && recentFailed.Count > 0)
                {
                    await logStore.FlushAsync(TimeSpan.FromSeconds(2));
                }

                foreach (var job in recentFailed)
                {
                    if (recentLogs.Count >= RecentLogCount) break;
                    string? text = null;
                    if (logStore?.FindJobFile(job.Id, job.EnqueuedAt) is { } file)
                    {
                        var page = LogReader.Read([file], new LogQuery(Limit: 200));
                        if (page.Entries.Count > 0)
                        {
                            text = JobLogFormat.ToText(page.Entries);
                        }
                    }
                    text ??= string.IsNullOrWhiteSpace(job.ProcessLog) ? null : job.ProcessLog;
                    if (text is not null)
                    {
                        recentLogs.Add(new DiagnosticsLog(job.Id, job.RelativePath, text));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                databaseAvailable = false;
                databaseError = $"{exception.GetType().Name}: {exception.Message}";
                settingsDto = null;
                stats = null;
                libraries = [];
                integrations = new DiagnosticsIntegrations([], [], []);
                failures = [];
                recentLogs = [];
            }
        }

        var missingRequiredTools = RequiredTools.Missing(toolChecks);
        var readinessFailures = new List<string>();
        if (!databaseAvailable)
        {
            readinessFailures.Add(string.IsNullOrWhiteSpace(databaseError)
                ? "database is unavailable"
                : $"database is unavailable: {databaseError}");
        }

        foreach (var path in paths)
        {
            if (!path.Exists || !path.Writable)
            {
                readinessFailures.Add($"required {path.Role} path is not writable: {path.Path}");
            }
        }

        if (missingRequiredTools.Count > 0)
        {
            readinessFailures.Add($"required tools unavailable: {string.Join(", ", missingRequiredTools)}");
        }

        var readiness = new DiagnosticsReadiness(
            readinessFailures.Count == 0,
            databaseAvailable,
            databaseError,
            paths,
            missingRequiredTools,
            readinessFailures);

        return new DiagnosticsBundle(
            "optimisarr",
            version,
            DateTimeOffset.UtcNow,
            environment,
            readiness,
            settingsDto,
            stats,
            toolChecks,
            hardwareCapability,
            libraries,
            integrations,
            failures,
            recentLogs);
    }
}
