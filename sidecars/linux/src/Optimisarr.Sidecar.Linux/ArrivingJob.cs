using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Linux;

/// <summary>The last look at a job before it is started: whether the working space it needs is still free.</summary>
public static class ArrivingJob
{
    /// <summary>Null when the job can start. Otherwise it was handed back and this says why.</summary>
    public static async Task<JobOutcome?> RefuseAsync(
        SidecarClient client, StoredPairing pairing, Assignment assignment, long freeBytes, CancellationToken stopping)
    {
        var required = assignment.RequiredScratchBytes
            ?? WorkerScratchBudget.RequiredBytes(assignment.SourceBytes, assignment.MaxCandidateBytes, null);
        if (assignment.SourceBytes <= 0 || required is not > 0)
        {
            await ServerRetry.HandBackAsync(() => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), stopping);
            return new JobOutcome(assignment.JobId, false, "The size of this job's source is not valid, so it was handed back.");
        }
        if (freeBytes < required)
        {
            // Too little space here is no opinion about the file, and a plain release is counted as one.
            await ServerRetry.HandBackAsync(() => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), stopping);
            return new JobOutcome(assignment.JobId, false, ConcurrentScratchAdmission.TooLittleSpace, CapacityBlocked: true);
        }
        return null;
    }
}
