using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Library;

internal enum LibraryRemovalStatus
{
    Removed,
    NotFound,
    /// <summary>An original could still be put back, and deleting the library would lose the way to do it.</summary>
    OriginalsInQuarantine,
    /// <summary>A work file could not be released yet. The library is kept so the request can be repeated.</summary>
    WorkInUse,
}

internal sealed record LibraryRemovalOutcome(LibraryRemovalStatus Status, int RestorableOriginals = 0);

/// <summary>
/// Deletes a library together with the work it owns. The database cascade removes a library's jobs
/// but knows nothing of their files under <c>/work</c>, and once the rows are gone nothing names
/// those files. They are therefore discarded first, through the same guarded cleanup the queue uses.
/// </summary>
internal sealed class LibraryRemovalService(
    OptimisarrDbContext db,
    QueueDispatcher dispatcher,
    PreviewService previews,
    BlindCalibrationService calibrations,
    IHubContext<JobsHub> hub,
    JobLogStore? jobLogs = null)
{
    private static readonly TimeSpan StopBudget = TimeSpan.FromSeconds(10);

    public async Task<LibraryRemovalOutcome> RemoveAsync(int libraryId, CancellationToken token)
    {
        if (!await db.Libraries.AnyAsync(l => l.Id == libraryId, token)) return new(LibraryRemovalStatus.NotFound);

        // Checked before anything is stopped, so a refusal leaves the queue exactly as it was.
        if (await StopUnfinishedJobsAsync(libraryId, token) is { } refusal) return refusal;
        var outcome = await DiscardAndDeleteAsync(libraryId, token);
        await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
        return outcome;
    }

    private async Task<LibraryRemovalOutcome?> StopUnfinishedJobsAsync(int libraryId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await RestorableOriginalsAsync(libraryId, token) is > 0 and var restorable)
            return new(LibraryRemovalStatus.OriginalsInQuarantine, restorable);

        var unfinished = await JobsOf(libraryId)
            .Where(j => JobEnqueueService.ActiveStatuses.Contains(j.Status)).ToListAsync(token);
        var leases = await HeldLeases(libraryId).ToListAsync(token);
        var now = DateTimeOffset.UtcNow;
        foreach (var job in unfinished)
        {
            job.Status = JobStatus.Cancelled;
            job.FinishedAt = now;
            job.UpdatedAt = now;
        }
        foreach (var lease in leases)
        {
            lease.State = LeaseState.Released;
            lease.EndedAt = now;
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        foreach (var job in unfinished) dispatcher.RequestCancel(job.Id);
        return null;
    }

    private async Task<LibraryRemovalOutcome> DiscardAndDeleteAsync(int libraryId, CancellationToken token)
    {
        var inUse = new LibraryRemovalOutcome(LibraryRemovalStatus.WorkInUse);
        if (!await DiscardComparisonsAsync(libraryId, token) || !await WaitForStoppedAsync(libraryId, token)) return inUse;

        var outputs = await JobsOf(libraryId).AsNoTracking().Where(j => j.WorkOutputPath != null)
            .Select(j => j.WorkOutputPath!).Distinct().ToListAsync(token);
        foreach (var output in outputs)
        {
            if (!await DiscardOutputAsync(libraryId, output, token)) return inUse;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        db.ChangeTracker.Clear();
        // A scan, a webhook or a replacement may have added to the library since the first check.
        if (await RestorableOriginalsAsync(libraryId, token) is > 0 and var restorable)
            return new(LibraryRemovalStatus.OriginalsInQuarantine, restorable);
        if (await HeldLeases(libraryId).AnyAsync(token) || await JobsOf(libraryId)
            .AnyAsync(j => j.WorkOutputPath != null || JobEnqueueService.ActiveStatuses.Contains(j.Status), token)) return inUse;

        // Only history with nothing left to restore remains; the schema keeps its jobs until it goes.
        var jobIds = await JobsOf(libraryId).AsNoTracking().Select(j => j.Id).ToListAsync(token);
        await ReplacementsOf(libraryId).ExecuteDeleteAsync(token);
        await db.Libraries.Where(l => l.Id == libraryId).ExecuteDeleteAsync(token);
        await transaction.CommitAsync(token);
        if (jobLogs is not null)
        {
            foreach (var jobId in jobIds) jobLogs.Forget(jobId);
        }
        return new(LibraryRemovalStatus.Removed);
    }

    /// <summary>Previews and Quality Lab samples own whole folders, which their own services remove.</summary>
    private async Task<bool> DiscardComparisonsAsync(int libraryId, CancellationToken token)
    {
        var comparisons = await db.Jobs.AsNoTracking()
            .Where(j => j.MediaFile!.LibraryId == libraryId && j.Type != JobType.Normal)
            .Select(j => new { j.Id, j.Type, j.CalibrationSessionId }).ToListAsync(token);
        try
        {
            foreach (var session in comparisons.Select(j => j.CalibrationSessionId).OfType<Guid>().Distinct())
                await calibrations.DeleteAsync(session, token);
            foreach (var preview in comparisons.Where(j => j.Type == JobType.Preview))
                await previews.DeleteAsync(preview.Id, token);
            return true;
        }
        catch (FileCleanupDeferredException)
        {
            return false;
        }
    }

    private async Task<bool> WaitForStoppedAsync(int libraryId, CancellationToken token)
    {
        var ids = await JobsOf(libraryId).AsNoTracking().Select(j => j.Id).ToListAsync(token);
        var waited = Stopwatch.StartNew();
        while (ids.Any(dispatcher.IsRunning))
        {
            if (waited.Elapsed > StopBudget) return false;
            await Task.Delay(100, token);
        }
        return true;
    }

    /// <summary>
    /// Discards one output with every job that names it. Repeated attempts at a file can share a
    /// path, and each would otherwise protect it from the other.
    /// </summary>
    private async Task<bool> DiscardOutputAsync(int libraryId, string output, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        db.ChangeTracker.Clear();
        var jobs = await JobsOf(libraryId).Where(j => j.WorkOutputPath == output).ToListAsync(token);
        if (jobs.Count == 0) return true;
        if (jobs.Any(j => JobEnqueueService.ActiveStatuses.Contains(j.Status) || dispatcher.IsRunning(j.Id))) return false;

        var ids = jobs.Select(j => j.Id).ToArray();
        var replacements = await db.Replacements.Where(r => ids.Contains(r.JobId)).ToListAsync(token);
        if (replacements.Any(r => JobClearing.LiveReplacementStatuses.Contains(r.Status))) return false;
        db.Replacements.RemoveRange(replacements);
        db.Jobs.RemoveRange(jobs.Skip(1));
        await db.SaveChangesAsync(token);

        // Returning without committing puts the rows back, so a file that stays keeps its owner.
        if (!await dispatcher.TryDiscardWorkOutputAsync(db, jobs[0], token)) return false;
        db.Jobs.Remove(jobs[0]);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    private Task<int> RestorableOriginalsAsync(int libraryId, CancellationToken token) =>
        ReplacementsOf(libraryId).CountAsync(r => JobClearing.LiveReplacementStatuses.Contains(r.Status), token);

    private IQueryable<Data.Replacement> ReplacementsOf(int libraryId) =>
        db.Replacements.Where(r => r.Job!.MediaFile!.LibraryId == libraryId);

    // Ownership follows the media file, as the cascade does, not the library a job was queued under.
    private IQueryable<Job> JobsOf(int libraryId) =>
        db.Jobs.Where(j => j.MediaFile!.LibraryId == libraryId && j.Type == JobType.Normal);

    private IQueryable<JobLease> HeldLeases(int libraryId) =>
        db.JobLeases.Where(l => l.Job!.MediaFile!.LibraryId == libraryId && l.Job.Type == JobType.Normal && l.State == LeaseState.Held);
}
