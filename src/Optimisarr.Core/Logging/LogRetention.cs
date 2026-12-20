namespace Optimisarr.Core.Logging;

public sealed record LogFileFacts(int JobId, long SizeBytes, DateTimeOffset LastWritten);

/// <summary>Decides which job logs have had their time. A job still being worked on always keeps its log.</summary>
public static class LogRetention
{
    /// <param name="keepDays">Null keeps logs until their job is deleted.</param>
    /// <param name="otherBytes">Space the server's own log uses, which counts towards the limit.</param>
    public static IReadOnlyList<int> SelectExpired(
        IReadOnlyCollection<LogFileFacts> files, IReadOnlySet<int> activeJobIds, IReadOnlySet<int> existingJobIds,
        DateTimeOffset nowUtc, int? keepDays, long maxBytes, long otherBytes)
    {
        var expired = new List<int>();
        var total = files.Sum(file => file.SizeBytes) + otherBytes;
        foreach (var file in files
            .Where(file => !activeJobIds.Contains(file.JobId) || !existingJobIds.Contains(file.JobId))
            .OrderBy(file => file.LastWritten).ThenBy(file => file.JobId))
        {
            var tooOld = keepDays is { } days && file.LastWritten < nowUtc.AddDays(-days);
            if (existingJobIds.Contains(file.JobId) && !tooOld && total <= maxBytes) continue;
            expired.Add(file.JobId);
            total -= file.SizeBytes;
        }
        return expired;
    }
}
