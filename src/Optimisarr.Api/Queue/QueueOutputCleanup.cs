using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Library;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Queue;

/// <summary>Discards queue-owned scratch without detaching reserved files from their diagnostics.</summary>
internal static class QueueOutputCleanup
{
    public static Task<bool> TryDiscardAsync(
        OptimisarrDbContext db, FileOperationClaims claims, Job job, string workRoot,
        Func<string, bool> isDirectoryReserved, CancellationToken token, bool owningProcessStopped = false,
        Func<int, bool>? isJobRunning = null) =>
        TryDiscardPathAsync(db, claims, job, job.WorkOutputPath, workRoot, isDirectoryReserved, token,
            owningProcessStopped, prune: true, isOwned: null, isJobRunning, callerHoldsScopedGuard: false);

    internal static Task<bool> TryDiscardScratchAsync(
        OptimisarrDbContext db, FileOperationClaims claims, Job job, string path, string workRoot,
        Func<bool> isOwned, CancellationToken token) =>
        TryDiscardPathAsync(db, claims, job, path, workRoot, _ => false, token,
            owningProcessStopped: true, prune: false, isOwned, isJobRunning: null, callerHoldsScopedGuard: false);

    internal static Task<bool> TryDiscardScratchWithHeldGuardAsync(
        OptimisarrDbContext db, FileOperationClaims claims, Job job, string path, string workRoot,
        Func<bool> isOwned, CancellationToken token) =>
        TryDiscardPathAsync(db, claims, job, path, workRoot, _ => false, token,
            owningProcessStopped: true, prune: false, isOwned, isJobRunning: null, callerHoldsScopedGuard: true);

    private static async Task<bool> TryDiscardPathAsync(
        OptimisarrDbContext db, FileOperationClaims claims, Job job, string? path, string workRoot,
        Func<string, bool> isDirectoryReserved, CancellationToken token, bool owningProcessStopped,
        bool prune, Func<bool>? isOwned, Func<int, bool>? isJobRunning, bool callerHoldsScopedGuard)
    {
        // The caller must retain the writer through its job transition and commit. This also
        // fences independent coordinators, which do not share the in-memory claims registry.
        var sourcePath = await db.MediaFiles.AsNoTracking().Where(f => f.Id == job.MediaFileId)
            .Select(f => f.Path).SingleOrDefaultAsync(token);
        var pathInWork = !string.IsNullOrEmpty(path) && WorkPaths.IsUnderRoot(workRoot, path);
        IDisposable? held = null;
        if (!callerHoldsScopedGuard)
        {
            var mutationTargets = pathInWork ? new[] { path! } : new[] { workRoot };
            var claimExtras = new[] { sourcePath, pathInWork ? null : path }.OfType<string>().ToArray();
            held = await FileMutationGuard.TryAcquireScopedAsync(db, claims, job.MediaFileId,
                mutationTargets, claimExtras, token);
            if (held is null) return false;
        }
        using var ownedGuard = held;
        if (await db.JobLeases.AsNoTracking().AnyAsync(l => l.JobId == job.Id && l.State == LeaseState.Held, token)
            || await db.Replacements.AsNoTracking().AnyAsync(r => r.JobId == job.Id
                && JobClearing.LiveReplacementStatuses.Contains(r.Status), token)) return false;

        // Completed move-to-folder outputs are retained when their queue history is cleared.
        if (string.IsNullOrEmpty(path) || !pathInWork) return true;

        var otherOutputs = await db.Jobs.AsNoTracking()
            .Where(j => j.Id != job.Id && j.WorkOutputPath != null && j.WorkOutputPath != "")
            .Select(j => new
            {
                j.Id,
                Path = j.WorkOutputPath!,
                // Completed Preview and Calibration jobs continue serving files directly under workRoot.
                ProtectsExistingFile = (j.Status != JobStatus.Cancelled
                        && (j.Status != JobStatus.Completed || j.Type != JobType.Normal))
                    || db.JobLeases.Any(l => l.JobId == j.Id && l.State == LeaseState.Held)
            }).ToListAsync(token);
        var recoveryPaths = await db.Replacements.AsNoTracking()
            .Where(r => r.Status != ReplacementStatus.Purged && r.Status != ReplacementStatus.RolledBack)
            .Select(r => new { r.OriginalPath, r.QuarantinePath, r.FinalPath }).ToListAsync(token);
        var uploads = await db.JobLeases.AsNoTracking().Where(l => l.State == LeaseState.Held && l.ResultUploadPath != null)
            .Select(l => l.ResultUploadPath!).ToListAsync(token);
        var unconditionalProtectedPaths = uploads
            .Concat(recoveryPaths.SelectMany(r => new[] { r.OriginalPath, r.QuarantinePath, r.FinalPath }))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();
        var liveOtherOutputs = otherOutputs
            .Where(o => !string.IsNullOrWhiteSpace(o.Path)
                && (o.ProtectsExistingFile || isJobRunning?.Invoke(o.Id) == true))
            .Select(o => o.Path)
            .ToArray();
        var pruneProtectedPaths = otherOutputs.Select(o => o.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Concat(unconditionalProtectedPaths)
            .ToArray();
        var libraryRoots = await db.Libraries.AsNoTracking().Select(l => l.Path).ToListAsync(token);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var canonical = Path.GetFullPath(path);
        // Runtime callers have awaited process exit (or cancellation/reaping). Their directory
        // reservation remains held until the enclosing job finishes, and still protects pruning.
        if (!owningProcessStopped && isDirectoryReserved(Path.GetDirectoryName(canonical)!)) return false;
        if (unconditionalProtectedPaths.Any(p => MatchesCanonicalPath(p, canonical, comparison))
            || libraryRoots.Any(root => !string.IsNullOrWhiteSpace(root)
                && (MatchesCanonicalPath(root, canonical, comparison)
                    || WorkPaths.IsUnderRoot(root, canonical)))) return false;

        // Source rows can outlive a library root change. Protect these even if the work root
        // was mistakenly configured as a media folder, without hashing the library's contents.
        if (sourcePath is not null)
        {
            if (MatchesCanonicalPath(sourcePath, canonical, comparison)) return false;
            var sourceIdentity = ExactFileIdentity.Read(sourcePath);
            if (sourceIdentity is not null && sourceIdentity == ExactFileIdentity.Read(canonical)) return false;
        }
        if (await db.MediaFiles.AsNoTracking().AnyAsync(f => EF.Functions.Collate(f.Path,
            comparison == StringComparison.Ordinal ? "BINARY" : "NOCASE") == canonical, token)) return false;

        token.ThrowIfCancellationRequested();
        try
        {
            // Inspect the nearest existing ancestor too: File.Exists alone treats a dangling
            // symlink as absent and would permit pruning through a redirected work directory.
            var existing = canonical;
            var targetExists = true;
            while (true)
            {
                try { File.GetAttributes(existing); break; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                targetExists = false;
                existing = Path.GetDirectoryName(existing) ?? throw new IOException("No work ancestor exists.");
            }
            if (!ExactDuplicateScanner.SafePath(workRoot, existing) || Directory.Exists(canonical)) return false;
            // Only block cleanup for another job's shared WorkOutputPath when a file actually
            // exists on disk and that job is still live (not a stopped Normal Cancelled/Completed
            // job without a held lease). When targetExists is false, never unlink canonical so a
            // newly started sibling cannot lose a file created after the attribute check.
            if (targetExists && liveOtherOutputs.Any(p => MatchesCanonicalPath(p, canonical, comparison)))
                return false;
            if (isOwned?.Invoke() == false) return false;
            if (targetExists && File.Exists(canonical)) File.Delete(canonical);
            if (prune) WorkPaths.PruneEmptyAncestors(workRoot, canonical, directory =>
                isDirectoryReserved(directory) || pruneProtectedPaths.Any(p => WorkPaths.IsUnderRoot(directory, p)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool MatchesCanonicalPath(string path, string canonical, StringComparison comparison)
    {
        try { return string.Equals(Path.GetFullPath(path), canonical, comparison); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Fail closed on malformed persisted paths rather than letting deletion proceed.
            return true;
        }
    }
}
