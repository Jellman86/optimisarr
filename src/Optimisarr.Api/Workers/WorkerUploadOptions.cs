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
    public static WorkerUploadOptions Default { get; } = new();

    public TimeSpan IdleReadTimeout { get; set; } = CandidateUploadBudget.DefaultIdleReadTimeout;

    public Func<string, long?> AvailableFreeSpace { get; set; } = WorkPaths.TryGetAvailableFreeSpaceDirect;
}
