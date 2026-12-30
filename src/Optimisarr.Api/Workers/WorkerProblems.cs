using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Workers;

/// <summary>
/// The one line an operator sees under "Last problem" on a worker. Recorded where the server
/// refuses or discards something the worker did — a lapsed lease, a candidate encoded from the
/// wrong bytes, a delivered candidate that failed verification — because those are the cases an
/// operator can act on, and the worker itself may never learn of them.
/// </summary>
internal static class WorkerProblems
{
    public const int MaxLength = 512;

    /// <summary>
    /// A Mac sidecar before protocol 15 refuses the GOP length every VideoToolbox encode now carries,
    /// so it is offered only its other encoders. Said on its card, or it moves to software quietly.
    /// </summary>
    public const string OlderVideoToolbox =
        "VideoToolbox encoding needs an updated sidecar (protocol 15). Until then this worker uses its other encoders.";

    public static void Record(Worker worker, string message, DateTimeOffset nowUtc)
    {
        worker.LastProblem = message.Length > MaxLength ? message[..MaxLength] : message;
        worker.LastProblemAt = nowUtc;
    }

    /// <summary>A lease that lapsed because the worker went quiet. What happened comes first and the
    /// file is named by its leaf, so the start of the line says it all.</summary>
    public static string WentQuiet(string? relativePath, int jobId) =>
        $"Stopped answering for {WorkerLiveness.OfflineAfter.TotalMinutes:0} minutes, so its job went back to the queue: {FileOf(relativePath, jobId)}.";

    /// <summary>The file a job is about, by its leaf because the card has room for one line.</summary>
    public static string FileOf(string? relativePath, int jobId) =>
        string.IsNullOrEmpty(relativePath) ? $"job {jobId}" : relativePath[(relativePath.LastIndexOfAny(['/', '\\']) + 1)..];

    private const string VerificationFailedPrefix = "Verification failed: ";

    /// <summary>
    /// A delivered candidate the server rejected. The job's own error already opens with
    /// "Verification failed:", so it is dropped rather than said twice.
    /// </summary>
    public static string FailedVerification(string? relativePath, int jobId, string? errorMessage)
    {
        var reason = string.IsNullOrWhiteSpace(errorMessage)
            ? "no reason recorded."
            : errorMessage.StartsWith(VerificationFailedPrefix, StringComparison.Ordinal)
                ? errorMessage[VerificationFailedPrefix.Length..]
                : errorMessage;
        return $"Its candidate for {FileOf(relativePath, jobId)} failed verification: {reason.TrimEnd('.')}.";
    }

    public static string StagingStorageLow(string? reason) =>
        $"Server staging storage is below its free-space reserve, so remote claims are paused: {(string.IsNullOrWhiteSpace(reason) ? "insufficient free space" : reason.TrimEnd('.'))}.";

    public static string StagingStorageUploadRefused(string? relativePath, int jobId, string? reason) =>
        $"Server staging storage lacked free space for {FileOf(relativePath, jobId)}: {(string.IsNullOrWhiteSpace(reason) ? "below the configured free-space reserve" : reason.TrimEnd('.'))}.";
}
