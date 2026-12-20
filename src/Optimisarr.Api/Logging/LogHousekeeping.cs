using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Api.Logging;

/// <summary>Looks after the log folder: retries a missing one, finishes a move, and removes logs that have had their time.</summary>
public sealed class LogHousekeeping(LoggingSettings settings, LogSecrets secrets, JobLogStore store, LogPaths paths,
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<LogHousekeeping>? logger = null)
{
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>When this server first kept job logs. Earlier jobs never had one.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>Loads everything the writer needs, then lets it start.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await settings.ReloadAsync(cancellationToken);
        WarnAboutInvalidVariables(settings.Current);
        await secrets.ReloadAsync(cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
            StartedAt = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetOrSetLoggingStartedAtAsync(clock.GetUtcNow(), cancellationToken);
        await RememberFolderAsync(cancellationToken);
        store.Start();
    }

    /// <summary>Applies saved settings straight away, including a new folder.</summary>
    public async Task ApplySettingsAsync(CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            await settings.ReloadAsync(cancellationToken);
            await RememberFolderAsync(cancellationToken);
            await store.RecheckFolderAsync(cancellationToken);
        }
        finally { _one.Release(); }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            await settings.ReloadAsync(cancellationToken);
            await secrets.ReloadAsync(cancellationToken);
            await store.RecheckFolderAsync(cancellationToken);
            var status = store.Status();

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var activeForMove = await db.Jobs.AsNoTracking()
                .Where(job => job.Status != JobStatus.Completed && job.Status != JobStatus.Failed && job.Status != JobStatus.Cancelled)
                .Select(job => job.Id).ToHashSetAsync(cancellationToken);

            var remaining = await store.MoveFromAsync(store.OtherFolders.Append(paths.DefaultFolder), activeForMove, cancellationToken);
            await SetFoldersAsync(remaining, cancellationToken);

            // Clean up any .part files left behind by an interrupted move or merge.
            LogFiles.CleanPartFiles(status.Folder);
            foreach (var folder in remaining) LogFiles.CleanPartFiles(folder);

            // Listed AFTER moves finish and BEFORE jobs are re-read, so a job retried during a long
            // move is never mistaken for finished and a just-queued job is never mistaken for deleted.
            var files = LogFiles.JobLogs(status.Folder);
            var jobs = await db.Jobs.AsNoTracking().Select(job => new { job.Id, job.Status }).ToListAsync(cancellationToken);
            var active = jobs.Where(job => job.Status is not (JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled))
                .Select(job => job.Id).ToHashSet();

            var options = settings.Current;
            var now = clock.GetUtcNow();
            var olderThan = options.KeepDaysLimit is { } days ? now.AddDays(-days) : (DateTimeOffset?)null;
            var existingWorkerIds = (await db.Workers.AsNoTracking().Select(worker => worker.Id).ToListAsync(cancellationToken)).ToHashSet();
            await store.TrimServerLogsAsync(olderThan, cancellationToken);
            await store.TrimWorkerLogsAsync(olderThan, existingWorkerIds, cancellationToken);
            var serverBytes = LogFiles.ServerLogs(status.Folder).Sum(file => file.Exists ? file.Length : 0)
                + LogFiles.AllWorkerLogs(status.Folder).Sum(item => item.File.Exists ? item.File.Length : 0);
            var expired = LogRetention.SelectExpired(files, active, jobs.Select(job => job.Id).ToHashSet(),
                now, options.KeepDaysLimit, options.MaxBytes, serverBytes);
            await store.DeleteAsync(expired, cancellationToken);
        }
        finally { _one.Release(); }
    }

    private void WarnAboutInvalidVariables(LoggingOptions options)
    {
        if (logger is null) return;
        if (options.Level.VariableInvalid)
            logger.LogWarning("Environment variable {Variable} has an invalid value and was ignored; using {Value}. Valid values are Normal or Verbose.",
                options.Level.Variable, options.Level.Value);
        if (options.Folder.VariableInvalid)
            logger.LogWarning("Environment variable {Variable} has an invalid or disallowed folder path and was ignored; using {Value}.",
                options.Folder.Variable, options.Folder.Value);
        if (options.KeepDays.VariableInvalid)
            logger.LogWarning("Environment variable {Variable} has an invalid value and was ignored; using {Value} days.",
                options.KeepDays.Variable, options.KeepDays.Value);
        if (options.MaxMegabytes.VariableInvalid)
            logger.LogWarning("Environment variable {Variable} has an invalid value and was ignored; using {Value} MB.",
                options.MaxMegabytes.Variable, options.MaxMegabytes.Value);
    }

    private async Task RememberFolderAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var saved = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        var used = await saved.GetLogFoldersUsedAsync(cancellationToken);
        var current = settings.Current.Folder.Value;
        store.OtherFolders = used.Where(folder => folder != current && Path.IsPathFullyQualified(folder)).Distinct().ToList();
        if (!used.Contains(current)) await saved.SetLogFoldersUsedAsync([.. used, current], cancellationToken);
    }

    private async Task SetFoldersAsync(IReadOnlyList<string> remaining, CancellationToken cancellationToken)
    {
        var current = settings.Current.Folder.Value;
        var others = remaining.Where(folder => folder != current).ToList();
        if (others.SequenceEqual(store.OtherFolders)) return;
        store.OtherFolders = others;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SettingsStore>().SetLogFoldersUsedAsync([.. others, current], cancellationToken);
    }
}

public sealed class LogHousekeepingWorker(LogHousekeeping housekeeping, JobLogStore store, TimeProvider clock, ILogger<LogHousekeepingWorker> logger) : BackgroundService
{
    private const int MinutesBetweenTidies = 60;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        var minutes = 0;
        do
        {
            // A missing folder, such as a share that has not mounted yet, is tried again every minute.
            if (minutes++ % MinutesBetweenTidies != 0 && !store.UsingFallback) continue;
            try { await housekeeping.RunAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "Tidying the job logs failed; it will be tried again"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
