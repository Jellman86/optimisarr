using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Api.Logging;

/// <summary>The folders logging has to know about, resolved once at startup.</summary>
public sealed record LogPaths(string DefaultFolder, string WorkRoot, string QuarantineRoot)
{
    public static LogPaths Resolve(string configDirectory, IHostEnvironment environment) =>
        new(Path.GetFullPath(Path.Combine(configDirectory, "logs")), WorkPaths.Resolve(environment), TrashPaths.Resolve(environment));
}

/// <summary>
/// The logging settings in effect. Read on every line, so a change applies from the next one.
/// Until the database has been read, variables and defaults apply.
/// </summary>
public sealed class LoggingSettings(LoggingEnvironment environment, LogPaths paths, IServiceScopeFactory scopes)
{
    private volatile LoggingOptions _current = LoggingOptions.Resolve(environment, new(null, null, null, null), paths.DefaultFolder,
        path => LogFolderRules.Check(path, [], paths.WorkRoot, paths.QuarantineRoot));

    public LoggingOptions Current => _current;

    public async Task<LoggingOptions> ReloadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetSavedLoggingAsync(cancellationToken);
        var libraries = await LibraryPathsAsync(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>(), cancellationToken);
        return _current = LoggingOptions.Resolve(environment, saved, paths.DefaultFolder,
            path => LogFolderRules.Check(path, libraries, paths.WorkRoot, paths.QuarantineRoot));
    }

    public async Task<LogFolderProblem?> CheckFolderAsync(string folder, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var libraries = await LibraryPathsAsync(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>(), cancellationToken);
        return LogFolderRules.Check(folder, libraries, paths.WorkRoot, paths.QuarantineRoot)
            ?? (LogFiles.CanWrite(folder) ? null : LogFolderProblem.NotWritable);
    }

    public async Task SaveAsync(SavedLogging saved, CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<SettingsStore>().SaveLoggingAsync(saved, cancellationToken);
        await ReloadAsync(cancellationToken);
    }

    private static Task<List<string>> LibraryPathsAsync(OptimisarrDbContext db, CancellationToken cancellationToken) =>
        db.Libraries.AsNoTracking().Select(library => library.Path).ToListAsync(cancellationToken);
}
