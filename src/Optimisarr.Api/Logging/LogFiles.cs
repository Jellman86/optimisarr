using System.Globalization;
using System.Text.RegularExpressions;
using Optimisarr.Core.Logging;

namespace Optimisarr.Api.Logging;

/// <summary>
/// The names and places of log files. Everything that lists or deletes logs goes through here, so
/// only a regular file with one of these names, directly in one of these folders, is ever touched.
/// </summary>
public static partial class LogFiles
{
    private static readonly byte[] WriteProbeBytes = new byte[4096];

    public static string JobDirectory(string folder) => Path.Combine(folder, "jobs");

    public static string ServerDirectory(string folder) => Path.Combine(folder, "server");

    public static string JobFile(string folder, int jobId) =>
        Path.Combine(JobDirectory(folder), string.Create(CultureInfo.InvariantCulture, $"job-{jobId}.jsonl"));

    public static string ServerFile(string folder, DateTimeOffset startedUtc) =>
        Path.Combine(ServerDirectory(folder), string.Create(CultureInfo.InvariantCulture, $"server-{startedUtc.UtcDateTime:yyyyMMdd-HHmmssfff}.jsonl"));

    public static IReadOnlyList<LogFileFacts> JobLogs(string folder) => Regular(JobDirectory(folder))
        .Select(file => (file, match: JobName().Match(file.Name)))
        .Where(item => item.match.Success && int.TryParse(item.match.Groups[1].ValueSpan, CultureInfo.InvariantCulture, out _))
        .Select(item => new LogFileFacts(int.Parse(item.match.Groups[1].ValueSpan, CultureInfo.InvariantCulture),
            item.file.Length, item.file.LastWriteTimeUtc))
        .ToList();

    /// <summary>Oldest first; the name carries the start time.</summary>
    public static IReadOnlyList<FileInfo> ServerLogs(string folder) => Regular(ServerDirectory(folder))
        .Where(file => ServerName().IsMatch(file.Name)).OrderBy(file => file.Name, StringComparer.Ordinal).ToList();

    /// <summary>Creates a folder if needed, and says whether files can be made in it.</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            var root = new DirectoryInfo(folder);
            if (root.Exists && IsLink(root)) return false;
            foreach (var directory in new[] { JobDirectory(folder), ServerDirectory(folder) })
            {
                Directory.CreateDirectory(directory);
                if (IsLink(new DirectoryInfo(directory))) return false;
                using var probe = new FileStream(Path.Combine(directory, $".write-test-{Guid.NewGuid():N}"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
                // Write one full filesystem block (4 KB) so an inline-inode filesystem with zero
                // free data blocks does not pass the write test and mask ENOSPC.
                probe.Write(WriteProbeBytes);
                probe.Flush();
            }
            return true;
        }
        catch (Exception ex) when (IsFileError(ex)) { return false; }
    }

    /// <summary>Removes incomplete <c>.part</c> files left behind by an interrupted move or merge.</summary>
    public static void CleanPartFiles(string folder)
    {
        foreach (var directory in new[] { JobDirectory(folder), ServerDirectory(folder) })
        {
            try
            {
                var info = new DirectoryInfo(directory);
                if (!info.Exists || IsLink(info)) continue;
                foreach (var part in info.EnumerateFiles("*.jsonl.part"))
                {
                    if (!IsLink(part)) TryDelete(part.FullName);
                }
            }
            catch (Exception ex) when (IsFileError(ex)) { }
        }
    }

    public static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    public static bool IsLink(FileSystemInfo item) => item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>Deletes one log. False when it is not there, is a link, or cannot be deleted.</summary>
    public static bool TryDelete(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || IsLink(file) || IsLink(file.Directory!)) return false;
            file.Delete();
            return true;
        }
        catch (Exception ex) when (IsFileError(ex)) { return false; }
    }

    private static List<FileInfo> Regular(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            return !info.Exists || IsLink(info) ? [] : info.EnumerateFiles("*.jsonl").Where(file => !IsLink(file)).ToList();
        }
        catch (Exception ex) when (IsFileError(ex)) { return []; }
    }

    [GeneratedRegex(@"\Ajob-([0-9]{1,10})\.jsonl\z", RegexOptions.CultureInvariant)]
    private static partial Regex JobName();

    [GeneratedRegex(@"\Aserver-[0-9]{8}-[0-9]{9}\.jsonl\z", RegexOptions.CultureInvariant)]
    private static partial Regex ServerName();
}
