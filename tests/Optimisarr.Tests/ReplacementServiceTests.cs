using System.Data.Common;
using Optimisarr.Api.Deduplication;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Optimisarr.Api.Library;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class ReplacementServiceTests : IDisposable
{
    [PosixFact]
    public async Task Rollback_and_recovery_keep_the_record_and_both_files_when_a_library_parent_is_linked()
    {
        var (original, output) = WriteFiles("movie.avi", "movie.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: false);
        var replaced = (await ReplaceAsync(id)).Replacement!;
        var moved = _dataDir + "-moved";
        Directory.Move(_dataDir, moved);
        Directory.CreateSymbolicLink(_dataDir, moved);

        var rollback = await RollbackAsync(replaced.Id);

        Assert.Equal(ReplacementResultKind.Deferred, rollback.Kind);
        Assert.Equal("VERIFIED", File.ReadAllText(Path.Combine(moved, "movie.mkv")));
        Assert.Equal("ORIGINAL", File.ReadAllText(replaced.QuarantinePath));
        await SetReplacementStatusAsync(replaced.Id, ReplacementStatus.RollbackPending);
        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(0, await NewService(db).RecoverPendingAsync(default));
        Assert.Equal(ReplacementStatus.RollbackPending, (await db.Replacements.SingleAsync()).Status);
        Assert.Equal("VERIFIED", File.ReadAllText(Path.Combine(moved, "movie.mkv")));
        Assert.Equal("ORIGINAL", File.ReadAllText(replaced.QuarantinePath));
    }

    [PosixFact]
    public async Task Replacement_refuses_an_existing_inventory_path_through_a_linked_directory()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var target = Path.Combine(outside, "movie.avi");
        File.WriteAllText(target, "ORIGINAL");
        var alias = Path.Combine(_dataDir, "alias");
        Directory.CreateSymbolicLink(alias, outside);
        var original = Path.Combine(alias, "movie.avi");
        var output = Path.Combine(_workDir, "movie.mkv");
        File.WriteAllText(output, "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: false);

        var result = await ReplaceAsync(id);

        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(target));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
        Assert.False(File.Exists(Path.Combine(outside, "movie.mkv")));
        await using var db = new OptimisarrDbContext(_options);
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [PosixFact]
    public async Task Replacement_rechecks_links_after_preparation_before_recording_or_moving()
    {
        var folder = Path.Combine(_dataDir, "folder");
        var renamed = Path.Combine(_root, "renamed");
        Directory.CreateDirectory(folder);
        var original = Path.Combine(folder, "movie.avi");
        File.WriteAllText(original, "ORIGINAL");
        var output = Path.Combine(_workDir, "movie.mkv");
        File.WriteAllText(output, "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: false);
        await SetCrossFilesystemReplacementAsync(false);
        var switched = false;

        await SetCrossFilesystemReplacementAsync(allowed: false);
        var result = await ReplaceAsync(id, canMoveAtomically: (_, _) =>
        {
            if (!switched)
            {
                Directory.Move(folder, renamed);
                Directory.CreateSymbolicLink(folder, renamed);
                switched = true;
            }
            return true;
        });

        Assert.True(switched);
        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(Path.Combine(renamed, "movie.avi")));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
        await using var db = new OptimisarrDbContext(_options);
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [Fact]
    public async Task A_shared_path_claim_prevents_replacement_even_with_a_different_inventory_id()
    {
        var (original, output) = WriteFiles("Claim.avi", "Claim.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        var claims = new FileOperationClaims();
        using var held = claims.TryAcquire(FileOperationClaims.Keys(999, original));
        await using var db = new OptimisarrDbContext(_options);
        var result = await NewService(db, coordinator: new ReplacementCoordinator(claims)).ReplaceAsync(id, default);
        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    [Fact]
    public async Task A_durable_dedupe_reservation_prevents_replacement_and_rollback()
    {
        var (original, output) = WriteFiles("Reserved.avi", "Reserved.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await using var db = new OptimisarrDbContext(_options);
        var actionId = Guid.NewGuid();
        db.DedupeActions.Add(new() { Id = actionId });
        var key = FileOperationClaims.Keys(999, original).Single(k => k.StartsWith("path:", StringComparison.Ordinal));
        db.DedupeFileClaims.Add(new() { ActionId = actionId, Key = key });
        await db.SaveChangesAsync();
        var service = NewService(db);
        Assert.Equal(ReplacementResultKind.Deferred, (await service.ReplaceAsync(id, default)).Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
        await db.DedupeFileClaims.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        var replaced = await service.ReplaceAsync(id, default);
        Assert.Equal(ReplacementResultKind.Success, replaced.Kind);
        db.DedupeFileClaims.Add(new() { ActionId = actionId, Key = key });
        await db.SaveChangesAsync();
        Assert.Equal(ReplacementResultKind.Deferred, (await service.RollbackAsync(replaced.Replacement!.Id, default)).Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(replaced.Replacement.QuarantinePath));
        Assert.Equal("VERIFIED", File.ReadAllText(replaced.Replacement.FinalPath));
    }

    [Theory]
    [InlineData(MediaType.Film, ".avi", ".mkv")]
    [InlineData(MediaType.Tv, ".avi", ".mkv")]
    [InlineData(MediaType.Music, ".wav", ".opus")]
    [InlineData(MediaType.Photo, ".png", ".webp")]
    [InlineData(MediaType.Other, ".avi", ".mkv")]
    public async Task Automatic_acceptance_checks_current_opt_in_and_keeps_a_rollback_for_every_library_type(
        MediaType type, string originalExtension, string outputExtension)
    {
        var (original, output) = WriteFiles("Auto" + originalExtension, "Auto" + outputExtension, "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, type, autoReplace: false);
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db);
        var disabled = await service.ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Deferred, disabled.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
        Assert.Empty(await db.Replacements.ToListAsync());
        await db.Libraries.ExecuteUpdateAsync(setters => setters.SetProperty(l => l.AutoReplace, true));
        var accepted = await service.ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Success, accepted.Kind);
        Assert.Equal(ReplacementStatus.Replaced, accepted.Replacement!.Status);
        Assert.Null(accepted.Replacement.PurgedAt);
        Assert.Equal("ORIGINAL", File.ReadAllText(accepted.Replacement.QuarantinePath));
        Assert.Equal("VERIFIED", File.ReadAllText(accepted.Replacement.FinalPath));
        var rolledBack = await service.RollbackAsync(accepted.Replacement.Id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Success, rolledBack.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
    }

    [Fact]
    public async Task Switching_auto_accept_off_after_a_job_loaded_the_library_keeps_both_files_untouched()
    {
        var (original, output) = WriteFiles("Switch.avi", "Switch.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        var cached = await db.Libraries.SingleAsync();
        Assert.True(cached.AutoReplace);
        await using (var changed = new OptimisarrDbContext(_options))
            await changed.Libraries.ExecuteUpdateAsync(setters => setters.SetProperty(l => l.AutoReplace, false));
        var result = await NewService(db).ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    [Fact]
    public async Task Switching_auto_accept_off_during_preparation_prevents_the_first_move()
    {
        var (original, output) = WriteFiles("Switch.avi", "Switch.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        await SetCrossFilesystemReplacementAsync(allowed: false);
        var result = await NewService(db, canMoveAtomically: (_, _) =>
        {
            using var changed = new OptimisarrDbContext(_options);
            changed.Libraries.ExecuteUpdate(setters => setters.SetProperty(l => l.AutoReplace, false));
            return true;
        }).ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Automatic_identity_refusal_never_authorises_failing_a_concurrently_changed_job(bool newerAttempt)
    {
        var (original, output) = WriteFiles("Race.avi", "Race.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        var row = await db.Jobs.FindAsync(id); row!.VerifiedSourceSha256 = null; await db.SaveChangesAsync();
        var changedOnce = false;
        await SetCrossFilesystemReplacementAsync(allowed: false);
        var result = await NewService(db, canMoveAtomically: (_, _) =>
        {
            if (!changedOnce)
            {
                changedOnce = true;
                using var changed = new OptimisarrDbContext(_options);
                changed.Jobs.Where(j => j.Id == id).ExecuteUpdate(setters => setters
                    .SetProperty(j => j.Status, newerAttempt ? JobStatus.Queued : JobStatus.Cancelled)
                    .SetProperty(j => j.ExecutionAttempt, j => newerAttempt ? j.ExecutionAttempt + 1 : j.ExecutionAttempt));
            }
            return true;
        }).ReplaceAutomaticallyAsync(id, default);
        Assert.Equal(ReplacementResultKind.Invalid, result.Kind); Assert.False(result.Permanent);
        Assert.Equal(newerAttempt ? JobStatus.Queued : JobStatus.Cancelled, (await db.Jobs.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original)); Assert.Equal("VERIFIED", File.ReadAllText(output));
    }


    [Fact]
    public async Task Automatic_identity_refusal_records_verification_failure_tracking_once()
    {
        var (original, output) = WriteFiles("Refused.avi", "Refused.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        var row = await db.Jobs.FindAsync(id); row!.VerifiedSourceSha256 = null; await db.SaveChangesAsync();
        var service = NewService(db);
        var result = await service.ReplaceAutomaticallyAsync(id, default);
        Assert.True(result.FailureAlreadyRecorded); Assert.True(result.Permanent);
        Assert.Equal(FailureCategory.Verification, (await db.Jobs.AsNoTracking().SingleAsync()).FailureCategory);
        Assert.Equal(1, (await db.MediaFiles.AsNoTracking().SingleAsync()).FailureCount);
        await service.ReplaceAutomaticallyAsync(id, default);
        Assert.Equal(1, (await db.MediaFiles.AsNoTracking().SingleAsync()).FailureCount);
    }

    [Fact]
    public async Task A_library_with_both_switches_on_does_not_replace_a_job_that_is_already_ready()
    {
        var (original, output) = WriteFiles("Both.avi", "Both.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        await db.Libraries.ExecuteUpdateAsync(setters => setters
            .SetProperty(library => library.MoveOnComplete, true)
            .SetProperty(library => library.TargetFolder, Path.Combine(_dataDir, "elsewhere")));

        var result = await NewService(db).ReplaceAutomaticallyAsync(id, CancellationToken.None);

        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    private async Task AttachLibraryAsync(int jobId, MediaType type, bool autoReplace)
    {
        await using var db = new OptimisarrDbContext(_options);
        var library = new Optimisarr.Data.Library { Name = "Auto acceptance", Path = _dataDir, MediaType = type, AutoReplace = autoReplace };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == jobId);
        job.LibraryId = library.Id;
        job.MediaFile!.LibraryId = library.Id;
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Automatic_acceptance_never_moves_files_without_a_passing_verdict(bool? passed)
    {
        var (original, output) = WriteFiles("Unchecked.avi", "Unchecked.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await using var db = new OptimisarrDbContext(_options);
        await db.Jobs.ExecuteUpdateAsync(setters => setters.SetProperty(j => j.VerificationPassed, passed));
        var result = await NewService(db).ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    [Fact]
    public async Task Automatic_acceptance_respects_dry_run_even_when_the_library_is_opted_in()
    {
        var (original, output) = WriteFiles("Dry.avi", "Dry.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: true);
        await SetDryRunModeAsync(true);
        await using var db = new OptimisarrDbContext(_options);
        var result = await NewService(db).ReplaceAutomaticallyAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    [Fact]
    public async Task Manual_replacement_remains_available_when_auto_accept_is_off()
    {
        var (original, output) = WriteFiles("Manual.avi", "Manual.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await AttachLibraryAsync(id, MediaType.Film, autoReplace: false);
        await using var db = new OptimisarrDbContext(_options);
        var result = await NewService(db).ReplaceAsync(id, CancellationToken.None);
        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(result.Replacement!.QuarantinePath));
        Assert.Equal("VERIFIED", File.ReadAllText(result.Replacement.FinalPath));
    }

    [Fact]
    public async Task Recovery_preserves_both_files_when_quarantine_identity_changed()
    {
        var (original, output) = WriteFiles("Recovery.avi", "Recovery.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(original, output, true);
        var final = Path.ChangeExtension(original, ".mkv");
        var quarantine = Path.Combine(_trashDir, "recovery", "Recovery.avi");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantine)!);
        File.Move(original, quarantine);
        File.Move(output, final);
        await SeedPendingReplacementAsync(jobId, original, final, quarantine);
        await File.WriteAllTextAsync(quarantine, "CORRUPT!");
        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(0, await NewService(db).RecoverPendingAsync(CancellationToken.None));
        Assert.Equal("NEW", await File.ReadAllTextAsync(final));
        Assert.Equal("CORRUPT!", await File.ReadAllTextAsync(quarantine));
        Assert.Equal(ReplacementStatus.Pending, (await db.Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Cancellation_after_quarantine_restores_original_and_removes_pending_intent()
    {
        var (original, output) = WriteFiles("Cancelled.avi", "Cancelled.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(original, output, true);
        using var cancellation = new CancellationTokenSource();
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db, moveFile: (source, destination) =>
        {
            var move = FileMover.Move(source, destination);
            if (source == original) cancellation.Cancel();
            return move;
        });
        var result = await service.ReplaceAsync(jobId, cancellation.Token);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(original));
        Assert.Equal("NEW", await File.ReadAllTextAsync(output));
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [Fact]
    public async Task Cancellation_after_output_move_restores_original_and_preserves_verified_output()
    {
        // Regression for #657: if a non-staged replacement is cancelled after Step 2 moves the
        // verified output into the library, rollback must return that output to /work instead of
        // deleting it so the operator can retry replacement without re-encoding.
        var (original, output) = WriteFiles("CancelledAfterMove.mkv", "CancelledAfterMove.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(original, output, true);
        using var cancellation = new CancellationTokenSource();
        await using (var db = new OptimisarrDbContext(_options))
        {
            var service = NewService(db, canMoveAtomically: (_, _) => false, moveFile: (source, destination) =>
            {
                var move = FileMover.Move(source, destination);
                if (source == output) cancellation.Cancel();
                return move;
            });
            var result = await service.ReplaceAsync(jobId, cancellation.Token);
            Assert.Equal(ReplacementResultKind.Failed, result.Kind);
            Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(original));
            Assert.Equal("NEW", await File.ReadAllTextAsync(output));
            Assert.Empty(await db.Replacements.ToListAsync());
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.ReadyToReplace, job.Status);
            Assert.Equal(output, job.WorkOutputPath);
        }

        // With the verified output returned to /work, a subsequent replacement succeeds directly.
        var retry = await ReplaceAsync(jobId);
        Assert.Equal(ReplacementResultKind.Success, retry.Kind);
        Assert.Equal("NEW", await File.ReadAllTextAsync(original));
    }

    [Fact]
    public async Task Cancellation_after_different_extension_output_move_restores_original_and_preserves_verified_output()
    {
        var (original, output) = WriteFiles("CancelledContainer.avi", "CancelledContainer.mkv", "ORIGINAL", "NEW");
        var finalPath = Path.Combine(_dataDir, "CancelledContainer.mkv");
        var jobId = await SeedReadyJobAsync(original, output, true);
        using var cancellation = new CancellationTokenSource();
        await using (var db = new OptimisarrDbContext(_options))
        {
            var service = NewService(db, canMoveAtomically: (_, _) => false, moveFile: (source, destination) =>
            {
                var move = FileMover.Move(source, destination);
                if (source == output) cancellation.Cancel();
                return move;
            });
            var result = await service.ReplaceAsync(jobId, cancellation.Token);
            Assert.Equal(ReplacementResultKind.Failed, result.Kind);
            Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(original));
            Assert.False(File.Exists(finalPath));
            Assert.Equal("NEW", await File.ReadAllTextAsync(output));
            Assert.Empty(await db.Replacements.ToListAsync());
            var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.ReadyToReplace, job.Status);
            Assert.Equal(output, job.WorkOutputPath);
        }

        var retry = await ReplaceAsync(jobId);
        Assert.Equal(ReplacementResultKind.Success, retry.Kind);
        Assert.False(File.Exists(original));
        Assert.Equal("NEW", await File.ReadAllTextAsync(finalPath));
    }

    [Fact]
    public async Task Rollback_marks_job_failed_when_verified_output_cannot_be_returned_to_work()
    {
        // If /work becomes unavailable while rolling back Step 2, restoring the original still takes
        // priority, and the job must move out of ReadyToReplace into Failed instead of stranding.
        var (original, output) = WriteFiles("LostOutput.mkv", "LostOutput.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(original, output, true);
        using var cancellation = new CancellationTokenSource();
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db, canMoveAtomically: (_, _) => false, moveFile: (source, destination) =>
        {
            var move = FileMover.Move(source, destination);
            if (source == output)
            {
                // Replace the empty parent folder with a file so moving the output back to /work fails.
                Directory.Delete(Path.GetDirectoryName(output)!, recursive: false);
                File.WriteAllText(Path.GetDirectoryName(output)!, "blocker");
                cancellation.Cancel();
            }
            return move;
        });

        var result = await service.ReplaceAsync(jobId, cancellation.Token);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.True(result.Permanent);
        Assert.True(result.FailureAlreadyRecorded);
        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(original));
        Assert.Empty(await db.Replacements.ToListAsync());
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.WorkOutputPath);
        Assert.True(job.VerificationPassed);
        Assert.Equal(FailureCategory.SourceMissing, job.FailureCategory);
    }

    [Fact]
    public async Task Recovery_replaces_truncated_work_output_with_intact_placed_output_after_interrupted_rollback()
    {
        // Simulates SIGKILL mid-copy while returning a verified output to /work: QuarantinePath holds
        // the original, FinalPath holds the full verified output, and workOutputPath holds a truncated copy.
        var (originalPath, outputPath) = WriteFiles("InterruptedCopy.avi", "InterruptedCopy.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var finalPath = Path.Combine(_dataDir, "InterruptedCopy.mkv");
        var quarantinePath = Path.Combine(_trashDir, "pending-copy", "InterruptedCopy.avi");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantinePath)!);
        File.Move(originalPath, quarantinePath);
        File.Copy(outputPath, finalPath);
        File.WriteAllText(outputPath, "N"); // truncated partial copy in /work
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, quarantinePath);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(originalPath));
        Assert.False(File.Exists(finalPath));
        Assert.False(File.Exists(quarantinePath));
        Assert.Equal("NEW", await File.ReadAllTextAsync(outputPath));
        Assert.Empty(await db.Replacements.ToListAsync());
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.ReadyToReplace, job.Status);
        Assert.Equal(outputPath, job.WorkOutputPath);
    }

    [Fact]
    public async Task Recovery_clears_pending_and_staged_partial_when_crash_before_quarantine_loses_ephemeral_work_output()
    {
        // Simulates a crash/reboot during Step 0 staging with /work on tmpfs (wiped on reboot):
        // the original never moved, QuarantinePath does not exist, workOutputPath is gone, and a
        // leftover .optimisarr-incoming-<jobId>.partial sits in the library.
        var (originalPath, outputPath) = WriteFiles("TmpfsCrash.avi", "TmpfsCrash.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var finalPath = Path.Combine(_dataDir, "TmpfsCrash.mkv");
        var staged = ReplacementService.StagingPathFor(finalPath, jobId);
        File.WriteAllText(staged, "PARTIAL");
        File.Delete(outputPath); // tmpfs wiped on reboot
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, Path.Combine(_trashDir, "never-created", "TmpfsCrash.avi"));

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", await File.ReadAllTextAsync(originalPath));
        Assert.False(File.Exists(staged));
        Assert.Empty(await db.Replacements.ToListAsync());
        var job = await db.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.WorkOutputPath);
        Assert.True(job.VerificationPassed);
        Assert.Equal(FailureCategory.SourceMissing, job.FailureCategory);
    }

    [Fact]
    public async Task Accept_below_target_clears_missing_work_output_path()
    {
        var (original, output) = WriteFiles("MissingBelow.avi", "MissingBelow.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        File.Delete(output);

        var result = await AcceptAsync(id, attempt);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.True(result.Permanent);
        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.SingleAsync(j => j.Id == id);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.WorkOutputPath);
    }

    [PosixFact]
    public async Task Cross_device_staging_runs_with_real_CanMoveAtomically_and_keeps_work_output_until_commit()
    {
        const string memory = "/dev/shm";
        if (!Directory.Exists(memory) || DeviceOf(memory) == DeviceOf(_dataDir)) return;
        var crossWorkDir = Path.Combine(memory, "optimisarr-stage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(crossWorkDir);
        try
        {
            var originalPath = Path.Combine(_dataDir, "CrossStage.mkv");
            var outputPath = Path.Combine(crossWorkDir, "CrossStage.mkv");
            File.WriteAllText(originalPath, "ORIGINAL");
            File.WriteAllText(outputPath, "NEW");
            var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
            var staged = ReplacementService.StagingPathFor(originalPath, jobId);
            var moves = new List<(string From, string To)>();
            await SetCrossFilesystemReplacementAsync(allowed: true);

            // Do NOT mock canMoveAtomically: exercise real FileMover.CanMoveAtomically end to end.
            var result = await ReplaceAsync(jobId, moveFile: (from, to) =>
            {
                moves.Add((from, to));
                return FileMover.Move(from, to);
            });

            Assert.Equal(ReplacementResultKind.Success, result.Kind);
            Assert.Equal((staged, originalPath), moves[1]);
            Assert.Equal("NEW", await File.ReadAllTextAsync(originalPath));
            Assert.False(File.Exists(staged));
            Assert.False(File.Exists(outputPath));
            Assert.True(result.Replacement!.CrossFilesystem);
        }
        finally { Directory.Delete(crossWorkDir, recursive: true); }
    }

    private static string? DeviceOf(string path) =>
        Optimisarr.Api.Library.ExactFileIdentity.Read(path)?.Split(':') is ["linux", var major, var minor, _]
            ? $"{major}:{minor}"
            : null;

    [Fact]
    public async Task ReviewRegression_candidate_changed_after_verification_is_refused()
    {
        var (original, output) = WriteFiles("Review.avi", "Review.mkv", "ORIGINAL-DATA", "VERIFIED!");
        var id = await SeedReadyJobAsync(original, output, true);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var worker = new Worker { Name = "Review", OperatingSystem = "linux", Architecture = "x64" };
            db.Workers.Add(worker);
            await db.SaveChangesAsync();
            db.JobLeases.Add(new JobLease
            {
                Id = Guid.NewGuid(), JobId = id, WorkerId = worker.Id,
                State = Optimisarr.Core.Workers.LeaseState.Completed,
                DeliveredSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("VERIFIED!"))).ToLowerInvariant()
            });
            await db.SaveChangesAsync();
        }
        File.WriteAllText(output, "CORRUPT!!"); // Same length, different bytes after verification.
        var result = await ReplaceAsync(id);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL-DATA", File.ReadAllText(original));
        Assert.Equal("CORRUPT!!", File.ReadAllText(output));
        Assert.False(Directory.Exists(_trashDir) && Directory.EnumerateFiles(_trashDir, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task ReviewRegression_source_changed_after_verification_is_refused()
    {
        var (original, output) = WriteFiles("Review.avi", "Review.mkv", "ORIGINAL-DATA", "VERIFIED!");
        var id = await SeedReadyJobAsync(original, output, true);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var job = await db.Jobs.FindAsync(id);
            job!.SourceSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("ORIGINAL-DATA"))).ToLowerInvariant();
            await db.SaveChangesAsync();
        }
        File.WriteAllText(original, "UPGRADED-DATA");
        var result = await ReplaceAsync(id);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("UPGRADED-DATA", File.ReadAllText(original));
        Assert.Equal("VERIFIED!", File.ReadAllText(output));
    }

    [Theory]
    [InlineData(".avi")]
    [InlineData(".mkv")]
    public async Task Replacement_preserves_a_new_file_that_appears_after_quarantine(string sourceExtension)
    {
        var (original, output) = WriteFiles("Review" + sourceExtension, "Review.mkv", "ORIGINAL", "VERIFIED");
        var jobId = await SeedReadyJobAsync(original, output, true);
        var result = await ReplaceAsync(jobId, moveFile: (source, destination) =>
        {
            var moved = FileMover.Move(source, destination);
            if (source == original) File.WriteAllText(original, "NEW-EXTERNAL-SOURCE");
            return moved;
        });
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("NEW-EXTERNAL-SOURCE", File.ReadAllText(original));
        await using var db = new OptimisarrDbContext(_options);
        var pending = await db.Replacements.SingleAsync();
        Assert.Equal(ReplacementStatus.Pending, pending.Status);
        Assert.Equal("ORIGINAL", File.ReadAllText(pending.QuarantinePath));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    [Fact]
    public async Task Replacement_refuses_historical_ready_outputs_without_hash_identity()
    {
        var (original, output) = WriteFiles("Review.avi", "Review.mkv", "ORIGINAL", "VERIFIED");
        var id = await SeedReadyJobAsync(original, output, true);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var row = await db.Jobs.FindAsync(id);
            row!.VerificationReportJson = "{\"checks\":[{\"name\":\"Decode health\",\"outcome\":\"Passed\",\"detail\":\"Passed\"}]}";
            row.VerifiedSourceSha256 = null;
            row.VerifiedOutputSha256 = null;
            await db.SaveChangesAsync();
        }
        await using (var captureDb = new OptimisarrDbContext(_options))
            await new Optimisarr.Api.Diagnostics.DiagnosticCaptureStore(captureDb).StartAsync(1, null, false, DateTimeOffset.UtcNow, default);
        var result = await ReplaceAsync(id);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.True(result.Permanent);
        Assert.Contains("fresh verified attempt", result.Message);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var failed = await db.Jobs.FindAsync(id);
            Assert.Equal(JobStatus.Failed, failed!.Status);
            Assert.False(failed.VerificationPassed);
            Assert.Contains("File identity", failed.VerificationReportJson);
            Assert.Contains("Decode health", failed.VerificationReportJson);
            Assert.Equal("Failure.Verification", (await db.DiagnosticEvents.SingleAsync()).ReasonCode);
            Assert.True((await db.DiagnosticCaptureSessions.SingleAsync()).HasFailure);
        }
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("VERIFIED", File.ReadAllText(output));
    }

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;
    private readonly string _root;
    private readonly string _dataDir;
    private readonly string _workDir;
    private readonly string _trashDir;

    public ReplacementServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=True");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(_connection).Options;
        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();

        _root = Path.Combine(Path.GetTempPath(), "optimisarr-tests", Guid.NewGuid().ToString("N"));
        _dataDir = Path.Combine(_root, "data");
        _workDir = Path.Combine(_root, "work");
        _trashDir = Path.Combine(_root, "trash");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workDir);
    }

    [Fact]
    public async Task Replace_quarantines_the_original_and_puts_the_verified_output_in_place()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL-DATA", "NEW-SMALLER");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);

        var finalPath = Path.Combine(_dataDir, "Movie.mkv");
        Assert.True(File.Exists(finalPath));
        Assert.Equal("NEW-SMALLER", File.ReadAllText(finalPath));
        Assert.False(File.Exists(originalPath));   // original moved out of place
        Assert.False(File.Exists(outputPath));     // output moved out of the work dir

        var replacement = result.Replacement!;
        Assert.True(File.Exists(replacement.QuarantinePath));
        Assert.Equal("ORIGINAL-DATA", File.ReadAllText(replacement.QuarantinePath));
        Assert.Equal(ReplacementStatus.Replaced, replacement.Status);

        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobStatus.Completed, job.Status);
        var media = await db.MediaFiles.SingleAsync();
        Assert.Equal(finalPath, media.Path);
        Assert.Equal("NEW-SMALLER".Length, media.SizeBytes);
    }

    // Across filesystems the slow copy happens while the original is still in place, so the
    // library path is empty only for the instant of two renames (Plex and Sonarr never see it missing).

    [Fact]
    public async Task Across_filesystems_the_output_is_staged_beside_the_original_before_it_moves()
    {
        var (originalPath, outputPath) = WriteFiles("Staged.mkv", "Staged.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var staged = ReplacementService.StagingPathFor(originalPath, jobId);
        var moves = new List<(string From, string To)>();
        string? stagedAtQuarantine = null;
        await SetCrossFilesystemReplacementAsync(allowed: true);

        var result = await ReplaceAsync(jobId,
            canMoveAtomically: (from, to) => string.Equals(from, to, StringComparison.Ordinal),
            moveFile: (from, to) =>
            {
                if (moves.Count == 0) stagedAtQuarantine = File.Exists(staged) ? File.ReadAllText(staged) : null;
                moves.Add((from, to));
                return FileMover.Move(from, to);
            });

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal("NEW", stagedAtQuarantine);
        Assert.Equal(originalPath, moves[0].From);
        Assert.Equal((staged, originalPath), moves[1]);
        Assert.Equal("NEW", File.ReadAllText(originalPath));
        Assert.False(File.Exists(staged));
        Assert.False(File.Exists(outputPath));
        Assert.True(result.Replacement!.CrossFilesystem);
        Assert.StartsWith(".", Path.GetFileName(staged)); // hidden from Plex, Sonarr and the library scan
    }

    [Fact]
    public async Task A_failure_before_the_swap_removes_the_staged_copy_and_keeps_the_output()
    {
        var (originalPath, outputPath) = WriteFiles("Busy.mkv", "Busy.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var staged = ReplacementService.StagingPathFor(originalPath, jobId);
        await SetCrossFilesystemReplacementAsync(allowed: true);

        var result = await ReplaceAsync(jobId,
            canMoveAtomically: (from, to) => string.Equals(from, to, StringComparison.Ordinal),
            moveFile: (_, _) => throw new IOException("disk busy"));

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task A_staged_replacement_keeps_the_work_output_when_final_verification_fails_after_swap()
    {
        var (originalPath, outputPath) = WriteFiles("CorruptSwap.mkv", "CorruptSwap.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var staged = ReplacementService.StagingPathFor(originalPath, jobId);
        await SetCrossFilesystemReplacementAsync(allowed: true);
        var moves = 0;

        var result = await ReplaceAsync(jobId,
            canMoveAtomically: (from, to) => string.Equals(from, to, StringComparison.Ordinal),
            moveFile: (from, to) =>
            {
                moves++;
                var moved = FileMover.Move(from, to);
                // Corrupt the placed file right after Step 2 so Step 3 fails and rolls back.
                if (moves == 2) File.WriteAllText(to, "BAD");
                return moved;
            });

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task A_staged_replacement_refuses_to_place_output_if_the_original_changed_at_quarantine()
    {
        var (originalPath, outputPath) = WriteFiles("Upgraded.mkv", "Upgraded.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var staged = ReplacementService.StagingPathFor(originalPath, jobId);
        await SetCrossFilesystemReplacementAsync(allowed: true);
        var moves = new List<(string From, string To)>();

        var result = await ReplaceAsync(jobId,
            canMoveAtomically: (from, to) => string.Equals(from, to, StringComparison.Ordinal),
            moveFile: (from, to) =>
            {
                moves.Add((from, to));
                if (moves.Count == 1)
                {
                    // Simulate an external upgrade arriving right at the quarantine boundary.
                    // Move the guarded handle aside and place a fresh file at `to` so this works
                    // on Windows too (where OpenGuard holds FileShare.Read | FileShare.Delete).
                    File.Move(from, from + ".moved");
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.WriteAllText(to, "UPGRADED-BY-SONARR");
                    return new FileMoveResult(CrossFilesystem: false);
                }
                return FileMover.Move(from, to);
            });

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        // Step 2 must NEVER have run, so the stale output is never placed at originalPath.
        Assert.Single(moves);
        Assert.False(File.Exists(originalPath));
        Assert.Equal("UPGRADED-BY-SONARR", File.ReadAllText(moves[0].To));
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task Without_same_directory_atomic_rename_nothing_is_staged_to_avoid_double_copy()
    {
        var (originalPath, outputPath) = WriteFiles("NoAtomic.mkv", "NoAtomic.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var moves = new List<(string From, string To)>();
        await SetCrossFilesystemReplacementAsync(allowed: true);

        var result = await ReplaceAsync(jobId, canMoveAtomically: (_, _) => false, moveFile: (from, to) =>
        {
            moves.Add((from, to));
            return FileMover.Move(from, to);
        });

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal((outputPath, originalPath), moves[1]);
    }

    [Fact]
    public async Task Without_a_filesystem_boundary_nothing_is_staged()
    {
        var (originalPath, outputPath) = WriteFiles("Same.mkv", "Same.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var moves = new List<(string From, string To)>();
        await SetCrossFilesystemReplacementAsync(allowed: true);

        var result = await ReplaceAsync(jobId, canMoveAtomically: (_, _) => true, moveFile: (from, to) =>
        {
            moves.Add((from, to));
            return FileMover.Move(from, to);
        });

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal((outputPath, originalPath), moves[1]);
    }

    [Fact]
    public async Task Recovery_discards_a_staged_copy_left_by_an_interrupted_replacement()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var finalPath = Path.Combine(_dataDir, "Movie.mkv");
        var staged = ReplacementService.StagingPathFor(finalPath, jobId);
        File.WriteAllText(staged, "NE"); // the copy was cut short
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, Path.Combine(_trashDir, "pending-job", "Movie.avi"));

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task Replace_ready_replaces_every_verified_ready_job_and_skips_unverified_jobs()
    {
        var (firstOriginal, firstOutput) = WriteFiles("First.avi", "First.mkv", "FIRST-ORIGINAL", "FIRST-NEW");
        var (secondOriginal, secondOutput) = WriteFiles("Second.avi", "Second.mkv", "SECOND-ORIGINAL", "SECOND-NEW");
        var (unverifiedOriginal, unverifiedOutput) = WriteFiles("Unverified.avi", "Unverified.mkv", "UNVERIFIED-ORIGINAL", "UNVERIFIED-NEW");
        await SeedReadyJobAsync(firstOriginal, firstOutput, verificationPassed: true);
        await SeedReadyJobAsync(secondOriginal, secondOutput, verificationPassed: true);
        await SeedReadyJobAsync(unverifiedOriginal, unverifiedOutput, verificationPassed: false);

        await using var db = new OptimisarrDbContext(_options);
        var result = await NewService(db).ReplaceReadyAsync(CancellationToken.None);

        Assert.Equal(2, result.Attempted);
        Assert.Equal(2, result.Replaced);
        Assert.Empty(result.Failures);
        Assert.Equal("FIRST-NEW", File.ReadAllText(Path.Combine(_dataDir, "First.mkv")));
        Assert.Equal("SECOND-NEW", File.ReadAllText(Path.Combine(_dataDir, "Second.mkv")));
        Assert.Equal("UNVERIFIED-ORIGINAL", File.ReadAllText(unverifiedOriginal));
        Assert.Equal("UNVERIFIED-NEW", File.ReadAllText(unverifiedOutput));
    }

    [Fact]
    public async Task Replace_ready_continues_after_a_job_cannot_be_replaced()
    {
        var (missingOriginal, missingOutput) = WriteFiles("Missing.avi", "Missing.mkv", "MISSING-ORIGINAL", "MISSING-NEW");
        var failedJobId = await SeedReadyJobAsync(missingOriginal, missingOutput, verificationPassed: true);
        File.Delete(missingOutput);
        var (goodOriginal, goodOutput) = WriteFiles("Good.avi", "Good.mkv", "GOOD-ORIGINAL", "GOOD-NEW");
        await SeedReadyJobAsync(goodOriginal, goodOutput, verificationPassed: true);

        await using var db = new OptimisarrDbContext(_options);
        var result = await NewService(db).ReplaceReadyAsync(CancellationToken.None);

        Assert.Equal(2, result.Attempted);
        Assert.Equal(1, result.Replaced);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(failedJobId, failure.JobId);
        Assert.Equal("GOOD-NEW", File.ReadAllText(Path.Combine(_dataDir, "Good.mkv")));
        Assert.Equal("MISSING-ORIGINAL", File.ReadAllText(missingOriginal));
    }

    [Fact]
    public async Task Replace_ready_continues_after_an_unexpected_job_exception()
    {
        var (failingOriginal, failingOutput) = WriteFiles("Failing.avi", "Failing.mkv", "FAILING-ORIGINAL", "FAILING-NEW");
        var failedJobId = await SeedReadyJobAsync(failingOriginal, failingOutput, verificationPassed: true);
        var (goodOriginal, goodOutput) = WriteFiles("AfterException.avi", "AfterException.mkv", "GOOD-ORIGINAL", "GOOD-NEW");
        await SeedReadyJobAsync(goodOriginal, goodOutput, verificationPassed: true);
        var moveProbeCalls = 0;

        await using var db = new OptimisarrDbContext(_options);
        await SetCrossFilesystemReplacementAsync(allowed: false);
        var service = NewService(
            db,
            canMoveAtomically: (_, _) =>
            {
                if (Interlocked.Increment(ref moveProbeCalls) == 1)
                {
                    throw new IOException("Atomic move probe failed unexpectedly.");
                }

                return true;
            });
        var result = await service.ReplaceReadyAsync(CancellationToken.None);

        Assert.Equal(2, result.Attempted);
        Assert.Equal(1, result.Replaced);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(failedJobId, failure.JobId);
        Assert.Equal("GOOD-NEW", File.ReadAllText(Path.Combine(_dataDir, "AfterException.mkv")));
        Assert.Equal("FAILING-ORIGINAL", File.ReadAllText(failingOriginal));
    }

    [Fact]
    public async Task Replace_handles_an_unchanged_container_by_replacing_in_place()
    {
        var (originalPath, outputPath) = WriteFiles("Show.mkv", "Show.mkv", "OLD", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal(originalPath, result.Replacement!.FinalPath);
        Assert.Equal("NEW", File.ReadAllText(originalPath));
        Assert.Equal("OLD", File.ReadAllText(result.Replacement.QuarantinePath));
    }

    [Fact]
    public async Task Replace_fails_safely_when_a_different_file_already_occupies_the_destination()
    {
        // photo.tif optimises to photo.webp, but a photo.webp (from another source, e.g.
        // photo.bmp) already sits there. Replacing must not overwrite that different file.
        var (originalPath, outputPath) = WriteFiles("photo.tif", "photo.webp", "ORIGINAL-TIF", "NEW-FROM-TIF");
        var occupied = Path.Combine(_dataDir, "photo.webp");
        File.WriteAllText(occupied, "ALREADY-OPTIMISED-BMP");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Contains("collide", result.Message);
        // The occupant will never disappear on its own, so retrying every reconcile cycle would
        // loop forever; the failure is permanent so the dispatcher can fail the job once.
        Assert.True(result.Permanent);
        // The original is untouched (never quarantined) and the occupant is intact.
        Assert.True(File.Exists(originalPath));
        Assert.Equal("ORIGINAL-TIF", File.ReadAllText(originalPath));
        Assert.Equal("ALREADY-OPTIMISED-BMP", File.ReadAllText(occupied));
        Assert.Equal("NEW-FROM-TIF", File.ReadAllText(outputPath));   // verified output retained
        Assert.Empty(new OptimisarrDbContext(_options).Replacements);
    }

    // --- An inventory row can already hold the path a replacement or rollback commits (#589) ---

    [Fact]
    public async Task Replace_defers_before_quarantine_when_another_inventory_row_records_the_destination()
    {
        // Movie.mkv vanished from disk, but its row still owns the destination until the next scan.
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var occupantId = await SeedInventoryRowAsync(Path.Combine(_dataDir, "Movie.mkv"), withHistory: true);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Deferred, result.Kind);
        Assert.False(result.Permanent);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(Path.Combine(_dataDir, "Movie.mkv")));
        await using var db = new OptimisarrDbContext(_options);
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal(Path.Combine(_dataDir, "Movie.mkv"), (await db.MediaFiles.SingleAsync(f => f.Id == occupantId)).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacement_of_a_video_with_known_cover_art_requires_passing_artwork_evidence(bool checkedArtwork)
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        await using (var db = new OptimisarrDbContext(_options))
        {
            var job = await db.Jobs.Include(row => row.MediaFile).SingleAsync(row => row.Id == jobId);
            job.MediaFile!.MediaKind = MediaKind.Video;
            job.MediaFile.AttachedPictureCount = 1;
            job.VerificationReportJson = checkedArtwork
                ? """{"checks":[{"name":"Embedded artwork","outcome":"Passed","detail":"Kept a cover."}]}"""
                : """{"checks":[{"name":"Decode health","outcome":"Passed","detail":"Decoded."}]}""";
            await db.SaveChangesAsync();
        }

        var result = await ReplaceAsync(jobId);

        if (checkedArtwork)
        {
            Assert.Equal(ReplacementResultKind.Success, result.Kind);
        }
        else
        {
            Assert.Equal(ReplacementResultKind.Failed, result.Kind);
            Assert.True(result.FailureAlreadyRecorded);
            Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
            Assert.Equal("NEW", File.ReadAllText(outputPath));
            await using var db = new OptimisarrDbContext(_options);
            Assert.Equal(JobStatus.Failed, (await db.Jobs.SingleAsync()).Status);
            Assert.Empty(await db.Replacements.ToListAsync());
        }
    }

    [Fact]
    public async Task Replace_commits_when_a_scan_records_the_placed_output_before_the_replacement_does()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var finalPath = Path.Combine(_dataDir, "Movie.mkv");

        var commands = new InventoryClaimCommands();
        var options = new DbContextOptionsBuilder<OptimisarrDbContext>(_options).AddInterceptors(commands).Options;
        await using var db = new OptimisarrDbContext(options);
        var result = await NewService(db, moveFile: (source, destination) =>
        {
            var moved = FileMover.Move(source, destination);
            if (destination == finalPath)
                SeedInventoryRowAsync(finalPath, withHistory: false).GetAwaiter().GetResult();
            return moved;
        }).ReplaceAsync(jobId, CancellationToken.None);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal("NEW", File.ReadAllText(finalPath));
        var row = await db.MediaFiles.SingleAsync();
        Assert.Equal(finalPath, row.Path);
        Assert.Equal(result.Replacement!.MediaFileId, row.Id);
        Assert.NotNull(commands.HistoryLookup);
        Assert.Same(commands.HistoryLookup, commands.DuplicateRemoval);
    }

    private sealed class InventoryClaimCommands : DbCommandInterceptor
    {
        public DbTransaction? HistoryLookup { get; private set; }
        public DbTransaction? DuplicateRemoval { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"DedupeActionFiles\"", StringComparison.Ordinal)
                && command.CommandText.Contains("FROM \"MediaFiles\"", StringComparison.Ordinal))
                HistoryLookup = command.Transaction;
            if (command.CommandText.Contains("DELETE FROM \"MediaFiles\"", StringComparison.Ordinal))
                DuplicateRemoval = command.Transaction;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Recovery_finalizes_a_replacement_whose_placed_output_a_scan_recorded_as_a_new_row()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var (quarantinePath, finalPath) = MoveAsIfCrashedBeforeCommit(originalPath, outputPath);
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, quarantinePath);
        await SeedInventoryRowAsync(finalPath, withHistory: false);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal(ReplacementStatus.Replaced, (await db.Replacements.SingleAsync()).Status);
        Assert.Equal("NEW", File.ReadAllText(finalPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(quarantinePath));
        var row = await db.MediaFiles.SingleAsync();
        Assert.Equal(finalPath, row.Path);
        Assert.Equal(JobStatus.Completed, (await db.Jobs.SingleAsync()).Status);
    }

    [Fact]
    public async Task Recovery_restores_the_original_when_a_row_with_history_holds_the_destination()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var (quarantinePath, finalPath) = MoveAsIfCrashedBeforeCommit(originalPath, outputPath);
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, quarantinePath);
        var occupantId = await SeedInventoryRowAsync(finalPath, withHistory: true);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.False(File.Exists(quarantinePath));
        Assert.Empty(await db.Replacements.ToListAsync());
        Assert.Equal(originalPath, (await db.MediaFiles.SingleAsync(f => f.Id != occupantId)).Path);
        Assert.Equal(finalPath, (await db.MediaFiles.SingleAsync(f => f.Id == occupantId)).Path);
    }

    [Fact]
    public async Task Recovery_keeps_starting_when_one_pending_record_cannot_be_committed()
    {
        var (firstOriginal, firstOutput) = WriteFiles("First.avi", "First.mkv", "ORIGINAL", "NEW");
        var firstJob = await SeedReadyJobAsync(firstOriginal, firstOutput, verificationPassed: true);
        var (firstQuarantine, firstFinal) = MoveAsIfCrashedBeforeCommit(firstOriginal, firstOutput);
        await SeedPendingReplacementAsync(firstJob, firstOriginal, firstFinal, firstQuarantine);
        var (secondOriginal, secondOutput) = WriteFiles("Second.avi", "Second.mkv", "ORIGINAL", "NEW");
        var secondJob = await SeedReadyJobAsync(secondOriginal, secondOutput, verificationPassed: true);
        var (secondQuarantine, secondFinal) = MoveAsIfCrashedBeforeCommit(secondOriginal, secondOutput);
        await SeedPendingReplacementAsync(secondJob, secondOriginal, secondFinal, secondQuarantine);
        await using (var command = _connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER refuse_first BEFORE UPDATE ON Replacements WHEN OLD.JobId = "
                + firstJob + " BEGIN SELECT RAISE(ABORT, 'simulated commit failure'); END;";
            await command.ExecuteNonQueryAsync();
        }

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        await using var check = new OptimisarrDbContext(_options);
        Assert.Equal(ReplacementStatus.Pending, (await check.Replacements.SingleAsync(r => r.JobId == firstJob)).Status);
        Assert.Equal(ReplacementStatus.Replaced, (await check.Replacements.SingleAsync(r => r.JobId == secondJob)).Status);
        Assert.Equal(firstOriginal, (await check.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == firstJob)).MediaFile!.Path);
        Assert.Equal("ORIGINAL", File.ReadAllText(firstQuarantine));
        Assert.Equal("NEW", File.ReadAllText(firstFinal));
    }

    [Fact]
    public async Task Rollback_commits_when_a_scan_records_the_restored_original_before_the_rollback_does()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replacement = (await ReplaceAsync(jobId)).Replacement!;

        var result = await RollbackAsync(replacement.Id, (source, destination) =>
        {
            var moved = FileMover.Move(source, destination);
            if (destination == originalPath)
                SeedInventoryRowAsync(originalPath, withHistory: false).GetAwaiter().GetResult();
            return moved;
        });

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        await using var db = new OptimisarrDbContext(_options);
        var row = await db.MediaFiles.SingleAsync();
        Assert.Equal(originalPath, row.Path);
        Assert.Equal(replacement.MediaFileId, row.Id);
    }

    private (string QuarantinePath, string FinalPath) MoveAsIfCrashedBeforeCommit(string originalPath, string outputPath)
    {
        var quarantinePath = Path.Combine(_trashDir, "pending-" + Path.GetFileName(originalPath), Path.GetFileName(originalPath));
        var finalPath = Path.Combine(_dataDir, Path.GetFileName(outputPath));
        Directory.CreateDirectory(Path.GetDirectoryName(quarantinePath)!);
        File.Move(originalPath, quarantinePath);
        File.Move(outputPath, finalPath);
        return (quarantinePath, finalPath);
    }

    private async Task<int> SeedInventoryRowAsync(string path, bool withHistory)
    {
        await using var db = new OptimisarrDbContext(_options);
        var media = new MediaFile
        {
            Path = path,
            RelativePath = Path.GetFileName(path),
            SizeBytes = 1,
            Status = MediaFileStatus.Discovered
        };
        db.MediaFiles.Add(media);
        await db.SaveChangesAsync();
        if (withHistory)
        {
            db.Jobs.Add(new Job { MediaFileId = media.Id, Status = JobStatus.Completed });
            await db.SaveChangesAsync();
        }
        return media.Id;
    }

    [Fact]
    public async Task Replace_refuses_a_job_that_has_not_passed_verification()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: false);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Contains("has not passed verification", result.Message);
        Assert.True(File.Exists(originalPath));         // nothing touched
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Empty(new OptimisarrDbContext(_options).Replacements);
    }

    [Fact]
    public async Task Replace_refuses_while_dry_run_mode_is_enabled()
    {
        await SetDryRunModeAsync(true);
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Contains("Dry-run", result.Message);
        Assert.True(File.Exists(originalPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.True(File.Exists(outputPath));
        Assert.Empty(new OptimisarrDbContext(_options).Replacements);
    }

    [Fact]
    public async Task Replace_refuses_cross_filesystem_moves_when_policy_disallows_them()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        await SetCrossFilesystemReplacementAsync(allowed: false);
        var result = await ReplaceAsync(jobId, canMoveAtomically: (_, _) => false);

        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Contains("cross-filesystem", result.Message);
        Assert.True(File.Exists(originalPath));
        Assert.True(File.Exists(outputPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
    }

    [Fact]
    public async Task Replace_allows_cross_filesystem_moves_when_policy_allows_them()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        await SetCrossFilesystemReplacementAsync(allowed: true);

        var result = await ReplaceAsync(jobId, canMoveAtomically: (_, _) => false);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.False(File.Exists(originalPath));
        Assert.Equal("NEW", File.ReadAllText(result.Replacement!.FinalPath));
    }

    [Fact]
    public async Task Rollback_restores_the_original_and_removes_the_replacement_output()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL-DATA", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var finalPath = replaced.Replacement!.FinalPath;

        var result = await RollbackAsync(replaced.Replacement.Id);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.True(File.Exists(originalPath));
        Assert.Equal("ORIGINAL-DATA", File.ReadAllText(originalPath));
        Assert.False(File.Exists(finalPath));   // the transcoded output is gone

        await using var db = new OptimisarrDbContext(_options);
        var replacement = await db.Replacements.SingleAsync();
        Assert.Equal(ReplacementStatus.RolledBack, replacement.Status);
        Assert.NotNull(replacement.RolledBackAt);
        var media = await db.MediaFiles.SingleAsync();
        Assert.Equal(originalPath, media.Path);
        Assert.Equal("ORIGINAL-DATA".Length, media.SizeBytes);
    }

    [Fact]
    public async Task Replace_accrues_the_lifetime_tally_and_rollback_reverses_it()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL-DATA", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var replaced = await ReplaceAsync(jobId);
        var afterReplace = await ReadLifetimeAsync();

        Assert.Equal(1, afterReplace.FilesOptimised);
        Assert.Equal("ORIGINAL-DATA".Length, afterReplace.OriginalBytes);
        Assert.Equal("NEW".Length, afterReplace.OptimisedBytes);

        await RollbackAsync(replaced.Replacement!.Id);
        var afterRollback = await ReadLifetimeAsync();

        // The original is back, so the headline savings return to zero.
        Assert.Equal(LifetimeStats.Empty, afterRollback);
    }

    [Fact]
    public async Task Replace_retains_the_original_and_pending_record_when_an_ambiguous_remnant_occupies_its_path()
    {
        // Same-container replacement (FinalPath == the original's own path). Simulate a
        // cross-filesystem copy that fails partway, leaving a partial output sitting at that path —
        // A partial copy is indistinguishable from an external writer's new file. Keep both
        // files and the durable record rather than deleting unknown bytes to restore automatically.
        var (originalPath, outputPath) = WriteFiles("Show.mkv", "Show.mkv", "ORIGINAL-DATA", "NEW-OUTPUT");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var result = await ReplaceAsync(jobId, moveFile: (source, destination) =>
        {
            if (string.Equals(source, outputPath, StringComparison.Ordinal))
            {
                File.WriteAllText(destination, "PARTIAL-OUTPUT");   // a failed copy left a remnant
                throw new IOException("simulated mid-copy failure");
            }
            return FileMover.Move(source, destination);
        });

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        // A mid-move I/O failure can clear (disk frees up, permissions fixed), so it stays retryable.
        Assert.False(result.Permanent);
        Assert.True(File.Exists(originalPath));
        Assert.Equal("PARTIAL-OUTPUT", File.ReadAllText(originalPath));
        await using var db = new OptimisarrDbContext(_options);
        var pending = await db.Replacements.SingleAsync();
        Assert.Equal(ReplacementStatus.Pending, pending.Status);
        Assert.Equal("ORIGINAL-DATA", File.ReadAllText(pending.QuarantinePath));
        Assert.Equal(LifetimeStats.Empty, await ReadLifetimeAsync());    // a failed replace saves nothing
    }

    [Fact]
    public async Task Replace_records_the_rollback_path_before_the_first_file_move()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var pendingWasRecorded = false;

        var result = await ReplaceAsync(jobId, moveFile: (_, _) =>
        {
            using var readDb = new OptimisarrDbContext(_options);
            pendingWasRecorded = readDb.Replacements.Any(replacement =>
                replacement.JobId == jobId && replacement.Status == ReplacementStatus.Pending);
            throw new IOException("stop after checking the durable rollback record");
        });

        Assert.True(pendingWasRecorded);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Empty(new OptimisarrDbContext(_options).Replacements);
    }

    [Fact]
    public async Task Recovery_restores_a_pending_original_quarantined_before_a_crash()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var quarantinePath = Path.Combine(_trashDir, "pending-job", "Movie.avi");
        var finalPath = Path.Combine(_dataDir, "Movie.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantinePath)!);
        File.Move(originalPath, quarantinePath);
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, quarantinePath);

        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db);
        await service.RecoverPendingAsync(CancellationToken.None);
        Assert.Equal(0, await service.RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal("NEW", File.ReadAllText(outputPath));
        Assert.False(File.Exists(quarantinePath));
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [Fact]
    public async Task Recovery_finalizes_a_pending_replacement_whose_file_moves_completed_before_a_crash()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var quarantinePath = Path.Combine(_trashDir, "pending-job", "Movie.avi");
        var finalPath = Path.Combine(_dataDir, "Movie.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantinePath)!);
        File.Move(originalPath, quarantinePath);
        File.Move(outputPath, finalPath);
        await SeedPendingReplacementAsync(jobId, originalPath, finalPath, quarantinePath);

        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db);
        await service.RecoverPendingAsync(CancellationToken.None);
        Assert.Equal(0, await service.RecoverPendingAsync(CancellationToken.None));

        var replacement = await db.Replacements.SingleAsync();
        Assert.Equal(ReplacementStatus.Replaced, replacement.Status);
        Assert.Equal("ORIGINAL", File.ReadAllText(quarantinePath));
        Assert.Equal("NEW", File.ReadAllText(finalPath));
        Assert.Equal(JobStatus.Completed, (await db.Jobs.SingleAsync()).Status);
        Assert.Equal(finalPath, (await db.MediaFiles.SingleAsync()).Path);
        Assert.Equal(1, (await ReadLifetimeAsync()).FilesOptimised);
    }

    [Fact]
    public async Task Replace_fails_without_touching_the_original_when_the_verified_output_is_missing()
    {
        // The verified output vanished from /work (the exact condition that left job 3327 looping).
        // Replacement must bail before quarantining, leaving the original untouched and recording
        // nothing — the only safe outcome, since the output can no longer be put in place.
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        File.Delete(outputPath);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Contains("missing", result.Message);
        // The output won't reappear, so this is permanent: mark the job Failed right away so
        // manual and automatic callers alike stop treating it as ReadyToReplace.
        Assert.True(result.Permanent);
        Assert.True(result.FailureAlreadyRecorded);
        Assert.True(File.Exists(originalPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        await using var verifyDb = new OptimisarrDbContext(_options);
        Assert.Empty(await verifyDb.Replacements.ToListAsync());
        var job = await verifyDb.Jobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.WorkOutputPath);
        Assert.True(job.VerificationPassed);
        Assert.Equal(FailureCategory.SourceMissing, job.FailureCategory);
    }

    [Fact]
    public async Task Replace_fails_permanently_when_the_original_has_vanished()
    {
        // The original was deleted or moved out from under the job (e.g. a Sonarr/Radarr upgrade
        // renamed it) between verification and replacement. There is nothing to quarantine, so
        // replacement must bail without creating anything, and the failure is permanent so the
        // reconcile sweep fails the job once instead of retrying it forever.
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        File.Delete(originalPath);

        var result = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Contains("no longer exists", result.Message);
        Assert.True(result.Permanent);
        Assert.False(File.Exists(originalPath));                       // still gone; nothing recreated it
        Assert.Equal("NEW", File.ReadAllText(outputPath));             // the verified output is retained
        Assert.Empty(new OptimisarrDbContext(_options).Replacements);  // nothing recorded
        Assert.Equal(LifetimeStats.Empty, await ReadLifetimeAsync());  // a failed replace saves nothing
    }

    [Fact]
    public async Task Replace_serialises_concurrent_attempts_so_only_one_acts_on_a_job()
    {
        // Reproduces the job 3327 corruption: a job is replaceable the instant it reaches
        // ReadyToReplace, and two callers (post-verify auto-replace + the reconcile sweep) race for
        // it. The first holds the per-job claim while blocked mid-move; the second must back off
        // untouched instead of running the destructive move sequence in parallel.
        var (originalPath, outputPath) = WriteFiles("Show.mkv", "Show.mkv", "ORIGINAL-DATA", "NEW-OUTPUT");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var coordinator = new ReplacementCoordinator();
        var firstMoveEntered = new TaskCompletionSource();
        var releaseFirstMove = new TaskCompletionSource();

        FileMoveResult BlockingMove(string source, string destination)
        {
            firstMoveEntered.TrySetResult();
            releaseFirstMove.Task.GetAwaiter().GetResult();   // keep holding the claim
            return FileMover.Move(source, destination);
        }

        var first = Task.Run(() => ReplaceAsync(jobId, moveFile: BlockingMove, coordinator: coordinator));
        await firstMoveEntered.Task;   // the first replace now owns the claim and is mid-move

        var second = await ReplaceAsync(jobId, coordinator: coordinator);

        releaseFirstMove.SetResult();
        var firstResult = await first;

        Assert.Equal(ReplacementResultKind.Invalid, second.Kind);
        Assert.Contains("already in progress", second.Message);

        Assert.Equal(ReplacementResultKind.Success, firstResult.Kind);
        var finalPath = Path.Combine(_dataDir, "Show.mkv");
        Assert.Equal("NEW-OUTPUT", File.ReadAllText(finalPath));
        Assert.Equal("ORIGINAL-DATA", File.ReadAllText(firstResult.Replacement!.QuarantinePath));
        Assert.Single(new OptimisarrDbContext(_options).Replacements);
    }

    [Fact]
    public async Task Replace_releases_its_per_job_claim_after_finishing()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var coordinator = new ReplacementCoordinator();

        var result = await ReplaceAsync(jobId, coordinator: coordinator);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        var mediaFileId = await new OptimisarrDbContext(_options).Jobs
            .Where(job => job.Id == jobId).Select(job => job.MediaFileId).SingleAsync();
        Assert.True(await coordinator.TryBeginAsync(jobId, mediaFileId, CancellationToken.None));
        coordinator.End(jobId, mediaFileId);
    }

    [Fact]
    public async Task Replacement_waits_when_another_job_is_mutating_the_same_source()
    {
        var (originalPath, outputPath) = WriteFiles("Shared.avi", "Shared.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var mediaFileId = await new OptimisarrDbContext(_options).Jobs
            .Where(job => job.Id == jobId).Select(job => job.MediaFileId).SingleAsync();
        var coordinator = new ReplacementCoordinator();
        var otherJobId = jobId + 1000;
        Assert.True(await coordinator.TryBeginAsync(otherJobId, mediaFileId, CancellationToken.None));

        var held = await ReplaceAsync(jobId, coordinator: coordinator);
        Assert.Equal(ReplacementResultKind.Invalid, held.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal("NEW", File.ReadAllText(outputPath));

        coordinator.End(otherJobId, mediaFileId);
        Assert.Equal(ReplacementResultKind.Success,
            (await ReplaceAsync(jobId, coordinator: coordinator)).Kind);
    }

    [Fact]
    public async Task Replace_is_idempotent_after_another_caller_completed_the_same_job()
    {
        var (originalPath, outputPath) = WriteFiles(
            "Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);

        var first = await ReplaceAsync(jobId);
        var repeated = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.AlreadyCompleted, repeated.Kind);
        Assert.Equal(first.Replacement!.Id, repeated.Replacement!.Id);
        Assert.Equal("NEW", File.ReadAllText(first.Replacement.FinalPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(first.Replacement.QuarantinePath));
        Assert.Single(new OptimisarrDbContext(_options).Replacements);
    }

    [Fact]
    public async Task Replace_does_not_treat_a_rolled_back_replacement_as_completed()
    {
        var (originalPath, outputPath) = WriteFiles(
            "Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        await RollbackAsync(replaced.Replacement!.Id);

        var repeated = await ReplaceAsync(jobId);

        Assert.Equal(ReplacementResultKind.Invalid, repeated.Kind);
        Assert.Contains("only a ReadyToReplace job", repeated.Message);
        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.Equal(ReplacementStatus.RolledBack,
            (await new OptimisarrDbContext(_options).Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Rollback_refuses_an_already_rolled_back_replacement()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        await RollbackAsync(replaced.Replacement!.Id);

        var second = await RollbackAsync(replaced.Replacement.Id);

        Assert.Equal(ReplacementResultKind.Invalid, second.Kind);
    }

    [Fact]
    public async Task Rollback_fails_and_preserves_the_optimised_file_when_the_quarantined_original_is_missing()
    {
        // The quarantined original was purged or lost between the replacement and the rollback
        // attempt. Rollback must not delete the in-place optimised file when it has nothing to
        // restore — that would lose both copies. It must fail cleanly and leave everything as-is so
        // the replacement stays valid and replayable.
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var finalPath = replaced.Replacement!.FinalPath;
        File.Delete(replaced.Replacement.QuarantinePath);

        var result = await RollbackAsync(replaced.Replacement.Id);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Contains("missing", result.Message);
        // The optimised file is still in place and the replacement is untouched — nothing was lost.
        Assert.True(File.Exists(finalPath));
        Assert.Equal("NEW", File.ReadAllText(finalPath));
        await using var db = new OptimisarrDbContext(_options);
        var replacement = await db.Replacements.SingleAsync();
        Assert.Equal(ReplacementStatus.Replaced, replacement.Status);
        Assert.Null(replacement.RolledBackAt);
    }

    [Fact]
    public async Task Rollback_restores_the_optimised_file_when_restoring_the_original_fails()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var replacement = replaced.Replacement!;

        var result = await RollbackAsync(replacement.Id, (source, destination) =>
        {
            if (string.Equals(source, replacement.QuarantinePath, StringComparison.Ordinal))
            {
                throw new IOException("simulated restore failure");
            }

            return FileMover.Move(source, destination);
        });

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("NEW", File.ReadAllText(replacement.FinalPath));
        Assert.Equal("ORIGINAL", File.ReadAllText(replacement.QuarantinePath));
        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(ReplacementStatus.Replaced, (await db.Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Rollback_records_its_intent_before_staging_the_optimised_file()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var replacement = replaced.Replacement!;
        var rollbackWasRecorded = false;

        var result = await RollbackAsync(replacement.Id, (_, _) =>
        {
            using var readDb = new OptimisarrDbContext(_options);
            rollbackWasRecorded = readDb.Replacements.Any(row =>
                row.Id == replacement.Id && row.Status == ReplacementStatus.RollbackPending);
            throw new IOException("stop after checking rollback intent");
        });

        Assert.True(rollbackWasRecorded);
        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("NEW", File.ReadAllText(replacement.FinalPath));
        Assert.Equal(ReplacementStatus.Replaced, (await new OptimisarrDbContext(_options).Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Rollback_serialises_concurrent_attempts_for_the_same_job()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var replacement = replaced.Replacement!;
        var coordinator = new ReplacementCoordinator();
        var firstMoveEntered = new TaskCompletionSource();
        var releaseFirstMove = new TaskCompletionSource();

        FileMoveResult BlockingMove(string source, string destination)
        {
            firstMoveEntered.TrySetResult();
            releaseFirstMove.Task.GetAwaiter().GetResult();
            return FileMover.Move(source, destination);
        }

        var first = Task.Run(() => RollbackAsync(replacement.Id, BlockingMove, coordinator));
        await firstMoveEntered.Task;
        var second = await RollbackAsync(replacement.Id, coordinator: coordinator);
        releaseFirstMove.SetResult();

        Assert.Equal(ReplacementResultKind.Invalid, second.Kind);
        Assert.Contains("already in progress", second.Message);
        Assert.Equal(ReplacementResultKind.Success, (await first).Kind);
    }

    [Fact]
    public async Task Recovery_restores_a_staged_output_after_an_interrupted_rollback()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var replacement = replaced.Replacement!;
        var stagedPath = replacement.FinalPath + $".optimisarr-rollback-{replacement.Id}.tmp";
        File.Move(replacement.FinalPath, stagedPath);
        await SetReplacementStatusAsync(replacement.Id, ReplacementStatus.RollbackPending);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("NEW", File.ReadAllText(replacement.FinalPath));
        Assert.False(File.Exists(stagedPath));
        Assert.Equal(ReplacementStatus.Replaced, (await db.Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Recovery_finalizes_a_rollback_when_the_original_was_already_restored()
    {
        var (originalPath, outputPath) = WriteFiles("Movie.avi", "Movie.mkv", "ORIGINAL", "NEW");
        var jobId = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: true);
        var replaced = await ReplaceAsync(jobId);
        var replacement = replaced.Replacement!;
        var stagedPath = replacement.FinalPath + $".optimisarr-rollback-{replacement.Id}.tmp";
        File.Move(replacement.FinalPath, stagedPath);
        File.Move(replacement.QuarantinePath, replacement.OriginalPath);
        await SetReplacementStatusAsync(replacement.Id, ReplacementStatus.RollbackPending);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        Assert.Equal("ORIGINAL", File.ReadAllText(originalPath));
        Assert.False(File.Exists(stagedPath));
        Assert.Equal(ReplacementStatus.RolledBack, (await db.Replacements.SingleAsync()).Status);
        Assert.Equal(LifetimeStats.Empty, await ReadLifetimeAsync());
    }

    // --- Accept anyway: a failed output whose only fault is a picture-quality score under target ---

    [Fact]
    public async Task Accepting_below_target_quarantines_the_original_and_records_it_was_accepted_by_hand()
    {
        var (original, output) = WriteFiles("Soft.avi", "Soft.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);

        var result = await AcceptAsync(id, attempt);

        Assert.Equal(ReplacementResultKind.Success, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(result.Replacement!.QuarantinePath));
        Assert.Equal("SCORED-94", File.ReadAllText(result.Replacement.FinalPath));
        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.NotNull(job.AcceptedBelowTargetAt);
        Assert.False(job.VerificationPassed);
        Assert.Null(job.FailureCategory);
        Assert.Null(job.ErrorMessage);
        Assert.Equal(ReplacementStatus.Replaced, (await db.Replacements.SingleAsync()).Status);
    }

    [Fact]
    public async Task Accepting_twice_returns_the_first_replacement_without_moving_anything_again()
    {
        var (original, output) = WriteFiles("Twice.avi", "Twice.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        var first = await AcceptAsync(id, attempt);

        var second = await AcceptAsync(id, attempt);

        Assert.Equal(ReplacementResultKind.AlreadyCompleted, second.Kind);
        Assert.Equal(first.Replacement!.Id, second.Replacement!.Id);
    }

    [Fact]
    public async Task Plain_replace_still_refuses_a_failed_job_that_could_be_accepted_below_target()
    {
        var (original, output) = WriteFiles("Plain.avi", "Plain.mkv", "ORIGINAL", "SCORED-94");
        var (id, _) = await SeedBelowTargetJobAsync(original, output);

        Assert.Equal(ReplacementResultKind.Invalid, (await ReplaceAsync(id)).Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
    }

    [Fact]
    public async Task A_job_tried_again_since_the_person_looked_is_not_accepted()
    {
        var (original, output) = WriteFiles("Stale.avi", "Stale.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);

        var result = await AcceptAsync(id, attempt - 1);

        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        await using var db = new OptimisarrDbContext(_options);
        Assert.Null((await db.Jobs.SingleAsync()).AcceptedBelowTargetAt);
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [Theory]
    [InlineData("Audio tracks")]
    [InlineData(null)]
    public async Task Only_a_sole_picture_quality_miss_can_be_accepted(string? otherFailedCheck)
    {
        var (original, output) = WriteFiles("Broken.avi", "Broken.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output, otherFailedCheck, minimum: otherFailedCheck is null ? 12 : 70);

        var result = await AcceptAsync(id, attempt);

        Assert.Equal(ReplacementResultKind.Invalid, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        Assert.Equal("SCORED-94", File.ReadAllText(output));
    }

    [Fact]
    public async Task An_output_changed_since_it_was_measured_is_refused_and_no_longer_offered()
    {
        var (original, output) = WriteFiles("Changed.avi", "Changed.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        File.WriteAllText(output, "SOMETHING-ELSE");

        var result = await AcceptAsync(id, attempt);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.VerifiedOutputSha256);
        Assert.Null(job.AcceptedBelowTargetAt);
    }

    [Fact]
    public async Task A_failed_move_restores_the_original_and_leaves_the_job_unaccepted()
    {
        var (original, output) = WriteFiles("Restore.avi", "Restore.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db, moveFile: (source, destination) =>
            source == output ? throw new IOException("disk full") : FileMover.Move(source, destination));

        var result = await service.AcceptBelowTargetAsync(id, attempt, CancellationToken.None);

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
        db.ChangeTracker.Clear();
        var job = await db.Jobs.SingleAsync();
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.AcceptedBelowTargetAt);
        Assert.Empty(await db.Replacements.ToListAsync());
    }

    [Fact]
    public async Task A_file_excluded_by_hand_is_not_accepted_but_an_automatic_exclusion_does_not_block()
    {
        var (original, output) = WriteFiles("Excluded.avi", "Excluded.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        await using (var db = new OptimisarrDbContext(_options))
        {
            db.Exclusions.Add(new Exclusion { Path = original, Source = ExclusionSource.Manual });
            await db.SaveChangesAsync();
        }

        Assert.Equal(ReplacementResultKind.Invalid, (await AcceptAsync(id, attempt)).Kind);

        await using (var db = new OptimisarrDbContext(_options))
        {
            await db.Exclusions.ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Source, ExclusionSource.RepeatedFailures));
        }
        Assert.Equal(ReplacementResultKind.Success, (await AcceptAsync(id, attempt)).Kind);
    }

    [Fact]
    public async Task Accepting_below_target_respects_dry_run()
    {
        var (original, output) = WriteFiles("Dry.avi", "Dry.mkv", "ORIGINAL", "SCORED-94");
        var (id, attempt) = await SeedBelowTargetJobAsync(original, output);
        await SetDryRunModeAsync(true);

        Assert.Equal(ReplacementResultKind.Invalid, (await AcceptAsync(id, attempt)).Kind);
        Assert.Equal("ORIGINAL", File.ReadAllText(original));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_acceptance_interrupted_by_a_crash_is_kept_only_if_its_output_was_placed(bool outputPlaced)
    {
        var (original, output) = WriteFiles("Crash.avi", "Crash.mkv", "ORIGINAL", "NEW");
        var (id, _) = await SeedBelowTargetJobAsync(original, output);
        await using (var seed = new OptimisarrDbContext(_options))
            await seed.Jobs.ExecuteUpdateAsync(setters => setters.SetProperty(j => j.AcceptedBelowTargetAt, DateTimeOffset.UtcNow));
        var quarantinePath = Path.Combine(_trashDir, "pending-job", "Crash.avi");
        var finalPath = Path.Combine(_dataDir, "Crash.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(quarantinePath)!);
        File.Move(original, quarantinePath);
        if (outputPlaced) File.Move(output, finalPath);
        await SeedPendingReplacementAsync(id, original, finalPath, quarantinePath);

        await using var db = new OptimisarrDbContext(_options);
        Assert.Equal(1, await NewService(db).RecoverPendingAsync(CancellationToken.None));

        var job = await db.Jobs.AsNoTracking().SingleAsync();
        if (outputPlaced)
        {
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.NotNull(job.AcceptedBelowTargetAt);
            Assert.Null(job.FailureCategory);
        }
        else
        {
            Assert.Equal("ORIGINAL", File.ReadAllText(original));
            Assert.Equal(JobStatus.Failed, job.Status);
            Assert.Null(job.AcceptedBelowTargetAt);
        }
    }

    [Fact]
    public async Task Same_filesystem_replacement_rejects_and_restores_when_output_mutates_after_rename()
    {
        var (original, output) = WriteFiles("proven-original.mkv", "proven-output.mkv", "ORIGINAL-BYTES", "OUTPUT-BYTES");
        var jobId = await SeedReadyJobAsync(original, output, verificationPassed: true);
        await SetDryRunModeAsync(false);

        var moveIndex = 0;
        var result = await ReplaceAsync(jobId, moveFile: (source, destination) =>
        {
            moveIndex++;
            if (moveIndex == 2)
            {
                // Same-length tampering right after Step 2 must still fail Step 3.
                // Move the guarded handle aside and place a fresh file at destination so this
                // works on Windows too (where OpenGuard holds FileShare.Read | FileShare.Delete).
                File.Move(source, source + ".moved");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllText(destination, "TAMPER-BYTES");
                return new FileMoveResult(CrossFilesystem: false);
            }
            return FileMover.Move(source, destination);
        });

        Assert.Equal(ReplacementResultKind.Failed, result.Kind);
        // Step 3 rejected the tampered file; because the file at the final path no longer matches
        // the verified output, recovery refuses to delete it and preserves the quarantined original.
        await using var db = new OptimisarrDbContext(_options);
        var replacement = await db.Replacements.AsNoTracking().SingleAsync();
        Assert.Equal(ReplacementStatus.Pending, replacement.Status);
        Assert.Equal("ORIGINAL-BYTES", File.ReadAllText(replacement.QuarantinePath));
        Assert.Equal("TAMPER-BYTES", File.ReadAllText(original));
    }

    private async Task<(int Id, int Attempt)> SeedBelowTargetJobAsync(
        string originalPath, string outputPath, string? otherFailedCheck = null, double minimum = 70)
    {
        var id = await SeedReadyJobAsync(originalPath, outputPath, verificationPassed: false);
        var checks = new List<Optimisarr.Core.Verification.VerificationCheck>
        {
            new("Duration", Optimisarr.Core.Verification.CheckOutcome.Passed, "ok"),
            new("Perceptual quality (VMAF)", Optimisarr.Core.Verification.CheckOutcome.Failed, "94 under 95"),
        };
        if (otherFailedCheck is not null)
            checks.Add(new(otherFailedCheck, Optimisarr.Core.Verification.CheckOutcome.Failed, "missing"));
        var report = new Optimisarr.Core.Verification.VerificationReport(checks,
            Context: new("libx265", 24, 24, "Crf", 1, "Full file", 95, 90, 40),
            Vmaf: new(true, null, new(95, 94, minimum, null, null, VmafFifthPercentile: 91)));
        var json = System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        });
        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.Include(j => j.MediaFile).SingleAsync(j => j.Id == id);
        job.Status = JobStatus.Failed;
        job.ExecutionAttempt = 3;
        job.VerificationReportJson = json;
        job.ErrorMessage = "Verification failed: Perceptual quality (VMAF)";
        job.FailureCategory = FailureCategory.Verification;
        job.MediaFile!.MediaKind = MediaKind.Video;
        await db.SaveChangesAsync();
        return (id, job.ExecutionAttempt);
    }

    private async Task<ReplacementActionResult> AcceptAsync(int jobId, int attempt)
    {
        await using var db = new OptimisarrDbContext(_options);
        return await NewService(db).AcceptBelowTargetAsync(jobId, attempt, CancellationToken.None);
    }

    private (string OriginalPath, string OutputPath) WriteFiles(
        string originalName, string outputName, string originalContent, string outputContent)
    {
        var originalPath = Path.Combine(_dataDir, originalName);
        var outputPath = Path.Combine(_workDir, outputName);
        File.WriteAllText(originalPath, originalContent);
        File.WriteAllText(outputPath, outputContent);
        return (originalPath, outputPath);
    }

    private async Task<int> SeedReadyJobAsync(string originalPath, string outputPath, bool verificationPassed)
    {
        await using var db = new OptimisarrDbContext(_options);
        var media = new MediaFile
        {
            Path = originalPath,
            RelativePath = Path.GetFileName(originalPath),
            SizeBytes = new FileInfo(originalPath).Length,
            Status = MediaFileStatus.Probed
        };
        db.MediaFiles.Add(media);
        await db.SaveChangesAsync();

        var job = new Job
        {
            MediaFileId = media.Id,
            Status = JobStatus.ReadyToReplace,
            WorkOutputPath = outputPath,
            VerificationPassed = verificationPassed,
            VerifiedSourceSha256 = await FileContentIdentity.HashAsync(originalPath, CancellationToken.None),
            VerifiedOutputSha256 = await FileContentIdentity.HashAsync(outputPath, CancellationToken.None),
            VerifiedAt = DateTimeOffset.UtcNow,
            Progress = 1.0
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<ReplacementActionResult> ReplaceAsync(
        int jobId,
        Func<string, string, bool>? canMoveAtomically = null,
        Func<string, string, FileMoveResult>? moveFile = null,
        ReplacementCoordinator? coordinator = null)
    {
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db, canMoveAtomically, moveFile, coordinator);
        return await service.ReplaceAsync(jobId, CancellationToken.None);
    }

    private async Task<LifetimeStats> ReadLifetimeAsync()
    {
        await using var db = new OptimisarrDbContext(_options);
        return await new LifetimeStatsStore(db).GetAsync(CancellationToken.None);
    }

    private async Task<ReplacementActionResult> RollbackAsync(
        int replacementId,
        Func<string, string, FileMoveResult>? moveFile = null,
        ReplacementCoordinator? coordinator = null)
    {
        await using var db = new OptimisarrDbContext(_options);
        var service = NewService(db, moveFile: moveFile, coordinator: coordinator);
        return await service.RollbackAsync(replacementId, CancellationToken.None);
    }

    private async Task SeedPendingReplacementAsync(
        int jobId,
        string originalPath,
        string finalPath,
        string quarantinePath)
    {
        await using var db = new OptimisarrDbContext(_options);
        var job = await db.Jobs.SingleAsync(job => job.Id == jobId);
        db.Replacements.Add(new Replacement
        {
            JobId = jobId,
            MediaFileId = job.MediaFileId,
            OriginalPath = originalPath,
            FinalPath = finalPath,
            QuarantinePath = quarantinePath,
            OriginalSizeBytes = "ORIGINAL".Length,
            NewSizeBytes = "NEW".Length,
            OriginalSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("ORIGINAL"))),
            OutputSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("NEW"))),
            Status = ReplacementStatus.Pending
        });
        await db.SaveChangesAsync();
    }

    private async Task SetReplacementStatusAsync(int replacementId, ReplacementStatus status)
    {
        await using var db = new OptimisarrDbContext(_options);
        var replacement = await db.Replacements.SingleAsync(row => row.Id == replacementId);
        replacement.Status = status;
        await db.SaveChangesAsync();
    }

    private ReplacementService NewService(
        OptimisarrDbContext db,
        Func<string, string, bool>? canMoveAtomically = null,
        Func<string, string, FileMoveResult>? moveFile = null,
        ReplacementCoordinator? coordinator = null)
    {
        var inventory = new LibraryInventoryService(db, new LibraryScanner(), new MediaProbeService(), new ImageMarkerService());
        return new ReplacementService(
            db,
            inventory,
            new SettingsStore(db),
            _trashDir,
            NullLogger<ReplacementService>.Instance,
            canMoveAtomically,
            moveFile: moveFile,
            coordinator: coordinator);
    }

    private async Task SetCrossFilesystemReplacementAsync(bool allowed)
    {
        await using var db = new OptimisarrDbContext(_options);
        var settings = new SettingsStore(db);
        var current = await settings.GetQueueSettingsAsync(CancellationToken.None);
        await settings.SetQueueSettingsAsync(current with { ReplacementAllowCrossFilesystem = allowed }, CancellationToken.None);
    }

    private async Task SetDryRunModeAsync(bool enabled)
    {
        await using var db = new OptimisarrDbContext(_options);
        var settings = new SettingsStore(db);
        var current = await settings.GetQueueSettingsAsync(CancellationToken.None);
        await settings.SetQueueSettingsAsync(current with { DryRunMode = enabled }, CancellationToken.None);
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
