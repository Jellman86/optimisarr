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
        if (TextOverlaps(first, second)) return true;
        var realFirst = ResolveRealPath(first);
        var realSecond = ResolveRealPath(second);
        return (realFirst != first || realSecond != second) && TextOverlaps(realFirst, realSecond);
    }

    private static bool TextOverlaps(string first, string second)
    {
        var a = WithSeparator(first);
        var b = WithSeparator(second);
        return a.StartsWith(b, PathComparison) || b.StartsWith(a, PathComparison);
    }

    private static string ResolveRealPath(string path, int depth = 0)
    {
        if (depth >= 16) return path;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return full;
            var rest = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (var index = 0; index < rest.Length; index++)
            {
                current = Path.Combine(current, rest[index]);
                if (Directory.Exists(current))
                {
                    if (new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                        current = ResolveRealPath(target.FullName, depth + 1);
                }
                else if (File.Exists(current))
                {
                    if (new FileInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                        current = ResolveRealPath(target.FullName, depth + 1);
                }
                else
                {
                    for (var tail = index + 1; tail < rest.Length; tail++)
                        current = Path.Combine(current, rest[tail]);
                    break;
                }
            }
            return current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return path;
        }
    }

    private static string WithSeparator(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }
}
