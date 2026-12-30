using Optimisarr.Api.Queue;
using Optimisarr.Core.Workers;

namespace Optimisarr.Api.Workers;

/// <summary>
/// Runtime hooks for server-side worker candidate upload enforcement: the bounded per-read idle
/// timeout and the staging volume's direct free-space probe. Production probes only the staging
/// mount via <see cref="WorkPaths.TryGetAvailableFreeSpaceDirect"/> (avoiding unrelated NAS mounts);
/// tests may substitute deterministic values without mocking the OS.
/// </summary>
internal sealed class WorkerUploadOptions
{
    public const int DefaultMaxConsecutiveInsufficientStorageRefusals = 5;

    public static WorkerUploadOptions Default { get; } = new();

    public TimeSpan IdleReadTimeout { get; set; } = CandidateUploadBudget.DefaultIdleReadTimeout;

    public Func<string, long?> AvailableFreeSpace { get; set; } = WorkPaths.TryGetAvailableFreeSpaceDirect;

    /// <summary>
    /// Maximum consecutive HTTP 507 staging-space refusals allowed for one unsealed lease before
    /// the server releases it back to the queue via the capacity-unavailable path, ensuring
    /// already-deployed sidecars that retry 507 indefinitely receive 409 and stop cleanly.
    /// </summary>
    public int MaxConsecutiveInsufficientStorageRefusals { get; set; } = DefaultMaxConsecutiveInsufficientStorageRefusals;

    /// <summary>
    /// Maximum wait on <see cref="LeaseUploadLock"/> during inline staging cleanup after
    /// <c>/release</c> or <c>/capacity-unavailable</c>, so releasing a lease cannot hang behind
    /// a stalled chunk upload.
    /// </summary>
    public TimeSpan ReleaseCleanupLockTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
