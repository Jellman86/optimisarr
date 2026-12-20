using Microsoft.EntityFrameworkCore;
using Optimisarr.Data;

namespace Optimisarr.Api.Stats;

/// <summary>Per-library space saved across completed, non-rolled-back jobs.</summary>
public sealed record LibrarySavingDto(
    int LibraryId,
    string LibraryName,
    string MediaType,
    long BytesSaved,
    long OriginalBytes,
    long OptimisedBytes,
    int FilesOptimised);

/// <summary>Aggregate library/queue/outcome figures for the Dashboard.</summary>
public sealed record StatsDto(
    long BytesSaved,
    long OriginalBytes,
    long OptimisedBytes,
    int FilesOptimised,
    double AverageSavingPercent,
    int InQuarantine,
    long QuarantineReclaimableBytes,
    int Queued,
    int Running,
    int ReadyToReplace,
    int Failed,
    int Libraries,
    int EnabledLibraries,
    long DiscoveredFiles,
    IReadOnlyList<LibrarySavingDto>? ByLibrary = null);

public static class StatsQueries
{
    public static async Task<StatsDto> GetAsync(
        OptimisarrDbContext db, LifetimeStats lifetime, CancellationToken cancellationToken)
    {
        // Headline savings come from the durable lifetime tally, not from current rows, so the
        // figure survives quarantine purge, history clearing, and restarts. See LifetimeStatsStore.

        // Still-reversible entries; their originals are the space approving would reclaim.
        var quarantined = db.Replacements.AsNoTracking().Where(r => r.Status == ReplacementStatus.Replaced);
        var inQuarantine = await quarantined.CountAsync(cancellationToken);
        var quarantineReclaimableBytes = await quarantined.SumAsync(r => r.OriginalSizeBytes, cancellationToken);

        var normalJobs = db.Jobs.Where(job => job.Type == JobType.Normal);
        var queued = await normalJobs.CountAsync(j => j.Status == JobStatus.Queued, cancellationToken);
        var running = await normalJobs.CountAsync(
            j => j.Status == JobStatus.Probing || j.Status == JobStatus.Transcoding || j.Status == JobStatus.Verifying
                || j.Status == JobStatus.Leased || j.Status == JobStatus.AwaitingVerification,
            cancellationToken);
        var readyToReplace = await normalJobs.CountAsync(j => j.Status == JobStatus.ReadyToReplace, cancellationToken);
        var failed = await normalJobs.CountAsync(j => j.Status == JobStatus.Failed, cancellationToken);

        var libraryRows = await db.Libraries
            .AsNoTracking()
            .Select(l => new { l.Id, l.Name, l.MediaType, l.Enabled })
            .ToListAsync(cancellationToken);
        var libraries = libraryRows.Count;
        var enabledLibraries = libraryRows.Count(l => l.Enabled);
        var discoveredFiles = await db.MediaFiles.LongCountAsync(cancellationToken);

        var libraryById = libraryRows.ToDictionary(l => l.Id);
        var groupedSavings = await db.Jobs
            .AsNoTracking()
            .Where(job => job.Type == JobType.Normal
                && job.Status == JobStatus.Completed
                && job.SourceSizeBytes != null
                && job.OutputSizeBytes != null
                && !db.Replacements.Any(replacement => replacement.JobId == job.Id
                    && (replacement.Status == ReplacementStatus.RolledBack
                        || replacement.Status == ReplacementStatus.RollbackPending)))
            .Select(job => new
            {
                LibraryId = job.MediaFile != null ? job.MediaFile.LibraryId : job.LibraryId,
                SourceSizeBytes = job.SourceSizeBytes!.Value,
                OutputSizeBytes = job.OutputSizeBytes!.Value,
            })
            .Where(row => row.LibraryId != null)
            .GroupBy(row => row.LibraryId!.Value)
            .Select(group => new
            {
                LibraryId = group.Key,
                OriginalBytes = group.Sum(row => row.SourceSizeBytes),
                OptimisedBytes = group.Sum(row => row.OutputSizeBytes),
                FilesOptimised = group.Count(),
            })
            .ToListAsync(cancellationToken);

        var byLibrary = groupedSavings
            .Select(row =>
            {
                var saved = row.OriginalBytes - row.OptimisedBytes;
                if (saved <= 0 || !libraryById.TryGetValue(row.LibraryId, out var lib))
                    return null;
                return new LibrarySavingDto(
                    LibraryId: lib.Id,
                    LibraryName: lib.Name,
                    MediaType: lib.MediaType.ToString(),
                    BytesSaved: saved,
                    OriginalBytes: row.OriginalBytes,
                    OptimisedBytes: row.OptimisedBytes,
                    FilesOptimised: row.FilesOptimised);
            })
            .OfType<LibrarySavingDto>()
            .OrderByDescending(row => row.BytesSaved)
            .ThenByDescending(row => row.FilesOptimised)
            .ThenBy(row => row.LibraryName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new StatsDto(
            BytesSaved: lifetime.BytesSaved,
            OriginalBytes: lifetime.OriginalBytes,
            OptimisedBytes: lifetime.OptimisedBytes,
            FilesOptimised: (int)Math.Clamp(lifetime.FilesOptimised, 0, int.MaxValue),
            AverageSavingPercent: lifetime.AverageSavingPercent,
            InQuarantine: inQuarantine,
            QuarantineReclaimableBytes: quarantineReclaimableBytes,
            Queued: queued,
            Running: running,
            ReadyToReplace: readyToReplace,
            Failed: failed,
            Libraries: libraries,
            EnabledLibraries: enabledLibraries,
            DiscoveredFiles: discoveredFiles,
            ByLibrary: byLibrary);
    }

    /// <summary>Size-weighted saving across all optimised files, as a percentage. 0 when nothing is optimised.</summary>
    public static double SavingPercent(long originalBytes, long optimisedBytes) =>
        originalBytes > 0 ? (1.0 - (double)optimisedBytes / originalBytes) * 100.0 : 0.0;
}
