namespace Optimisarr.Core.Logging;

public enum LogFolderProblem { NotAbsolute, OverlapsLibrary, OverlapsWorkOrQuarantine, NotWritable }

/// <summary>
/// Where logs may go. Old logs are deleted automatically, so their folder is kept apart from media,
/// work in progress and the quarantined originals that a rollback needs.
/// </summary>
public static class LogFolderRules
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static LogFolderProblem? Check(string? path, IEnumerable<string> libraries, string work, string quarantine)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.Split('/', '\\').Any(part => part is ".." or "."))
            return LogFolderProblem.NotAbsolute;
        if (libraries.Any(library => Overlaps(path, library))) return LogFolderProblem.OverlapsLibrary;
        return Overlaps(path, work) || Overlaps(path, quarantine) ? LogFolderProblem.OverlapsWorkOrQuarantine : null;
    }

    private static bool Overlaps(string first, string second)
    {
        var a = WithSeparator(first);
        var b = WithSeparator(second);
        return a.StartsWith(b, PathComparison) || b.StartsWith(a, PathComparison);
    }

    private static string WithSeparator(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }
}
