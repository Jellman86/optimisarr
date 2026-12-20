using System.Globalization;
using System.Text;
using Optimisarr.Core.Logging;

namespace Optimisarr.Api.Logging;

/// <param name="After">Only lines written after this position, for following a running job.</param>
/// <param name="Before">Only lines written before this position, for loading earlier ones.</param>
public sealed record LogQuery(string? After = null, string? Before = null, int Limit = int.MaxValue, bool ProblemsOnly = false,
    string? Search = null, LogNameHider? Hider = null);

/// <param name="Start">Pass as <see cref="LogQuery.Before"/> to load what came before this page.</param>
/// <param name="End">Pass as <see cref="LogQuery.After"/> to load what comes next.</param>
/// <param name="Restarted">The position asked for no longer exists, so this page starts again from the end.</param>
/// <param name="Problems">Warnings and errors in everything that was read, whatever the filter.</param>
public sealed record LogPage(IReadOnlyList<JobLogEntry> Entries, string? Start, string? End, bool HasEarlier, bool Restarted, int Problems, int Attempts)
{
    public static readonly LogPage Empty = new([], null, null, false, false, 0, 0);
}

/// <summary>Reads pages of a log that may still be growing. Positions are a file name and a byte offset in it.</summary>
public static class LogReader
{
    public static LogPage Read(IReadOnlyList<string> files, LogQuery query)
    {
        var after = Position(query.After, files);
        var before = Position(query.Before, files);
        var restarted = query.After is not null && after is null || query.Before is not null && before is null;
        if (restarted) after = before = null;

        var matches = new List<(JobLogEntry Entry, string Start)>();
        var problems = 0;
        var attempts = new HashSet<int>();
        string? end = after is { } from ? Cursor(files[from.File], from.Offset) : null;
        for (var index = after?.File ?? 0; index < files.Count && index <= (before?.File ?? int.MaxValue); index++)
        {
            var start = after is { } a && a.File == index ? a.Offset : 0;
            var limit = before is { } b && b.File == index ? b.Offset : long.MaxValue;
            foreach (var (line, offset, next) in Lines(files[index], start, limit))
            {
                end = Cursor(files[index], next);
                if (!JobLogFormat.TryParse(line, out var entry)) continue;
                if (entry!.IsProblem) problems++;
                if (entry.Attempt > 0) attempts.Add(entry.Attempt);
                if (query.Hider is { } hider) entry = hider.Hide(entry);
                if (Included(entry, query)) matches.Add((entry, Cursor(files[index], offset)));
            }
        }

        var page = matches.Skip(Math.Max(0, matches.Count - query.Limit)).ToList();
        return new(page.Select(match => match.Entry).ToList(), page.Count > 0 ? page[0].Start : query.Before, end,
            matches.Count > page.Count, restarted, problems, attempts.Count);
    }

    private static bool Included(JobLogEntry entry, LogQuery query) =>
        (!query.ProblemsOnly || entry.IsProblem)
        && (string.IsNullOrWhiteSpace(query.Search)
            || entry.Text.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase)
            || entry.Source.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Cursor(string path, long offset) => string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(path)}@{offset}");

    private static (int File, long Offset)? Position(string? cursor, IReadOnlyList<string> files)
    {
        if (cursor?.LastIndexOf('@') is not (> 0 and var at)
            || !long.TryParse(cursor.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var offset)) return null;
        for (var index = 0; index < files.Count; index++)
            if (Path.GetFileName(files[index]) == cursor[..at])
                return new FileInfo(files[index]) is { Exists: true } file && offset <= file.Length ? (index, offset) : null;
        return null;
    }

    /// <summary>Complete lines only: one still being written is left for the next read.</summary>
    private static List<(string Line, long Start, long Next)> Lines(string path, long from, long to)
    {
        var lines = new List<(string, long, long)>();
        byte[] bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = Math.Min(stream.Length, to) - from;
            if (length <= 0) return lines;
            bytes = new byte[length];
            stream.Seek(from, SeekOrigin.Begin);
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            bytes = bytes[..read];
        }
        catch (Exception ex) when (LogFiles.IsFileError(ex)) { return lines; }

        var start = 0;
        while (bytes.AsSpan(start).IndexOf((byte)'\n') is >= 0 and var length)
        {
            lines.Add((Encoding.UTF8.GetString(bytes, start, length), from + start, from + start + length + 1));
            start += length + 1;
        }
        return lines;
    }
}
