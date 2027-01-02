using Microsoft.EntityFrameworkCore;
using Optimisarr.Core.Queue;
using Optimisarr.Data;

namespace Optimisarr.Api.Queue;

/// <summary>
/// Shared per-library auto-optimise window lookup and evaluation. Local dispatch, remote worker
/// claims, and queue status all go through here so they agree on which libraries may start work
/// at the current local time.
/// </summary>
internal static class LibraryWindows
{
    public static TimeOnly LocalTimeNow(TimeProvider clock) =>
        TimeOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>
    /// Maps each library with automatic optimisation enabled to its local-time window. Libraries
    /// without automatic optimisation are omitted because they have no window and may run anytime.
    /// </summary>
    public static Task<Dictionary<int, (TimeOnly Start, TimeOnly End)>> ReadAutoWindowsAsync(
        OptimisarrDbContext db,
        CancellationToken cancellationToken) =>
        db.Libraries
            .AsNoTracking()
            .Where(library => library.AutoEnqueueEnabled)
            .Select(library => new { library.Id, library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd })
            .ToDictionaryAsync(
                library => library.Id,
                library => (library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd),
                cancellationToken);

    /// <summary>
    /// Keeps only jobs whose library window is currently open, preserving the core exceptions
    /// (previews and calibration runs ignore library windows; libraries without automatic
    /// optimisation have no window).
    /// </summary>
    public static async Task<List<QueuedJob>> FilterOpenAsync(
        OptimisarrDbContext db,
        IEnumerable<QueuedJob> queued,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var autoWindows = await ReadAutoWindowsAsync(db, cancellationToken);
        return JobScheduler.WithinLibraryWindows(queued, autoWindows, LocalTimeNow(clock));
    }

    /// <summary>
    /// Rechecks a single job against its library's current window before committing a claim, in
    /// case the window closed or was edited while the source was being prepared.
    /// </summary>
    public static async Task<bool> IsJobOpenAsync(
        OptimisarrDbContext db,
        int? libraryId,
        JobType type,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (type != JobType.Normal || libraryId is not { } id)
        {
            return true;
        }

        var library = await db.Libraries
            .AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new { row.AutoEnqueueEnabled, row.AutoEnqueueWindowStart, row.AutoEnqueueWindowEnd })
            .FirstOrDefaultAsync(cancellationToken);

        return IsJobOpen(
            type,
            library?.AutoEnqueueEnabled == true,
            library?.AutoEnqueueWindowStart,
            library?.AutoEnqueueWindowEnd,
            LocalTimeNow(clock));
    }

    public static bool IsJobOpen(
        JobType type,
        bool autoEnqueueEnabled,
        TimeOnly? windowStart,
        TimeOnly? windowEnd,
        TimeOnly nowLocal) =>
        JobScheduler.CanRunInLibraryWindow(
            new QueuedJob(0, null, 0, DateTimeOffset.MinValue, IgnoreLibraryWindow: type != JobType.Normal),
            autoEnqueueEnabled ? windowStart : null,
            autoEnqueueEnabled ? windowEnd : null,
            nowLocal);
}
