using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

/// <param name="Source">Default, Saved or Environment. Environment means it can only be changed there.</param>
/// <param name="VariableInvalid">The variable is set to something unusable and is being ignored.</param>
internal sealed record LogSettingDto<T>(T Value, string Source, string Variable, bool VariableInvalid)
{
    public static LogSettingDto<T> From(LogSetting<T> setting) => new(setting.Value, setting.Source.ToString(), setting.Variable, setting.VariableInvalid);
}

internal sealed record LogStorageDto(string Folder, bool UsingFallback, bool Unavailable, long UsedBytes);

internal sealed record LoggingSettingsDto(LogSettingDto<string> Level, LogSettingDto<string> Folder, LogSettingDto<int> KeepDays,
    LogSettingDto<int> MaxMegabytes, string DefaultFolder, LogStorageDto Storage)
{
    public static LoggingSettingsDto From(LoggingOptions options, LogPaths paths, LogStorageStatus storage) => new(
        new(options.Level.Value.ToString(), options.Level.Source.ToString(), options.Level.Variable, options.Level.VariableInvalid),
        LogSettingDto<string>.From(options.Folder), LogSettingDto<int>.From(options.KeepDays), LogSettingDto<int>.From(options.MaxMegabytes),
        paths.DefaultFolder, new(storage.Folder, storage.UsingFallback, storage.Unavailable, storage.UsedBytes));
}

/// <summary>Only the settings given are changed. An empty folder means the default one.</summary>
internal sealed record LoggingSettingsUpdate(string? Level = null, string? Folder = null, int? KeepDays = null, int? MaxMegabytes = null);

internal sealed record LogEntryDto(DateTimeOffset Time, int Attempt, string Source, string Level, string Kind, string Code, string Text,
    IReadOnlyDictionary<string, string>? Values)
{
    public static LogEntryDto From(JobLogEntry entry) =>
        new(entry.Time, entry.Attempt, entry.Source, entry.Level.ToString(), entry.Kind.ToString(), entry.Code, entry.Text, entry.Values);
}

/// <param name="State">Available, Empty, Earlier (kept from before job logs), BeforeLogs, Removed or Unavailable.</param>
/// <param name="EarlierText">What was kept for a job that finished before job logs existed.</param>
/// <param name="Start">Pass as <c>before</c> to load earlier lines.</param>
/// <param name="End">Pass as <c>after</c> to load new lines.</param>
/// <param name="Restarted">The position asked for no longer exists, so this is the end of the log afresh.</param>
/// <param name="Problems">Warnings and errors in the part that was read, whatever the filter.</param>
internal sealed record LogPageDto(string State, IReadOnlyList<LogEntryDto> Entries, string? Start, string? End, bool HasEarlier,
    bool Restarted, int Problems, int Attempts, string? EarlierText = null)
{
    public static LogPageDto From(LogPage page, string state, string? earlier = null) => new(state, page.Entries.Select(LogEntryDto.From).ToList(),
        page.Start, page.End, page.HasEarlier, page.Restarted, page.Problems, page.Attempts, earlier);
}

internal static class LoggingEndpoints
{
    private const int DefaultPage = 500;
    private const int LargestPage = 2000;
    private const int LongestSearch = 200;

    // Long enough for a line just logged to appear, short enough never to be noticed.
    private static readonly TimeSpan LatestLinesWait = TimeSpan.FromMilliseconds(500);

    public static void MapLoggingEndpoints(this WebApplication app)
    {
        app.MapGet("/api/settings/logging", (LoggingSettings settings, LogPaths paths, JobLogStore store) =>
            Results.Ok(LoggingSettingsDto.From(settings.Current, paths, store.Status())))
        .WithName("GetLoggingSettings")
        .Produces<LoggingSettingsDto>();

        app.MapPut("/api/settings/logging", async (LoggingSettingsUpdate request, LoggingSettings settings, LogPaths paths, JobLogStore store,
            LogHousekeeping housekeeping, ILogger<LoggingSettings> logger, CancellationToken cancellationToken) =>
        {
            var current = settings.Current;
            LogDetail? level = null;
            if (request.Level is not null)
            {
                level = LoggingOptions.ParseLevel(request.Level);
                if (level is null) return ApiErrors.BadRequest("settings.logging.levelInvalid", "The level must be Normal or Verbose.");
            }
            if (request.KeepDays is { } days && !LoggingOptions.ValidKeepDays(days))
                return ApiErrors.BadRequest("settings.logging.keepDaysInvalid",
                    $"Keep logs for 1 to {LoggingOptions.LongestKeepDays} days, or 0 to keep them until the job is deleted.", new { max = LoggingOptions.LongestKeepDays });
            if (request.MaxMegabytes is { } megabytes && !LoggingOptions.ValidMaxMegabytes(megabytes))
                return ApiErrors.BadRequest("settings.logging.maxMegabytesInvalid",
                    $"The size limit must be {LoggingOptions.SmallestMaxMegabytes} to {LoggingOptions.LargestMaxMegabytes} MB.",
                    new { min = LoggingOptions.SmallestMaxMegabytes, max = LoggingOptions.LargestMaxMegabytes });
            var folder = request.Folder is null ? null : request.Folder.Trim() is { Length: > 0 } typed ? typed : paths.DefaultFolder;

            var lockedFolder = folder is not null && folder != current.Folder.Value && current.Folder.Source == LogSettingSource.Environment
                ? current.Folder.Variable : null;
            var variable = Locked(current.Level, level) ?? Locked(current.KeepDays, request.KeepDays)
                ?? Locked(current.MaxMegabytes, request.MaxMegabytes) ?? lockedFolder;
            if (variable is not null)
                return ApiErrors.Conflict("settings.logging.setByEnvironment",
                    $"This is set by {variable}. Change it there and restart Optimisarr.", new { variable });

            if (folder is not null && folder != current.Folder.Value
                && await settings.CheckFolderAsync(folder, cancellationToken) is { } problem)
                return problem switch
                {
                    LogFolderProblem.NotAbsolute => ApiErrors.BadRequest("settings.logging.folderNotAbsolute", "Enter the full path of a folder."),
                    LogFolderProblem.OverlapsLibrary => ApiErrors.BadRequest("settings.logging.folderInLibrary",
                        "Choose a folder outside your libraries. Old logs are deleted automatically, so they are kept apart from media."),
                    LogFolderProblem.OverlapsWorkOrQuarantine => ApiErrors.BadRequest("settings.logging.folderInWork",
                        "Choose a folder outside the work and quarantine folders."),
                    _ => ApiErrors.BadRequest("settings.logging.folderNotWritable", "Optimisarr cannot write to that folder.")
                };

            // A value held by a variable is left as it was saved, so removing the variable brings it back.
            await settings.SaveAsync(new(
                current.Level.Source == LogSettingSource.Environment ? null : level,
                current.Folder.Source == LogSettingSource.Environment ? null : folder,
                current.KeepDays.Source == LogSettingSource.Environment ? null : request.KeepDays,
                current.MaxMegabytes.Source == LogSettingSource.Environment ? null : request.MaxMegabytes), cancellationToken);
            await housekeeping.ApplySettingsAsync(CancellationToken.None);
            // Moving and trimming logs can take a while on a slow disk, so nobody waits for it.
            _ = Task.Run(async () =>
            {
                try { await housekeeping.RunAsync(CancellationToken.None); }
                catch (Exception ex) { logger.LogWarning(ex, "Tidying the job logs failed; it will be tried again"); }
            }, CancellationToken.None);
            return Results.Ok(LoggingSettingsDto.From(settings.Current, paths, store.Status()));
        })
        .WithName("UpdateLoggingSettings")
        .Produces<LoggingSettingsDto>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        // Everything that matches, for copying and downloading. Plain text unless format=json, which is
        // the file's own form: one JSON object per line.
        app.MapGet("/api/jobs/{id:int}/log", async (int id, string? format, bool? problems, string? q, bool? hideNames,
            OptimisarrDbContext db, JobLogStore store, CancellationToken cancellationToken) =>
        {
            if (await FindAsync(db, store, id, hideNames == true, cancellationToken) is not { } log)
                return ApiErrors.NotFound("job.notFound", $"No job with id {id}.", new { id });
            if (log.File is null && log.Earlier is null) return ApiErrors.NotFound("job.noLog", "This job has no log.");
            return Download(log.File is null ? [] : [log.File], new(ProblemsOnly: problems == true, Search: Search(q), Hider: log.Hider),
                format, $"optimisarr-job-{id}", log.Earlier, attemptHeadings: true);
        })
        .WithName("JobLog")
        .Produces<string>(StatusCodes.Status200OK, "text/plain", "application/x-ndjson")
        .Produces<ApiError>(StatusCodes.Status404NotFound);

        app.MapGet("/api/jobs/{id:int}/log/entries", async (int id, string? after, string? before, int? limit, bool? problems, string? q, bool? hideNames,
            OptimisarrDbContext db, JobLogStore store, LogHousekeeping housekeeping, CancellationToken cancellationToken) =>
        {
            if (await FindAsync(db, store, id, hideNames == true, cancellationToken) is not { } log)
                return ApiErrors.NotFound("job.notFound", $"No job with id {id}.", new { id });
            if (log.File is not null)
                return Results.Ok(LogPageDto.From(LogReader.Read([log.File], Page(after, before, limit, problems, q, log.Hider)), "Available"));
            var state = log.Earlier is not null ? "Earlier"
                : store.Unavailable ? "Unavailable"
                : log.EnqueuedAt < housekeeping.StartedAt ? "BeforeLogs"
                : log.Finished ? "Removed" : "Empty";
            return Results.Ok(LogPageDto.From(LogPage.Empty, state, log.Earlier));
        })
        .WithName("JobLogEntries")
        .Produces<LogPageDto>()
        .Produces<ApiError>(StatusCodes.Status404NotFound);

        app.MapGet("/api/logs/server", async (string? format, bool? problems, string? q, JobLogStore store) =>
        {
            await store.FlushAsync(LatestLinesWait);
            return Download(store.ServerFiles(), new(ProblemsOnly: problems == true, Search: Search(q)), format, "optimisarr-server", null, attemptHeadings: false);
        })
        .WithName("ServerLog")
        .Produces<string>(StatusCodes.Status200OK, "text/plain", "application/x-ndjson");

        app.MapGet("/api/logs/server/entries", async (string? after, string? before, int? limit, bool? problems, string? q, JobLogStore store) =>
        {
            await store.FlushAsync(LatestLinesWait);
            var files = store.ServerFiles();
            return Results.Ok(LogPageDto.From(LogReader.Read(files, Page(after, before, limit, problems, q, null)),
                files.Count > 0 ? "Available" : store.Unavailable ? "Unavailable" : "Empty"));
        })
        .WithName("ServerLogEntries")
        .Produces<LogPageDto>();

        app.MapGet("/api/workers/{id:int}/log", async (int id, string? format, bool? problems, string? q,
            OptimisarrDbContext db, JobLogStore store, CancellationToken cancellationToken) =>
        {
            if (!await db.Workers.AsNoTracking().AnyAsync(worker => worker.Id == id, cancellationToken))
                return ApiErrors.NotFound("worker.notFound", $"No worker with id {id}.", new { id });
            await store.FlushAsync(LatestLinesWait);
            return Download(store.WorkerFiles(id), new(ProblemsOnly: problems == true, Search: Search(q)), format, $"optimisarr-worker-{id}", null, attemptHeadings: false);
        })
        .WithName("WorkerDeviceLog")
        .Produces<string>(StatusCodes.Status200OK, "text/plain", "application/x-ndjson")
        .Produces<ApiError>(StatusCodes.Status404NotFound);

        app.MapGet("/api/workers/{id:int}/log/entries", async (int id, string? after, string? before, int? limit, bool? problems, string? q,
            OptimisarrDbContext db, JobLogStore store, CancellationToken cancellationToken) =>
        {
            if (!await db.Workers.AsNoTracking().AnyAsync(worker => worker.Id == id, cancellationToken))
                return ApiErrors.NotFound("worker.notFound", $"No worker with id {id}.", new { id });
            await store.FlushAsync(LatestLinesWait);
            var files = store.WorkerFiles(id);
            return Results.Ok(LogPageDto.From(LogReader.Read(files, Page(after, before, limit, problems, q, null)),
                files.Count > 0 ? "Available" : store.Unavailable ? "Unavailable" : "Empty"));
        })
        .WithName("WorkerDeviceLogEntries")
        .Produces<LogPageDto>()
        .Produces<ApiError>(StatusCodes.Status404NotFound);
    }

    private sealed record FoundLog(string? File, string? Earlier, DateTimeOffset EnqueuedAt, bool Finished, LogNameHider? Hider);

    private static async Task<FoundLog?> FindAsync(OptimisarrDbContext db, JobLogStore store, int id, bool hideNames, CancellationToken cancellationToken)
    {
        var job = await db.Jobs.AsNoTracking().Where(item => item.Id == id).Select(item => new
        {
            item.EnqueuedAt, item.Status, item.WorkOutputPath,
            Path = item.MediaFile == null ? null : item.MediaFile.Path,
            RelativePath = item.MediaFile == null ? null : item.MediaFile.RelativePath,
            LibraryName = item.MediaFile == null || item.MediaFile.Library == null ? null : item.MediaFile.Library.Name,
            LibraryPath = item.MediaFile == null || item.MediaFile.Library == null ? null : item.MediaFile.Library.Path
        }).FirstOrDefaultAsync(cancellationToken);
        if (job is null) return null;

        LogNameHider? hider = null;
        if (hideNames)
        {
            var replaced = await db.Replacements.AsNoTracking().Where(item => item.JobId == id)
                .Select(item => new { item.OriginalPath, item.QuarantinePath, item.FinalPath }).ToListAsync(cancellationToken);
            hider = new(new[] { job.Path, job.RelativePath, job.LibraryName, job.LibraryPath, job.WorkOutputPath }
                .Concat(replaced.SelectMany(item => new[] { item.OriginalPath, item.QuarantinePath, item.FinalPath })));
        }

        await store.FlushAsync(LatestLinesWait);
        var file = store.FindJobFile(id, job.EnqueuedAt);
        string? earlier = null;
        if (file is null)
        {
            earlier = await db.Jobs.AsNoTracking().Where(item => item.Id == id).Select(item => item.ProcessLog).FirstOrDefaultAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(earlier)) earlier = null;
            else if (hider is not null)
                earlier = hider.Hide(new(job.EnqueuedAt, 0, JobLogEntry.ServerSource, JobLogLevel.Info, JobLogKind.Output, "earlier", earlier)).Text;
        }
        return new(file, earlier, job.EnqueuedAt, job.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled, hider);
    }

    private static IResult Download(IReadOnlyList<string> files, LogQuery query, string? format, string name, string? earlier, bool attemptHeadings)
    {
        var json = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);
        var entries = LogReader.Read(files, query).Entries;
        if (earlier is not null && !json) return Results.Text(earlier, "text/plain");
        if (earlier is not null)
            entries = [new(default, 0, JobLogEntry.ServerSource, JobLogLevel.Info, JobLogKind.Output, "earlier", earlier)];
        return json
            ? Results.File(System.Text.Encoding.UTF8.GetBytes(string.Concat(entries.Select(entry => JobLogFormat.Serialize(entry) + "\n"))),
                "application/x-ndjson", name + ".jsonl")
            : Results.Text(JobLogFormat.ToText(entries, attemptHeadings), "text/plain");
    }

    private static LogQuery Page(string? after, string? before, int? limit, bool? problems, string? q, LogNameHider? hider) =>
        new(after, before, Math.Clamp(limit ?? DefaultPage, 0, LargestPage), problems == true, Search(q), hider);

    private static string? Search(string? text) => text is { Length: > LongestSearch } ? text[..LongestSearch] : text;

    private static string? Locked<T>(LogSetting<T> setting, T? requested) where T : struct =>
        setting.Source == LogSettingSource.Environment && requested is { } value && !value.Equals(setting.Value) ? setting.Variable : null;
}
