using Optimisarr.Api.Queue;
using Optimisarr.Core.Workers;

namespace Optimisarr.Api.Workers;

/// <summary>
/// Runtime hooks for server-side worker candidate upload enforcement: the bounded per-chunk idle
/// read timeout and the staging volume's free-space probe. Production uses the real mount-aware
/// probe and default timeout; tests may substitute deterministic values without mocking the OS.
/// </summary>
internal sealed class WorkerUploadOptions
{
    public static WorkerUploadOptions Default { get; } = new();

    public TimeSpan IdleReadTimeout { get; set; } = CandidateUploadBudget.DefaultIdleReadTimeout;

    public Func<string, long?> AvailableFreeSpace { get; set; } = WorkPaths.TryGetAvailableFreeSpace;
}
