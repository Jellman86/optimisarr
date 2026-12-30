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

    private const string StagingStoragePrefix = "Server staging storage ";

    /// <summary>
    /// While low server staging storage persists across many hours, refresh <c>LastProblemAt</c>
    /// at this cadence so the UI never greys out an active storage block as stale.
    /// </summary>
    public static readonly TimeSpan StagingRefreshInterval = TimeSpan.FromHours(1);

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

    public static void Clear(Worker worker)
    {
        worker.LastProblem = null;
        worker.LastProblemAt = null;
    }

    public static bool IsStagingStorageProblem(string? message) =>
        !string.IsNullOrEmpty(message)
        && message.StartsWith(StagingStoragePrefix, StringComparison.Ordinal);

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

    public static string StagingStorageClaimBlocked(
        long freeBytes,
        long committedBytes,
        long requiredBytes,
        long reserveBytes)
    {
        var effectiveAvailable = Math.Max(0L, freeBytes - Math.Max(0L, committedBytes));
        var availability = committedBytes > 0
            ? $"has {CandidateUploadBudget.FormatBytes(effectiveAvailable)} available ({CandidateUploadBudget.FormatBytes(freeBytes)} free minus {CandidateUploadBudget.FormatBytes(committedBytes)} committed to active leases)"
            : $"has {CandidateUploadBudget.FormatBytes(freeBytes)} free";
        var required = CandidateUploadBudget.FormatBytes(Math.Max(1L, requiredBytes));
        return reserveBytes > 0
            ? $"{StagingStoragePrefix}{availability}, which is not enough for the next queued file ({required}) while keeping the {CandidateUploadBudget.FormatBytes(reserveBytes)} free-space reserve."
            : $"{StagingStoragePrefix}{availability}, which is not enough for the next queued file ({required}).";
    }

    public static string StagingStorageUploadRefused(string? relativePath, int jobId, string? reason) =>
        $"{StagingStoragePrefix}lacked free space for {FileOf(relativePath, jobId)}: {(string.IsNullOrWhiteSpace(reason) ? "below the configured free-space reserve" : reason.TrimEnd('.'))}.";
}
