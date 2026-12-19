using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Optimisarr.Core.Workers;

namespace Optimisarr.Data;

/// <summary>Something that has been saved about a job, for its log.</summary>
public abstract record JobActivity(int JobId, int Attempt);

/// <summary>The parts of a job its log describes, as they stood at one moment.</summary>
public sealed record JobState(
    JobStatus Status, JobType Type, DateTimeOffset EnqueuedAt, string? EnqueueReason, string? RetryReason, string? Error,
    string? VideoEncoder, int? EffectiveVideoQuality, string? VideoQualityMode, string? Arguments,
    string? VerificationReportJson, long? SourceSizeBytes, long? OutputSizeBytes, DateTimeOffset? AcceptedBelowTargetAt);

/// <param name="Before">Null for a job that was just added.</param>
public sealed record JobChanged(int JobId, int Attempt, JobState? Before, JobState After) : JobActivity(JobId, Attempt);

public sealed record JobRemoved(int JobId, int Attempt) : JobActivity(JobId, Attempt);

public sealed record LeaseChanged(
    int JobId, int Attempt, string Worker, LeaseState? Before, LeaseState After, RemoteStage? StageBefore, RemoteStage? Stage,
    LeaseEndReason? EndReason, string? Failure, string? HardwareDecoder, bool WorkerSendsLog) : JobActivity(JobId, Attempt);

public sealed record ReplacementChanged(
    int JobId, int Attempt, ReplacementStatus? Before, ReplacementStatus After, long OriginalBytes, long NewBytes,
    bool CrossFilesystem) : JobActivity(JobId, Attempt);

/// <summary>
/// Told about job changes once they are safely stored, in the order they were saved. Implementations
/// must return at once and never throw: the change has already happened.
/// </summary>
public interface IJobActivitySink
{
    void Record(IReadOnlyList<JobActivity> activity);

    /// <summary>A stored credential was added or changed.</summary>
    void CredentialsChanged();
}

internal sealed record LeaseWorker(string Name, int ProtocolVersion);

/// <summary>Reads what is about to change from the change tracker, and describes it after the save.</summary>
internal static class JobActivityReader
{
    /// <summary>Must run before saving, while original values are still known. The results are read after, when new rows have ids.</summary>
    public static List<Func<JobActivity>> Pending(OptimisarrDbContext db, IReadOnlyDictionary<int, LeaseWorker> workers)
    {
        var pending = new List<Func<JobActivity>>();
        foreach (var entry in db.ChangeTracker.Entries<Job>())
        {
            var job = entry.Entity;
            if (entry.State == EntityState.Added) pending.Add(() => new JobChanged(job.Id, job.ExecutionAttempt, null, State(job)));
            else if (entry.State == EntityState.Deleted) pending.Add(() => new JobRemoved(job.Id, job.ExecutionAttempt));
            else if (entry.State == EntityState.Modified
                && (entry.Property(j => j.Status).IsModified || entry.Property(j => j.FfmpegArguments).IsModified
                    || entry.Property(j => j.VerificationReportJson).IsModified || entry.Property(j => j.ExecutionAttempt).IsModified))
            {
                var before = State((Job)entry.OriginalValues.ToObject());
                pending.Add(() => new JobChanged(job.Id, job.ExecutionAttempt, before, State(job)));
            }
        }
        foreach (var entry in db.ChangeTracker.Entries<JobLease>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var lease = entry.Entity;
            var added = entry.State == EntityState.Added;
            if (!added && !entry.Property(l => l.State).IsModified && !entry.Property(l => l.Stage).IsModified) continue;
            LeaseState? before = added ? null : entry.Property(l => l.State).OriginalValue;
            var stageBefore = added ? null : entry.Property(l => l.Stage).OriginalValue;
            var worker = workers.GetValueOrDefault(lease.WorkerId) ?? new("A worker", WorkerProtocol.Current);
            pending.Add(() => new LeaseChanged(lease.JobId, lease.ExecutionAttempt, worker.Name, before, lease.State, stageBefore, lease.Stage,
                lease.EndReason, lease.HandbackFailure, lease.HardwareDecoder, worker.ProtocolVersion >= WorkerProtocol.JobLogVersion));
        }
        foreach (var entry in db.ChangeTracker.Entries<Replacement>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            var replacement = entry.Entity;
            var added = entry.State == EntityState.Added;
            if (!added && !entry.Property(r => r.Status).IsModified) continue;
            ReplacementStatus? before = added ? null : entry.Property(r => r.Status).OriginalValue;
            var attempt = db.ChangeTracker.Entries<Job>().FirstOrDefault(j => j.Entity.Id == replacement.JobId)?.Entity.ExecutionAttempt ?? -1;
            pending.Add(() => new ReplacementChanged(replacement.JobId, attempt, before, replacement.Status,
                replacement.OriginalSizeBytes, replacement.NewSizeBytes, replacement.CrossFilesystem));
        }
        return pending;
    }

    public static JobState State(Job job) => new(
        job.Status, job.Type, job.EnqueuedAt, job.EnqueueReason, job.RetryReason, job.ErrorMessage, job.VideoEncoder,
        job.EffectiveVideoQuality, job.VideoQualityMode, job.FfmpegArguments, job.VerificationReportJson,
        job.SourceSizeBytes, job.OutputSizeBytes, job.AcceptedBelowTargetAt);

    public static bool ChangesCredentials(OptimisarrDbContext db) => db.ChangeTracker.Entries().Any(entry =>
        entry.Entity is ActivityWatcher or ArrConnection or NotificationTarget && entry.State is EntityState.Added or EntityState.Modified);
}

/// <summary>Holds activity back until its transaction commits, and forgets it if the transaction is rolled back.</summary>
internal sealed class JobActivityTransactionInterceptor : DbTransactionInterceptor
{
    public static readonly JobActivityTransactionInterceptor Instance = new();

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        (eventData.Context as OptimisarrDbContext)?.ForgetActivity();
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData,
        DbTransaction result, CancellationToken cancellationToken = default)
    {
        (eventData.Context as OptimisarrDbContext)?.ForgetActivity();
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as OptimisarrDbContext)?.PublishActivity();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as OptimisarrDbContext)?.PublishActivity();
        return Task.CompletedTask;
    }

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        (eventData.Context as OptimisarrDbContext)?.ForgetActivity();

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        (eventData.Context as OptimisarrDbContext)?.ForgetActivity();
        return Task.CompletedTask;
    }
}
