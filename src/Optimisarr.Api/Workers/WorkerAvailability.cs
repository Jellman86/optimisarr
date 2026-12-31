using Microsoft.EntityFrameworkCore;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Workers;

/// <summary>
/// The two facts a placement decision needs about the worker fleet, resolved once per question
/// so the dispatcher and the queue feed cannot disagree about whether a job is waiting for a
/// worker. Remote work requires both the saved switch and deployment availability. An explicit
/// deployment disable refuses worker routes, so no machine could claim the job.
/// </summary>
public sealed record WorkerAvailability(bool RemoteWorkersOn, bool AWorkerCouldTakeWork)
{
    public static readonly WorkerAvailability Off = new(false, false);

    /// <summary>The engine proof of each worker that could take work and speaks the super-resolution protocol.</summary>
    public IReadOnlyList<WorkerSuperResolutionCapabilities> SuperResolution { get; init; } = [];

    /// <summary>
    /// Whether some worker could take this job. An upscaling job needs one that proved its exact
    /// engine run; any other worker being online is no reason to hold the job for it.
    /// </summary>
    public bool CouldTake(SuperResolutionRequirement? superResolution) =>
        superResolution is null
            ? AWorkerCouldTakeWork
            : SuperResolution.Any(worker => worker.Supports(superResolution));

    /// <summary>
    /// A worker "could take work" when it is paired, not revoked, not draining, reports a
    /// concurrency above zero, and has checked in inside the offline threshold.
    /// </summary>
    public static async Task<WorkerAvailability> ResolveAsync(
        OptimisarrDbContext db,
        bool remoteWorkersEnabled,
        RemoteWorkersFeature feature,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        if (!remoteWorkersEnabled || !feature.Available)
        {
            return Off;
        }

        // The liveness comparison runs in memory: SQLite cannot compare a DateTimeOffset column,
        // the same constraint every date filter in the queue works around. Paired workers are
        // few, so the candidate list is cheap to pull.
        var candidates = await db.Workers
            .AsNoTracking()
            .Where(worker => worker.RevokedAt == null
                && worker.DrainRequestedAt == null
                && worker.MaxConcurrency > 0
                && worker.LastSeenAt != null)
            .Select(worker => new { worker.LastSeenAt, worker.ProtocolVersion, worker.SuperResolutionCapabilitiesJson })
            .ToListAsync(cancellationToken);
        var online = candidates.Where(worker => WorkerLiveness.IsOnline(worker.LastSeenAt, nowUtc)).ToList();
        return new WorkerAvailability(true, online.Count > 0)
        {
            SuperResolution = [.. online
                .Where(worker => worker.ProtocolVersion >= WorkerProtocol.SuperResolutionVersion)
                .Select(worker => WorkerCapabilityMapping.ReadSuperResolution(worker.SuperResolutionCapabilitiesJson))
                .OfType<WorkerSuperResolutionCapabilities>()],
        };
    }
}
