using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Library;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Activity;
using Optimisarr.Core.Library;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Scheduling;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Queue;

/// <summary>
/// The transcode worker. A single background loop owns all job-state transitions
/// (SQLite has one writer), selecting work via the pure <see cref="JobScheduler"/>
/// and running ffmpeg out-of-process. A job only ever writes to the work directory;
/// it never deletes or overwrites the original — safe replacement is a later phase.
/// </summary>
public sealed partial class QueueDispatcher(
    IServiceScopeFactory scopeFactory,
    IHubContext<JobsHub> hub,
    IHostEnvironment environment,
    VerificationService verification,
    WorkerSamplePreparations workerSamples,
    WorkerSoundtrackSelections soundtrackSelections,
    HardwareCapabilityService hardware,
    ActivityMonitor activityMonitor,
    QueuePauseManager pauseManager,
    ImageMarkerService imageMarker,
    ImageComparisonReferenceService imageReference,
    TranscodeOptions transcodeOptions,
    ActiveEncodeRegistry encodes,
    FileOperationClaims claims,
    PerceptualResourceAdmission perceptualResources,
    JobLogStore jobLogs,
    ILogger<QueueDispatcher> logger) : BackgroundService
{
    private readonly LocalCapacityBackoff _nativeCapacityHolds = new(TimeProvider.System);
    internal bool IsLocallyHeldForCapacity(int jobId, int attempt) => _nativeCapacityHolds.IsHeld(jobId, attempt);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private const int MaxAttempts = 3;

    // Stamped into every output's container metadata so the file proves it was optimised
    // independently of the database; see OptimisationMarker.
    private static readonly string OptimisedMarkerValue =
        typeof(QueueDispatcher).Assembly.GetName().Version?.ToString() ?? "unknown";

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _workRoot = WorkPaths.Resolve(environment);
    private StartupWorkRecovery? _startupRecovery;
    private bool _startupCleanupDeferred;
    private StartupWorkRecovery StartupRecovery => _startupRecovery ??=
        new(scopeFactory, _workRoot, claims, logger, IsWorkDirectoryReserved);
    private sealed record ActiveWork(CancellationTokenSource Cancellation, WorkloadLane Lane);
    private readonly ConcurrentDictionary<int, ActiveWork> _running = new();
    private readonly ConcurrentDictionary<int, byte> _autoReplacing = new();
    private int? _lastStartedLibraryId;
    private WorkloadLane? _lastStartedVideoClass;
    private WorkloadSlots RunningSlots() => new(
        _running.Values.Count(work => work.Lane == WorkloadLane.Video),
        _running.Values.Count(work => work.Lane == WorkloadLane.NonVideo),
        _running.Values.Count(work => work.Lane == WorkloadLane.Evidence));
    // Scratch directories an encode is writing into. A directory is momentarily empty between
    // being created and FFmpeg opening its output, and two jobs on the same media file share one
    // directory — so without this, one job's cleanup prunes another job's freshly made tree.
    // When each queued job first became eligible to run, so a PreferWorker hold measures the time a
    // worker actually had to claim it rather than time the job spent parked outside its window.
    private readonly ConcurrentDictionary<int, DateTimeOffset> _firstRunnableAt = new();
    // Only ever touched from the single dispatch loop, so no lock is needed for these two.
    private string? _lastIdleSummary;
    private DateTimeOffset _lastIdleLoggedAt = DateTimeOffset.MinValue;
    private readonly ConcurrentDictionary<string, int> _reservedWorkDirectories =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _draining;

    /// <summary>Nudges the loop to dispatch immediately (e.g. right after enqueue).</summary>
    public void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* already signalled */ }
    }

    /// <summary>Whether this process is still working on the job, including while it is stopping.</summary>
    public bool IsRunning(int jobId) => _running.ContainsKey(jobId);

    /// <summary>Stops the ffmpeg process backing a running job, if any.</summary>
    public void RequestCancel(int jobId)
    {
        if (_running.TryGetValue(jobId, out var work))
        {
            work.Cancellation.Cancel();
        }
    }

    /// <summary>
    /// Stops accepting work, then lets active transcodes and verification passes finish within the
    /// host's shutdown budget. If the orchestrator exhausts that budget, cancel the remaining work
    /// so normal crash recovery can safely re-queue it on the next start.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _draining, 1);
        Wake();
        logger.LogInformation(
            "Queue is draining {Count} active job(s) before shutdown; no new jobs will start.",
            _running.Count);

        var released = await pauseManager.ReleaseProcessesForShutdownAsync(CancellationToken.None);
        if (!released.Resumed)
        {
            logger.LogWarning(
                "Could not resume {Count} suspended encode(s) for shutdown drain; cancelling active jobs for safe recovery.",
                released.FailedEncodeCount);
            foreach (var source in _running.Values)
            {
                source.Cancellation.Cancel();
            }
        }

        try
        {
            while (!_running.IsEmpty && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // The bounded host shutdown window elapsed; cancel below.
        }

        if (!_running.IsEmpty)
        {
            logger.LogWarning(
                "Shutdown drain window elapsed; cancelling {Count} active job(s) for safe recovery.",
                _running.Count);
            foreach (var source in _running.Values)
            {
                source.Cancellation.Cancel();
            }
        }

        await base.StopAsync(CancellationToken.None);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await pauseManager.RestoreAsync(stoppingToken);
        await FailLegacySizeReviewsAsync(stoppingToken);
        // Nothing can be running yet, so any super-resolution scratch left is a crashed attempt's.
        SuperResolutionScratch.ClearAtStartup(_workRoot);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var recovery = await StartupRecovery.RunAsync(stoppingToken);
                if (!recovery.Complete && !_startupCleanupDeferred)
                    logger.LogWarning("Startup scratch cleanup is deferred. Existing work is retained and will be retried.");
                else if (recovery.Complete && _startupCleanupDeferred)
                    logger.LogInformation("Deferred startup scratch cleanup is complete.");
                _startupCleanupDeferred = !recovery.Complete;
                if (recovery.Changed) await NotifyAsync();
                await DispatchAsync(stoppingToken);
                // Apply "Replace automatically" retrospectively: jobs already in ReadyToReplace when
                // the toggle was turned on (or left there by a transient replace failure) are picked
                // up here, not just jobs that verify after the toggle. A manual pause holds this
                // sweep too — its bulk file moves are exactly the load the operator paused to avoid.
                if (!pauseManager.IsPaused)
                {
                    await ReconcileAutoReplaceAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Queue dispatch loop error");
            }

            try { await _wake.WaitAsync(PollInterval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal enum RecoveryAction { Requeue, Fail, KeepDelivered }

    /// <summary>
    /// What restart recovery does with a job found mid-flight. A local encode or verification that
    /// was interrupted has nothing worth keeping and is requeued (or failed once it has been
    /// interrupted too often); a delivered remote candidate whose verification was interrupted is
    /// kept, because the expensive part is done and only this machine's verdict is missing.
    /// </summary>
    internal static RecoveryAction RecoveryActionFor(JobStatus status, string? workOutputPath, int attempt)
    {
        if (status == JobStatus.Verifying && RemoteCandidate.IsDelivered(workOutputPath))
        {
            return RecoveryAction.KeepDelivered;
        }

        return attempt >= MaxAttempts ? RecoveryAction.Fail : RecoveryAction.Requeue;
    }

    // Cap per cycle so a large backlog of ready jobs is replaced gradually rather than in one burst.
    private const int AutoReplaceReconcileBatch = 20;

    // Replaces jobs already in ReadyToReplace whose library auto-replaces. This makes "Replace
    // automatically" apply retrospectively (a job that verified before the toggle was on, or was
    // left ready by a transient replace failure). ReplaceAutomaticallyAsync still quarantines the original and
    // records a rollback first, so the safety model is unchanged; a failure leaves the job ready
    // for the next cycle to retry.
    internal async Task ReconcileAutoReplaceAsync(CancellationToken cancellationToken)
    {
        List<int> jobIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
            var queueSettings = await settings.GetQueueSettingsAsync(cancellationToken);
            var ready = await db.Jobs
                .AsNoTracking()
                .Where(job => job.Status == JobStatus.ReadyToReplace && job.LibraryId != null)
                .Join(
                    db.Libraries,
                    job => job.LibraryId,
                    library => library.Id,
                    (job, library) => new { job.Id, job.Status, job.VerificationPassed, library.AutoReplace, library.MoveOnComplete, job.SuperResolutionApplied })
                .ToListAsync(cancellationToken);

            jobIds = ready
                .Where(candidate => AutoReplacePolicy.ShouldReconcile(
                    candidate.Status,
                    candidate.VerificationPassed,
                    AutoReplacePolicy.ReplacesAutomatically(candidate.AutoReplace, candidate.MoveOnComplete),
                    queueSettings.DryRunMode,
                    pauseManager.IsPaused,
                    candidate.SuperResolutionApplied,
                    alreadyReplacing: _autoReplacing.ContainsKey(candidate.Id)))
                .OrderBy(candidate => candidate.Id)
                .Take(AutoReplaceReconcileBatch)
                .Select(candidate => candidate.Id)
                .ToList();
        }

        if (jobIds.Count == 0)
        {
            return;
        }

        var replaced = 0;
        foreach (var jobId in jobIds)
        {
            var guarded = await pauseManager.TryRunSerialAutomaticActionAsync(async () =>
            {
                await using var replaceScope = scopeFactory.CreateAsyncScope();
                var replacement = replaceScope.ServiceProvider.GetRequiredService<ReplacementService>();
                return await replacement.ReplaceAutomaticallyAsync(jobId, cancellationToken);
            }, cancellationToken);
            if (!guarded.Started)
            {
                break;
            }

            var result = guarded.Value!;
            if (result.Kind == ReplacementResultKind.Success)
            {
                replaced++;
                logger.LogInformation("Job {JobId}: auto-replaced the original (library auto-replace, reconciled).", jobId);
            }
            else if (result.Kind == ReplacementResultKind.AlreadyCompleted)
            {
                // Already replaced concurrently; nothing left to do or record in the job log.
            }
            else if (result.Permanent)
            {
                // A permanently blocked replacement (the verified output vanished, the original is
                // gone, or a different optimised file occupies the destination) can never succeed on
                // retry. Reconciling it every cycle would loop forever and bury real warnings, so fail
                // it once. Replacement leaves the original untouched in each of these cases.
                if (!result.FailureAlreadyRecorded)
                    await CompleteAsync(jobId, JobStatus.Failed, error: result.Message);
                logger.LogWarning(
                    "Job {JobId}: auto-replace cannot complete ({Kind}): {Message}. Marked Failed (will not retry).",
                    jobId, result.Kind, result.Message);
            }
            else if (!AutoReplacePolicy.IsFault(result.Kind))
            {
                // A library rule declined this one on purpose — the file is still hardlinked. It
                // stays ReadyToReplace and will go through once that is no longer true, so this is
                // a state to be able to look up, not a fault to be told about every three seconds.
                logger.LogDebug(
                    "Job {JobId}: auto-replace deferred by a library rule: {Message}. Left ReadyToReplace.",
                    jobId, result.Message);
            }
            else
            {
                logger.LogWarning(
                    "Job {JobId}: auto-replace reconcile did not complete ({Kind}): {Message}. Left ReadyToReplace.",
                    jobId, result.Kind, result.Message);
            }
        }

        if (replaced > 0)
        {
            await NotifyAsync();
        }
    }

    private async Task DispatchAsync(CancellationToken stoppingToken)
    {
        if (Volatile.Read(ref _draining) != 0)
        {
            return;
        }

        var settings = await GetQueueSettingsAsync(stoppingToken);
        var limits = settings.EffectiveWorkloadSlots(Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

        List<QueuedJob> queued;
        HashSet<int> adaptiveLibraryIds = [];
        List<(int Id, WorkloadLane Lane)> delivered;
        Dictionary<int, (TimeOnly Start, TimeOnly End)> autoWindows;
        var availability = WorkerAvailability.Off;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var superResolution = await scope.ServiceProvider.GetRequiredService<SettingsStore>()
                .GetSuperResolutionOptionsAsync(stoppingToken);
            // A library's placement only means something while work can actually go elsewhere:
            // both the saved switch and deployment availability. Otherwise "only on workers" would hold a
            // job for a claim that the worker routes refuse, which is a stall nobody asked for.
            availability = await WorkerAvailability.ResolveAsync(
                db,
                settings.RemoteWorkersEnabled,
                scope.ServiceProvider.GetRequiredService<RemoteWorkersFeature>(),
                DateTimeOffset.UtcNow,
                stoppingToken);

            var placements = await db.Libraries
                .AsNoTracking()
                .Select(library => new { library.Id, library.WorkPlacement, library.SuperResolutionEnabled, library.SuperResolutionEngine,
                    library.SuperResolutionModel, library.SuperResolutionScale, library.DeinterlaceVideo, library.NoiseReduction, library.AudioTargetCodec })
                .ToDictionaryAsync(library => library.Id, library => library, stoppingToken);
            // Libraries whose jobs a worker cannot be offered until this machine has chosen a
            // per-title quality for them.
            var adaptiveLibraries = await db.Libraries
                .AsNoTracking()
                .Where(library => library.VideoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf)
                .Select(library => library.Id)
                .ToListAsync(stoppingToken);
            adaptiveLibraryIds = [.. adaptiveLibraries];
            delivered = await DeliveredWorkloadsAsync(db, stoppingToken);
            _nativeCapacityHolds.PruneExpired();
            queued = (await db.Jobs
                .AsNoTracking()
                .Where(job => job.Status == JobStatus.Queued)
                .Select(job => new
                {
                    job.Id,
                    job.ExecutionAttempt,
                    job.LibraryId,
                    job.Priority,
                    job.EnqueuedAt,
                    Kind = job.MediaFile != null ? job.MediaFile.MediaKind : MediaKind.Unknown,
                    FieldOrder = job.MediaFile != null ? job.MediaFile.FieldOrder : null,
                    IgnoreMediaActivity = job.Type == JobType.Calibration && job.IgnoreMediaActivity,
                    IgnoreLibraryWindow = job.Type != JobType.Normal,
                    QualityChosen = job.AdaptiveVideoQuality != null,
                    HonoursPlacement = true,
                    Interactive = job.Type != JobType.Normal,
                })
                .ToListAsync(stoppingToken))
                .Where(job => !StartupRecovery.BlocksDispatch(job.Id) && !_nativeCapacityHolds.IsHeld(job.Id, job.ExecutionAttempt))
                .Select(job => new QueuedJob(
                    job.Id,
                    job.LibraryId,
                    job.Priority,
                    job.EnqueuedAt,
                    job.IgnoreMediaActivity,
                    job.IgnoreLibraryWindow,
                    job.HonoursPlacement && job.LibraryId is { } libraryId
                        && placements.TryGetValue(libraryId, out var placement)
                        ? EffectivePlacement(placement.WorkPlacement, VideoFieldOrder.Deinterlaces(placement.DeinterlaceVideo, job.FieldOrder)
                            || NoiseReductionFilter.KeepsOnServer(placement.NoiseReduction, job.Kind)
                            || AudioTarget.KeepsOnServer(placement.AudioTargetCodec, job.Kind))
                        : WorkPlacement.Anywhere,
                    job.QualityChosen,
                    job.Kind,
                    WorkerRequired: job.Interactive && job.LibraryId is { } requiredId
                        && placements.TryGetValue(requiredId, out var required)
                        && required.WorkPlacement == WorkPlacement.WorkerOnly
                        && !VideoFieldOrder.Deinterlaces(required.DeinterlaceVideo, job.FieldOrder)
                        && !NoiseReductionFilter.KeepsOnServer(required.NoiseReduction, job.Kind)
                        && !AudioTarget.KeepsOnServer(required.AudioTargetCodec, job.Kind),
                    SuperResolution: job.LibraryId is { } upscalingId && placements.TryGetValue(upscalingId, out var upscaling)
                        ? SuperResolutionNeed(superResolution, upscaling.SuperResolutionEnabled, upscaling.SuperResolutionEngine,
                            upscaling.SuperResolutionModel, upscaling.SuperResolutionScale, job.Kind, replaceBound: !job.Interactive)
                        : null))
                .ToList();

            // A library that auto-optimises only runs its jobs inside its window; a library with
            // auto-optimise off has no window, so its (manually enqueued) jobs may run anytime.
            autoWindows = await db.Libraries
                .AsNoTracking()
                .Where(library => library.AutoEnqueueEnabled)
                .Select(library => new { library.Id, library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd })
                .ToDictionaryAsync(
                    library => library.Id,
                    library => (library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd),
                    stoppingToken);
        }

        var activity = await activityMonitor.GetActivityAsync(stoppingToken);
        var hasActivityBypass = queued.Any(job => job.IgnoreMediaActivity);
        var policy = EvaluateDispatchPolicy(settings, activity, hasActivityBypass);
        if (!policy.CanStart)
        {
            logger.LogDebug("Queue dispatch paused: {Reason}", policy.BlockedReason);
            return;
        }

        // Strict sidecar evidence uses a small independent lane: it must not wait for a long
        // container encode. Legacy delivered candidates still require full media verification
        // here and therefore take video capacity.
        var running = RunningSlots();
        foreach (var (jobId, lane) in delivered)
        {
            if (Volatile.Read(ref _draining) != 0
                || running.For(lane) >= limits.For(lane)
                || _running.ContainsKey(jobId)
                || await TryClaimDeliveredAsync(jobId, stoppingToken) is not { } executionAttempt)
            {
                continue;
            }

            var cts = new CancellationTokenSource();
            _running[jobId] = new ActiveWork(cts, lane);
            running = running.WithStarted(lane);
            _ = Task.Run(() => VerifyDeliveredAsync(jobId, executionAttempt, cts.Token), CancellationToken.None);
        }

        var nowLocal = TimeOnly.FromDateTime(DateTime.Now);
        var nowUtc = DateTimeOffset.UtcNow;

        // The window first, then placement — the order matters, and getting it the other way round
        // is why "prefer a worker" quietly never preferred one. PreferWorker gives a worker first
        // refusal for a few minutes, and that clock used to run from when the job was enqueued. A
        // library with an optimise window enqueues its work hours before that window opens, so the
        // hold expired while every job sat ineligible to run at all; by the time the window opened
        // the server was free to take the lot, and did. The hold now starts when a job first
        // becomes runnable, which is what it was always meant to mean.
        var withinWindow = JobScheduler.WithinLibraryWindows(queued, autoWindows, nowLocal);

        // Kept in memory rather than on the job: losing it across a restart simply restarts the
        // hold, which errs towards offering the work to a worker — the safe direction for a
        // setting whose whole purpose is to prefer one.
        foreach (var job in withinWindow)
        {
            _firstRunnableAt.TryAdd(job.Id, nowUtc);
        }
        PruneFirstRunnable(queued);

        // Every job a worker could take is now held for one, including those whose per-title
        // quality is still unchosen: the search travels with the job, so a worker can be offered it
        // before a quality exists. That was not true yesterday, and the exception carved out for it
        // then would now hand every adaptive job straight back to this machine — the exact stall it
        // was written to cure, inverted.
        var runnable = SelectLocallyRunnable(
            withinWindow,
            _firstRunnableAt,
            availability.RemoteWorkersOn,
            job => availability.CouldTake(job.SuperResolution),
            nowUtc);

        var toStart = JobScheduler.SelectJobsByWorkload(runnable, running, limits,
            mediaServicesActive: activity.Active, lastStartedLibraryId: _lastStartedLibraryId,
            lastStartedVideoClass: _lastStartedVideoClass);

        // Say why nothing started, when something plainly could have.
        //
        // Every gate above is individually reasonable and none of them logged, so a queue holding
        // ninety jobs with nothing running, nothing paused and no waiting reason on the status
        // endpoint was indistinguishable from a dispatcher that had simply stopped. Diagnosing it
        // from outside took three wrong guesses; naming the filter that emptied the list makes it
        // a fact instead. Logged once per cycle at Information, and only when the answer is
        // genuinely surprising — queued work, free capacity, and still nothing chosen.
        if (toStart.Count == 0 && queued.Count > 0 && runnable.Any(job =>
                running.Video < limits.Video ||
                (JobScheduler.LaneFor(job.Kind) == WorkloadLane.NonVideo && running.NonVideo < limits.NonVideo)))
        {
            // Throttled, because the loop runs every three seconds: a queue parked outside its
            // window overnight would otherwise write some thirty thousand identical lines and bury
            // everything worth reading. Logged when the answer changes, and once every five minutes
            // besides so a long stall still leaves a trail rather than one line at the start of it.
            var summary = $"{queued.Count}/{withinWindow.Count}/{runnable.Count}/{activity.Active}";
            var now = DateTimeOffset.UtcNow;
            if (summary != _lastIdleSummary || now - _lastIdleLoggedAt > TimeSpan.FromMinutes(5))
            {
                _lastIdleSummary = summary;
                _lastIdleLoggedAt = now;
                logger.LogInformation(
                "Queue: {Queued} queued, none started — {InWindow} inside their library window, "
                + "{Runnable} of those this machine may run ({Placement}), "
                + "{Startable} selected (media activity: {Activity})",
                queued.Count,
                withinWindow.Count,
                runnable.Count,
                withinWindow.Count == runnable.Count
                    ? "placement is not holding any back"
                    : $"{withinWindow.Count - runnable.Count} held for a worker",
                toStart.Count,
                activity.Active ? "streaming" : "idle");
            }
        }

        foreach (var (jobId, lane) in toStart)
        {
            if (Volatile.Read(ref _draining) != 0
                || _running.ContainsKey(jobId)
                || await TryClaimAsync(jobId, stoppingToken) is not { } executionAttempt)
            {
                continue;
            }

            var cts = new CancellationTokenSource();
            _running[jobId] = new ActiveWork(cts, lane);
            _lastStartedLibraryId = queued.First(job => job.Id == jobId).LibraryId;
            if (lane == WorkloadLane.Video)
                _lastStartedVideoClass = JobScheduler.LaneFor(queued.First(job => job.Id == jobId).Kind);
            _ = Task.Run(() => RunJobAsync(jobId, executionAttempt, cts.Token), CancellationToken.None);
        }
    }

    internal static async Task<List<(int Id, WorkloadLane Lane)>> DeliveredWorkloadsAsync(
        OptimisarrDbContext db, CancellationToken cancellationToken)
    {
        var ids = await db.Jobs.AsNoTracking()
            .Where(job => job.Status == JobStatus.AwaitingVerification)
            .OrderBy(job => job.Id)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);
        if (ids.Count == 0) return [];

        var leases = await db.JobLeases.AsNoTracking()
            .Where(lease => ids.Contains(lease.JobId) && lease.State == LeaseState.Completed)
            .Select(lease => new { lease.JobId, lease.AcquiredAt,
                HasStrictEvidence = lease.VerificationContractJson != null })
            .ToListAsync(cancellationToken);
        var latest = leases.GroupBy(lease => lease.JobId).ToDictionary(group => group.Key,
            group => group.OrderByDescending(lease => lease.AcquiredAt).First().HasStrictEvidence);
        return ids.Select(id => (id,
            latest.GetValueOrDefault(id) ? WorkloadLane.Evidence : WorkloadLane.Video)).ToList();
    }

    // Single-writer claim: only transition if still Queued, so a job can never start twice.
    private async Task<int?> TryClaimAsync(int jobId, CancellationToken cancellationToken)
    {
        await _dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var write = await db.BeginWriteAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null || job.Status != JobStatus.Queued)
            {
                return null;
            }

            PrepareForAttempt(job, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(cancellationToken);
            await write.CommitAsync(cancellationToken);
            return job.ExecutionAttempt;
        }
        catch (DedupeReservationConflictException)
        {
            return null;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// The worker whose completed lease delivered this job's candidate — the latest one, should a
    /// job ever have been delivered more than once. Ordered in memory: SQLite cannot ORDER BY a
    /// DateTimeOffset, which the first live delivery proved by failing here. A job holds at most a
    /// handful of leases, so loading them is cheap.
    /// </summary>
    internal static async Task<Worker?> DeliveringWorkerAsync(
        OptimisarrDbContext db,
        int jobId,
        CancellationToken cancellationToken) =>
        (await DeliveringLeaseAsync(db, jobId, cancellationToken))?.Worker;

    /// <summary>The lease under which the candidate now on disk was delivered: the latest completed one.</summary>
    internal static async Task<JobLease?> DeliveringLeaseAsync(
        OptimisarrDbContext db,
        int jobId,
        CancellationToken cancellationToken)
    {
        var completed = await db.JobLeases
            .AsNoTracking()
            .Include(lease => lease.Worker)
            .Where(lease => lease.JobId == jobId && lease.State == LeaseState.Completed)
            .ToListAsync(cancellationToken);

        return completed
            .OrderByDescending(lease => lease.AcquiredAt)
            .FirstOrDefault();
    }

    private async Task RecordWorkerProblemAsync(int workerId, string message, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var worker = await db.Workers.FirstOrDefaultAsync(w => w.Id == workerId, cancellationToken);
        if (worker is null)
        {
            return;
        }

        WorkerProblems.Record(worker, message, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }

    // Single-writer claim for a delivered candidate: only transition if still waiting, so two
    // dispatch cycles can never verify the same candidate at once.
    private async Task<int?> TryClaimDeliveredAsync(int jobId, CancellationToken cancellationToken)
    {
        await _dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var write = await db.BeginWriteAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null || job.Status != JobStatus.AwaitingVerification)
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            job.Status = JobStatus.Verifying;
            job.Progress = 0;
            job.StartedAt ??= now;
            job.UpdatedAt = now;
            job.ErrorMessage = null;
            job.FailureCategory = null;
            await db.SaveChangesAsync(cancellationToken);
            await write.CommitAsync(cancellationToken);
            return job.ExecutionAttempt;
        }
        catch (DedupeReservationConflictException)
        {
            return null;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Judges a delivered candidate against its lease snapshot. Strict sidecar results validate
    /// bound evidence without repeating media checks; older leases run the full server verification
    /// path. Neither route can replace a source until every required gate passes.
    /// </summary>
    internal async Task VerifyDeliveredAsync(int jobId, int executionAttempt, CancellationToken cancellationToken)
    {
        using var jobLog = jobLogs.EnterJob(jobId);
        try
        {
            string? candidatePath;
            string? sourceSha256;
            string? libraryRoot;
            JobLease? deliveredLease;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var facts = await db.Jobs
                    .AsNoTracking()
                    .Where(job => job.Id == jobId)
                    .Select(job => new { job.WorkOutputPath, job.SourceSha256 })
                    .FirstOrDefaultAsync(cancellationToken);
                candidatePath = facts?.WorkOutputPath;
                sourceSha256 = facts?.SourceSha256;
                deliveredLease = await DeliveringLeaseAsync(db, jobId, cancellationToken);
            }

            var deliveredBy = deliveredLease?.Worker;

            if (candidatePath is null || !File.Exists(candidatePath))
            {
                throw new AttemptContentChangedException("The delivered candidate is missing from the work directory, so it cannot be verified.");
            }

            if (deliveredBy is null)
            {
                await CompleteAsync(jobId, JobStatus.Failed,
                    error: "No completed lease records which worker delivered this candidate, so its encode contract cannot be rebuilt.");
                return;
            }

            // The executed encode plan, including its colour conversion, belongs to the lease.
            // A later settings edit or a different worker must not change the verification target.
            // Existing leases without a snapshot cannot be reconstructed safely after settings
            // or worker capabilities change. Keep their candidate and original for inspection.
            if (deliveredLease!.VerificationWorkJson is not { } frozen)
            {
                throw new InvalidOperationException(
                    "The worker assignment's frozen verification plan is missing. The original was kept; retry this job to create a new assignment.");
            }
            var work = JsonSerializer.Deserialize<JobWork?>(frozen, ReportJsonOptions);
            if (work is null)
            {
                await CompleteAsync(jobId, JobStatus.Failed, error: "Job or media file no longer exists.");
                return;
            }

            await using (var policyScope = scopeFactory.CreateAsyncScope())
            {
                var db = policyScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var library = await db.Libraries.AsNoTracking()
                    .Where(library => db.Jobs.Any(job => job.Id == jobId && job.LibraryId == library.Id))
                    .SingleOrDefaultAsync(cancellationToken);
                libraryRoot = library?.Path;
                work = work.Value with
                {
                    // The worker's byte limit and verification contract were fixed together at
                    // claim time. Applying a later library edit here could reject an output the
                    // worker was told to produce, or accept one the worker was told to stop.
                    AutoReplace = AutoReplacePolicy.ReplacesAutomatically(library?.AutoReplace ?? false, library?.MoveOnComplete ?? false),
                    MoveOnComplete = library?.MoveOnComplete ?? false,
                    TargetFolder = library?.TargetFolder,
                    MoveOverwrite = library?.MoveOverwrite ?? false
                };
            }

            // Stops before verification, so a vanished source can never lead to a replacement. The
            // delivered candidate is kept in the work directory either way.
            ThrowIfSourceMissing(work.Value.Original.Path, libraryRoot);

            await WithJobAsync(jobId, job => job.VideoEncoder = work.Value.VideoEncoder, cancellationToken);

            // The worker's own VMAF measurement stands in for this machine's only when it is bound
            // to these exact bytes and this policy. Anything less is measured again here, and the
            // worker's card says why its evidence was not taken.
            var delivered = DeliveredQualityEvidence.Resolve(deliveredLease!, sourceSha256, work.Value.VerificationPolicy);
            RemoteVerificationEvidence? fullEvidence = null;
            if (deliveredLease!.VerificationContractJson is { } verificationJson)
            {
                var contract = JsonSerializer.Deserialize<RemoteVerificationContract>(verificationJson, ReportJsonOptions)
                    ?? throw new InvalidOperationException("The full verification contract is missing.");
                fullEvidence = deliveredLease.VerificationEvidenceJson is { } evidenceJson
                    ? JsonSerializer.Deserialize<RemoteVerificationEvidence>(evidenceJson, ReportJsonOptions) : null;
                var objections = RemoteVerificationEvidenceValidator.Validate(
                    contract, fullEvidence, sourceSha256, deliveredLease.DeliveredSha256);
                if (objections.Count > 0)
                    throw new InvalidOperationException("Sidecar-only verification failed: " + string.Join(" ", objections));
                if (work.Value.VerificationPolicy.RequiresVmaf(work.Value.Spec.Kind, work.Value.Original.VideoReencoded)
                    && delivered.Accepted is null)
                    throw new InvalidOperationException("Sidecar-only verification requires valid worker VMAF evidence. Server fallback is disabled.");
            }
            if (delivered.WasAsked && delivered.Accepted is null
                && work.Value.VerificationPolicy.RequiresVmaf(work.Value.Spec.Kind, work.Value.Original.VideoReencoded))
            {
                // The worker's card keeps only its latest problem, and a later verdict overwrites
                // this one within minutes. The log is where the reason survives.
                logger.LogWarning(
                    "Job {JobId}: quality evidence from {Worker} was not accepted, measuring VMAF locally: {Objections}",
                    jobId, deliveredBy.Name,
                    delivered.Objections.Count > 0 ? string.Join(" ", delivered.Objections) : "no evidence was returned");
                await RecordWorkerProblemAsync(
                    deliveredBy.Id,
                    $"Its quality evidence for {Path.GetFileName(work.Value.Original.Path)} was not accepted, so this server measured VMAF itself: "
                    + (delivered.Objections.Count > 0 ? string.Join(" ", delivered.Objections) : "no evidence was returned."),
                    cancellationToken);
            }

            if (delivered.Accepted is not null)
            {
                logger.LogInformation(
                    "Job {JobId}: quality evidence from {Worker} accepted; VMAF will not be re-measured here",
                    jobId, deliveredBy.Name);
            }
            await FileContentIdentity.RequireMatchAsync(candidatePath, deliveredLease.DeliveredSha256,
                "The delivered candidate changed or became unavailable after upload.", cancellationToken);
            if (work.Value.SuperResolution is not null
                && MissingAttachments(
                    await ProbeSuperResolutionSourceAsync(work.Value.Original.Path, cancellationToken),
                    await ProbeSuperResolutionSourceAsync(candidatePath, cancellationToken),
                    candidatePath) is { } missingAttachments)
            {
                throw new InvalidOperationException(missingAttachments);
            }
            // The worker's measurements stay bound to the bytes it delivered; only the movie box's tags change.
            await CopyMovieTagsAsync(work.Value, candidatePath, cancellationToken);
            var disposition = await VerifyAndFinishAsync(
                jobId, executionAttempt, candidatePath, work.Value, cancellationToken,
                // A worker's hardware decode can corrupt frames as a local one can; the retry
                // cannot happen on the worker, so it is a requeue with software decode required.
                softwareDecodeRetryAvailable: deliveredLease!.HardwareDecoder is not null,
                remoteQuality: delivered.Accepted,
                remoteEvidence: fullEvidence,
                encodedRemotely: true);
            if (disposition == VerificationDisposition.RetryWithSoftwareDecode)
            {
                if (!await RetryAfterCleanupAsync(jobId, executionAttempt, candidatePath, job =>
                    JobAttemptHistory.RequeueAfterRejectedCandidate(
                        job, deliveredBy.Name, deliveredLease.HardwareDecoder, DateTimeOffset.UtcNow), cancellationToken)) return;
                logger.LogWarning(
                    "Job {JobId}: the candidate {Worker} decoded with {Decoder} showed decoder corruption; requeued to be encoded with software decode",
                    jobId, deliveredBy.Name, deliveredLease.HardwareDecoder);
                await RecordWorkerProblemAsync(
                    deliveredBy.Id,
                    $"Its {deliveredLease.HardwareDecoder} decode of {Path.GetFileName(work.Value.Original.Path)} produced corrupt frames; the job was requeued to decode in software.",
                    cancellationToken);
                return;
            }

            await RecordDeliveredVerdictAsync(jobId, deliveredBy.Id, cancellationToken);
        }
        catch (JobNoLongerEligibleException ex)
        {
            await CompleteAsync(jobId, JobStatus.Cancelled, error: $"Skipped before verifying: {ex.Message}");
            logger.LogInformation("Job {JobId}: skipped before verifying — {Reason}", jobId, ex.Message);
        }
        catch (OperationCanceledException)
        {
            await HandleCancelledAsync(jobId, executionAttempt);
        }
        catch (Exception ex) when (OwnedPreparationFailure.IsDeferral(ex))
        {
            logger.LogWarning("Job {JobId}: attempt deferred; files and evidence were retained. {Reason}", jobId, ex.Message);
            await FinishOwnedPreparationDeferredAsync(jobId, executionAttempt, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} failed while verifying a delivered candidate", jobId);
            if (await CompleteAsync(jobId, JobStatus.Failed, error: ex.Message, executionAttempt: executionAttempt,
                countFailure: ex is not LibraryUnavailableException))
                await NotifyJobFailedAsync(jobId, ex.Message);
        }
        finally
        {
            if (_running.TryRemove(jobId, out var work))
            {
                work.Cancellation.Dispose();
            }
            await NotifyAsync();
            Wake();
        }
    }

    /// <summary>
    /// A delivered candidate that failed verification is the worker's problem to hear about, on
    /// its own card: the worker itself only ever learns that its upload was accepted.
    /// </summary>
    private async Task RecordDeliveredVerdictAsync(int jobId, int workerId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var verdict = await db.Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => new { job.Status, job.ErrorMessage, Path = job.MediaFile != null ? job.MediaFile.RelativePath : null })
            .FirstOrDefaultAsync(cancellationToken);
        if (verdict is null || verdict.Status != JobStatus.Failed)
        {
            return;
        }

        var worker = await db.Workers.FirstOrDefaultAsync(w => w.Id == workerId, cancellationToken);
        if (worker is null)
        {
            return;
        }

        WorkerProblems.Record(
            worker,
            WorkerProblems.FailedVerification(verdict.Path, jobId, verdict.ErrorMessage),
            DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Whether a job whose per-title quality has just been chosen should go back to the queue for a
    /// worker rather than being encoded here.
    ///
    /// <para>Only when a worker could actually take it. A preference that stalled a library because
    /// nothing was listening would be worse than ignoring the preference, so an absent, drained or
    /// incapable fleet means this machine simply carries on.</para>
    /// </summary>
    /// <summary>
    /// Expresses one candidate quality as commands the worker holding this job can run.
    ///
    /// <para>Built here rather than in the endpoint because it needs the job's spec, its encoder and
    /// the source's picture — the same facts <see cref="PrepareRemoteWorkAsync"/> assembles to build
    /// an assignment. The endpoint asks for a candidate and gets commands; it never learns what a
    /// sample encode looks like.</para>
    ///
    /// <para>Null when the search cannot be expressed at all: no quality gate, no readable source
    /// picture, no windows. The caller then leaves the job to be searched locally, which is the
    /// behaviour that existed before any of this.</para>
    /// </summary>
    public async Task<AdaptiveSearchStep?> PlanAdaptiveStepAsync(
        int jobId,
        int quality,
        WorkerCapabilities worker,
        CancellationToken cancellationToken,
        string? vmafModel = null)
    {
        // Loaded for the worker that will run it, never for this machine. Resolving the encoder
        // from this server's probe would plan the search on the wrong encoder entirely — the exact
        // mistake moving the search was meant to end — and on a server whose probe offers nothing
        // for the target codec it throws instead, which is how a test caught it.
        JobWork? work;
        try
        {
            work = await LoadWorkAsync(jobId, new EncodePlacement(worker), cancellationToken);
        }
        catch (InvalidOperationException)
        {
            // No encoder this worker can use for the target codec. The caller refuses the job,
            // which leaves it to be searched and encoded here.
            return null;
        }
        catch (JobNoLongerEligibleException)
        {
            // The file went while the worker was searching, for example a media manager's upgrade.
            // The caller refuses the report, and the next dispatch skips the job with its reason.
            return null;
        }

        // A deinterlaced or denoised job stays here, so a search already out on a worker stops rather than
        // measure samples against a reference the worker cannot filter the same way.
        if (work is not { } loaded
            || loaded.Spec.VideoCodec is null
            || loaded.VideoEncoder is null
            || loaded.Spec.Deinterlace
            || loaded.Spec.Denoise != NoiseReduction.Off
            || loaded.SourcePicture is not { } source)
        {
            return null;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        // The interface, not the concrete service. Both resolve to the same singleton in the
        // running app; asking for the abstraction is what lets the offered search be proven in a
        // test, which is the half of this feature that was left unproven because it could not be.
        var sourceProbe = await scope.ServiceProvider
            .GetRequiredService<IMediaProbeService>()
            .ProbeAsync(loaded.Original.Path, cancellationToken);

        // The primary picture timeline, not the container's. A subtitle or attachment stream can
        // extend a container well past the programme, and a window planned on that can land after
        // the last frame and produce an empty, unscorable sample.
        var samplingDuration = MediaTimelineDuration.Resolve(
            MediaKind.Video,
            sourceProbe.VideoDurationSeconds,
            loaded.DurationSeconds);
        if (samplingDuration is not > 0)
        {
            return null;
        }

        return AdaptiveSearchPlanner.Plan(
            quality,
            loaded.Spec,
            loaded.VideoEncoder,
            Path.GetExtension(loaded.Spec.OutputPath),
            VmafWindowPlanner.PlanAdaptive(samplingDuration.Value),
            loaded.VerificationPolicy,
            source.Width,
            source.Height,
            loaded.Original.IsHdr,
            loaded.Original.HdrConvertedToSdr,
            samplingDuration,
            // The job's own rate is empty on this path; the probe just made is the authority, as
            // it is for the final measurement. Without a rate neither side gets a common grid.
            loaded.Spec.TargetFrameRate ?? loaded.VideoFrameRate ?? sourceProbe.VideoFrameRate,
            ContainerLeadSeconds(sourceProbe),
            loaded.Spec.CropTo,
            loaded.Spec.FrameRate,
            vmafModel ?? loaded.Original.VmafModel);
    }

    /// <summary>
    /// The facts a worker quality-search exchange needs about a job: what its evidence is
    /// judged by, which quality its encoder searches around, and the source-size policy.
    ///
    /// <para>These come from the job's work resolved for that worker. Rebuilding an approximate
    /// policy from the contract's two thresholds would leave out the catastrophic floor and judge
    /// a remote search more leniently. Taking the requested quality instead of the worker's effective
    /// one would bracket around a different number than the assignment planned.</para>
    /// </summary>
    public async Task<(VerificationPolicy Policy, int Baseline, bool BypassSizePreflight)?> GetSearchContextAsync(
        int jobId, WorkerCapabilities worker, CancellationToken cancellationToken)
    {
        // Use the same encoder placement that planned the sample commands. A worker may support
        // HEVC even when this server has no local HEVC encoder, and quality scales differ.
        JobWork? work;
        try
        {
            work = await LoadWorkAsync(jobId, new EncodePlacement(worker), cancellationToken);
        }
        catch (Exception ex) when (ex is JobNoLongerEligibleException or LibraryUnavailableException)
        {
            // The file disappeared or became unreachable mid-search; the caller refuses the report.
            return null;
        }

        return work is { VideoQuality: { } quality }
            ? (work.Value.VerificationPolicy, quality.Effective, work.Value.BypassSizePreflight)
            : null;
    }

    internal async Task RunJobAsync(int jobId, int executionAttempt, CancellationToken cancellationToken)
    {
        using var jobLog = jobLogs.EnterJob(jobId);
        var nativeReservations = new List<IDisposable>();
        try
        {
            var work = await LoadWorkAsync(jobId, cancellationToken);
            if (work is null)
            {
                await CompleteAsync(jobId, JobStatus.Failed, error: "Job or media file no longer exists.");
                return;
            }

            // Planning checked the source too; this closes the moment between planning and
            // starting the encode, before a pointless hardware-encoder init.
            await ThrowIfSourceMissingAsync(jobId, work.Value.Original.Path, cancellationToken);

            // Pre-flight eligibility re-check: a job can sit in a long backlog while the library's
            // rules tighten (e.g. the already-efficient-source floor) or the file gains an optimised
            // sibling. Re-evaluate against the current rules and skip rather than burn an encode the
            // size-saving gate would only reject. Previews always run — they exist to show settings.
            if (!work.Value.IsDisposable)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var candidates = scope.ServiceProvider.GetRequiredService<CandidateService>();
                var decision = await candidates.EvaluateFileAsync(work.Value.MediaFileId, cancellationToken);
                if (decision is { IsEligible: false })
                {
                    await CompleteAsync(jobId, JobStatus.Cancelled,
                        error: $"Skipped before encoding: {decision.Reason}");
                    logger.LogInformation(
                        "Job {JobId}: skipped before encoding — {Reason}", jobId, decision.Reason);
                    return;
                }

                if (await RefusedForSaveFolderAsync(jobId, cancellationToken))
                {
                    return;
                }

                if (work.Value.Spec.Kind == MediaKind.Video
                    && await HeldBySourceTimelineAsync(jobId, work.Value.Original.Path, cancellationToken))
                {
                    return;
                }
            }

            if (!work.Value.IsDisposable)
            {
                var sourceHash = await FileContentIdentity.HashAttemptAsync(work.Value.Original.Path,
                    "The source is unavailable for this attempt.", cancellationToken);
                await WithJobAsync(jobId, job =>
                {
                    job.SourceSha256 = sourceHash;
                    job.VerifiedSourceSha256 = null;
                    job.VerifiedOutputSha256 = null;
                }, cancellationToken);
            }

            var preparedWork = work.Value;
            await WithJobAsync(jobId, job => job.VmafModel = preparedWork.Original.VmafModel, cancellationToken);
            // A super-resolution job keeps the library's fixed quality: the adaptive search
            // samples the normal encode, whose size and quality say nothing about the upscaled
            // candidate, and its size forecast would only reject a job that was never predicted.
            var superResolution = preparedWork.SuperResolution;
            var superResolutionPlanned = superResolution is not null;
            if (superResolution is { } choice)
            {
                // The candidate is the source scaled by the engine's ratio, judged by the library's
                // quality check with the size gates off; a person approves every upscaled replacement.
                preparedWork = PrepareSuperResolutionWork(preparedWork, choice.Options, choice.QualityCheck);
            }
            // Recorded per attempt, so a later ordinary attempt is not held for review as an upscale.
            await WithJobAsync(jobId, job =>
            {
                job.SuperResolutionApplied = superResolutionPlanned;
                job.SuperResolutionRun = superResolution?.Options.RunDescription;
            }, cancellationToken);
            if (preparedWork.IsDisposable && !preparedWork.IsCalibration)
            {
                // A local preview runs the per-title video search itself; the others never run here.
                var skipped = SkippedPreviewSearches(preparedWork,
                    adaptiveVideo: preparedWork.VideoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf, videoSearchRuns: true);
                await WithJobAsync(jobId, job => job.SkippedQualitySearches = skipped, cancellationToken);
            }
            if (!superResolutionPlanned && ShouldSelectAdaptiveQuality(
                preparedWork.VideoQualityStrategy,
                preparedWork.Spec.VideoCodec is not null,
                preparedWork.VideoQuality is not null,
                preparedWork.AdaptiveVideoQuality is not null,
                preparedWork.IsCalibration))
            {
                var selection = await SelectAdaptiveQualityAsync(jobId, executionAttempt, preparedWork, cancellationToken);
                if (selection is null)
                {
                    // The samples rejected the size prediction before any full output existed.
                    return;
                }
                preparedWork = selection.Value;
                // The sample result belongs to this encoder. Worker-first placement already had
                // its head start before this machine claimed the job; handing the chosen quality
                // to a different encoder would discard the proof the search just gathered.
            }

            if (!preparedWork.IsDisposable && (preparedWork.Spec.Kind == MediaKind.Audio && preparedWork.AdaptiveAudioQuality
                || preparedWork.Spec.Kind == MediaKind.Image && preparedWork.AdaptiveImageQuality))
            {
                var selection = await SelectPerceptualQualityAsync(jobId, executionAttempt, preparedWork, nativeReservations, cancellationToken);
                if (selection is null) return;
                preparedWork = selection.Value;
            }

            if (!preparedWork.IsDisposable && preparedWork.AdaptiveSoundtrackQuality
                && preparedWork.Spec.Kind == MediaKind.Video && preparedWork.Spec.AudioEncoder is not null && !preparedWork.Spec.VideoOnly)
            {
                preparedWork = await SelectSoundtrackQualityAsync(jobId, executionAttempt, preparedWork, nativeReservations, cancellationToken);
            }

            var (spec, arguments) = preparedWork;
            var hardwareEncoder = IsHardwareEncoder(work.Value.VideoEncoder);
            var maxCandidateBytes = SizeBudget.MaxCandidateBytes(
                preparedWork.Original.SizeBytes,
                preparedWork.VerificationPolicy.RequireSizeReduction,
                preparedWork.IsDisposable,
                spec.Kind,
                videoReencoded: spec.VideoCodec is not null,
                preparedWork.VerificationPolicy.MinimumSizeSavingPercent);
            var minCandidateBytes = SizeBudget.MinCandidateBytes(
                preparedWork.Original.SizeBytes,
                preparedWork.VerificationPolicy.RequireSizeReduction,
                preparedWork.IsDisposable,
                spec.Kind,
                videoReencoded: spec.VideoCodec is not null,
                preparedWork.VerificationPolicy.MaximumSizeSavingPercent);
            await BeginTranscodeAsync(
                jobId,
                spec,
                arguments,
                preparedWork.VideoEncoder,
                preparedWork.VideoQuality,
                cancellationToken);
            await NotifyAsync();

            // A clipped preview only encodes the clip window, so progress is measured against that,
            // not the full runtime (otherwise the bar would barely move then jump to done).
            var progressDuration = spec.ClipSeconds is { } clip && (work.Value.DurationSeconds is not { } d || clip < d)
                ? clip
                : work.Value.DurationSeconds;
            // A frame-rate cap emits fewer frames than the source holds; progress is counted in
            // frames emitted, so the estimate is scaled to what survives the decimation.
            var expectedFrameCount = FrameRatePlanner.ScaleFrameCount(
                FfmpegProgressCalculator.ExpectedFramesForWindow(
                    work.Value.FrameCount,
                    work.Value.DurationSeconds,
                    progressDuration,
                    work.Value.VideoFrameRate),
                work.Value.VideoFrameRate,
                spec.TargetFrameRate);

            // A library opted into super-resolution runs a three-stage pipeline (extract →
            // engine → reassemble) that produces the same candidate the single-command encode
            // would; everything after this point — size handling, verification, replacement —
            // is unchanged. Disabled libraries, previews and non-video jobs never enter it.
            FfmpegRun run;
            if (superResolution is { } frozenSuperResolution)
            {
                run = await RunSuperResolutionAsync(jobId, preparedWork, frozenSuperResolution.Options, cancellationToken);
            }
            else
            {
                run = await RunFfmpegAsync(
                    jobId,
                    spec.OutputPath,
                    arguments,
                    progressDuration,
                    expectedFrameCount,
                    hardwareEncoder,
                    cancellationToken,
                    maxCandidateBytes: maxCandidateBytes,
                    minCandidateBytes: minCandidateBytes,
                    ffmpegOverride: spec.Kind == MediaKind.Image ? transcodeOptions.EffectiveImageFfmpeg : null);
            }

            // Hardware decode and hardware tone-map support vary by source, driver, and FFmpeg
            // build. Retry a recognised setup failure once with the established software path.
            if (run.ExitCode != 0
                && !run.SizeGateFailed
                && preparedWork.SoftwareFallbackArguments is { } softwareArguments
                && (preparedWork.UsedHardwareDecode
                        && HardwareDecodeFallback.ShouldRetryInSoftware(run.Log ?? run.Error, arguments)
                    || preparedWork.UsedHardwareToneMap
                        && HardwareToneMapFallback.ShouldRetryInSoftware(run.Log ?? run.Error)))
            {
                logger.LogWarning(
                    "Job {JobId}: hardware decode or tone mapping failed; retrying with the software path. ffmpeg: {Error}",
                    jobId, run.Error);
                if (!await RetryAfterCleanupAsync(jobId, executionAttempt, spec.OutputPath, _ => { }, cancellationToken,
                    rejectedError: FfmpegErrorInterpreter.Explain(run.Error) ?? run.Error)) return;
                arguments = softwareArguments;
                preparedWork = preparedWork with
                {
                    Arguments = arguments,
                    SoftwareFallbackArguments = null,
                    UsedHardwareDecode = false,
                    UsedHardwareToneMap = false,
                };
                await BeginTranscodeAsync(
                    jobId,
                    spec,
                    arguments,
                    preparedWork.VideoEncoder,
                    preparedWork.VideoQuality,
                    cancellationToken);
                run = await RunFfmpegAsync(
                    jobId,
                    spec.OutputPath,
                    arguments,
                    progressDuration,
                    expectedFrameCount,
                    hardwareEncoder,
                    cancellationToken,
                    maxCandidateBytes: maxCandidateBytes,
                    minCandidateBytes: minCandidateBytes,
                    ffmpegOverride: spec.Kind == MediaKind.Image ? transcodeOptions.EffectiveImageFfmpeg : null);
            }

            // QSV stops at the same frame every time on a source whose picture times jump, so the
            // job goes back to the queue to be planned afresh with another encoder. The flag it
            // sets keeps QSV from being chosen again, so this cannot loop.
            if (StoppedOnQsvTimestamps(preparedWork.VideoEncoder, run))
            {
                logger.LogWarning(
                    "Job {JobId}: Intel QSV stopped on this source's timestamps; queuing it again without QSV. ffmpeg: {Error}",
                    jobId, run.Error);
                await QueueWithoutIntelQsvAsync(jobId, executionAttempt, spec.OutputPath, run.Log, run.Error);
                return;
            }

            if (run.ExitCode == 0)
            {
                await PrepareOutputForVerificationAsync(jobId, preparedWork, cancellationToken);

                var disposition = await VerifyAndFinishAsync(
                    jobId,
                    executionAttempt,
                    spec.OutputPath,
                    preparedWork,
                    cancellationToken,
                    softwareDecodeRetryAvailable: preparedWork.UsedHardwareDecode
                        && preparedWork.SoftwareFallbackArguments is not null);
                if (disposition == VerificationDisposition.RetryWithSoftwareDecode)
                {
                    // One more encode, with the universal software decoder feeding the same encoder.
                    // The retried work cannot fall back again, so this cannot loop.
                    if (!await RetryAfterCleanupAsync(jobId, executionAttempt, spec.OutputPath,
                        job => ResetForSoftwareDecode(job, DateTimeOffset.UtcNow), cancellationToken)) return;
                    arguments = preparedWork.SoftwareFallbackArguments!;
                    var retriedWork = preparedWork with
                    {
                        Arguments = arguments,
                        SoftwareFallbackArguments = null,
                        UsedHardwareDecode = false,
                        UsedHardwareToneMap = false,
                        SoftwareDecodeRetryReason = HardwareDecodeFallback.SoftwareDecodeRetryReason
                    };
                    await BeginTranscodeAsync(
                        jobId,
                        spec,
                        arguments,
                        preparedWork.VideoEncoder,
                        preparedWork.VideoQuality,
                        cancellationToken);
                    await NotifyAsync();
                    run = await RunFfmpegAsync(
                        jobId,
                        spec.OutputPath,
                        arguments,
                        progressDuration,
                        expectedFrameCount,
                        hardwareEncoder,
                        cancellationToken,
                        maxCandidateBytes: maxCandidateBytes,
                        minCandidateBytes: minCandidateBytes);
                    if (run.ExitCode == 0)
                    {
                        await PrepareOutputForVerificationAsync(jobId, retriedWork, cancellationToken);
                        await VerifyAndFinishAsync(jobId, executionAttempt, spec.OutputPath, retriedWork, cancellationToken);
                    }
                    else if (StoppedOnQsvTimestamps(preparedWork.VideoEncoder, run))
                    {
                        await QueueWithoutIntelQsvAsync(jobId, executionAttempt, spec.OutputPath, run.Log, run.Error);
                    }
                    else
                    {
                        await FailFromFfmpegRunAsync(jobId, executionAttempt, spec.OutputPath, run);
                    }
                }
            }
            else
            {
                await FailFromFfmpegRunAsync(jobId, executionAttempt, spec.OutputPath, run);
            }
        }
        catch (JobNoLongerEligibleException ex)
        {
            await CompleteAsync(jobId, JobStatus.Cancelled, error: $"Skipped before encoding: {ex.Message}");
            logger.LogInformation("Job {JobId}: skipped before encoding — {Reason}", jobId, ex.Message);
        }
        catch (OperationCanceledException)
        {
            await HandleCancelledAsync(jobId, executionAttempt);
        }
        catch (Exception ex) when (OwnedPreparationFailure.IsDeferral(ex))
        {
            logger.LogWarning("Job {JobId}: attempt deferred; files and evidence were retained. {Reason}", jobId, ex.Message);
            await FinishOwnedPreparationDeferredAsync(jobId, executionAttempt, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} failed", jobId);
            if (await CompleteAsync(jobId, JobStatus.Failed, error: ex.Message, executionAttempt: executionAttempt,
                countFailure: ex is not LibraryUnavailableException))
                await NotifyJobFailedAsync(jobId, ex.Message);
        }
        finally
        {
            foreach (var reservation in nativeReservations.AsEnumerable().Reverse()) reservation.Dispose();
            if (_running.TryRemove(jobId, out var work))
            {
                work.Cancellation.Dispose();
            }
            await NotifyAsync();
            Wake(); // a slot just freed up
        }
    }

    internal static VerificationPolicy InteractiveVerificationPolicy(VerificationPolicy policy, bool calibration, MediaKind kind) =>
        calibration ? policy with
        {
            RequireSizeReduction = false, QualityGateEnabled = false, MeasureVmaf = kind == MediaKind.Video,
            AudioLoudnessGateEnabled = false, AudioClippingGateEnabled = false, AudioQualityGateEnabled = false,
            SoundtrackQualityGateEnabled = false, ImageQualityGateEnabled = false
        } : policy with { RequireSizeReduction = false };

    private static SkippedQualitySearch SkippedPreviewSearches(JobWork work, bool adaptiveVideo, bool videoSearchRuns) =>
        PreviewQualitySearch.Skipped(work.Spec.Kind, work.AdaptiveAudioQuality, work.AdaptiveImageQuality,
            work.AdaptiveSoundtrackQuality, work.Spec.AudioEncoder is not null && !work.Spec.VideoOnly, adaptiveVideo, videoSearchRuns,
            work.RealJobUpscales);

    internal static bool ShouldSelectAdaptiveQuality(
        VideoQualityStrategy strategy,
        bool hasVideoCodec,
        bool hasVideoQuality,
        bool hasAdaptiveQuality,
        bool isCalibration) =>
        strategy == VideoQualityStrategy.AdaptiveVmaf
        && hasVideoCodec
        && hasVideoQuality
        && !hasAdaptiveQuality
        // Calibration already prepares three exact source scenes for each concrete preset. Running
        // a second early/middle/late search inside every scene both multiplies the work and changes
        // the quality being compared. Its normal clip verification still measures VMAF after encode.
        && !isCalibration;

    // This snapshot is persisted on a strict sidecar lease and deserialized after delivery. Keep
    // the nested type visible to System.Text.Json so a restart cannot lose the frozen assignment.
    internal readonly record struct JobWork(
        TranscodeSpec Spec,
        IReadOnlyList<string> Arguments,
        string? VideoEncoder,
        EncoderQuality? VideoQuality,
        bool IsDisposable,
        bool IsCalibration,
        double? DurationSeconds,
        int? FrameCount,
        double? VideoFrameRate,
        bool MoveOnComplete,
        string? TargetFolder,
        bool MoveOverwrite,
        int MediaFileId,
        OriginalSnapshot Original,
        VerificationPolicy VerificationPolicy,
        VideoQualityStrategy VideoQualityStrategy,
        WorkPlacement Placement,
        int? AdaptiveVideoQuality,
        bool AutoReplace,
        int CpuThreadLimit,
        bool HardwareDecodeRequested,
        bool HardwareToneMapRequested,
        // Equivalent command using software decode and the established software tone-map. It is
        // present only when the primary command used a hardware path that can safely fall back.
        IReadOnlyList<string>? SoftwareFallbackArguments = null,
        bool UsedHardwareDecode = false,
        bool UsedHardwareToneMap = false,
        // The inventory's picture size, when it has one. A remote assignment names the VMAF
        // model from it so the worker's evidence can be held to the model this machine would use.
        PictureSize? SourcePicture = null,
        // Why this work is a second encode of the same job, when it is one; carried into the
        // verification report's context so the record explains itself.
        string? SoftwareDecodeRetryReason = null,
        bool BypassSizePreflight = false,
        bool AdaptiveAudioQuality = false,
        bool AdaptiveImageQuality = false,
        PerceptualSearchSummary? PerceptualSearch = null,
        bool AdaptiveSoundtrackQuality = false,
        SoundtrackSearchSummary? SoundtrackSearch = null,
        int PerceptualRetryCount = 0,
        string? SourcePixelFormat = null,
        PreparedWorkerSample? WorkerSample = null,
        SuperResolutionChoice? SuperResolution = null,
        // A preview never upscales, but must not describe searches the real, upscaled job skips.
        bool RealJobUpscales = false)
    {
        public void Deconstruct(out TranscodeSpec spec, out IReadOnlyList<string> arguments)
        {
            spec = Spec;
            arguments = Arguments;
        }
    }

    private static VerificationPolicy ResolveVerificationPolicy(
        VerificationPolicy baseline,
        Optimisarr.Data.Library? library) =>
        VerificationPolicyResolver.Resolve(
            baseline,
            new VerificationPolicyOverrides(
                library?.VmafQualityGateEnabled,
                library?.MinVmafHarmonicMean,
                library?.MinVmafMin,
                library?.MinVmafCatastrophicMin,
                library?.ClipVmafEnabled,
                library?.VmafFrameSubsample,
                library?.DurationTolerancePercent,
                library?.RequireAudioRetained,
                library?.RequireSubtitlesRetained,
                library?.RequireSizeReduction,
                library?.AudioLoudnessGateEnabled,
                library?.MaxLoudnessDriftLufs,
                library?.AudioClippingGateEnabled,
                library?.MaxTruePeakDbtp,
                library?.ImageQualityGateEnabled,
                library?.MinimumImageSsim,
                library?.ImageMetadataGateEnabled,
                library?.MinimumSizeSavingPercent,
                library?.MaximumSizeSavingPercent,
                library?.AudioQualityReportingEnabled,
                library?.AudioQualityGateEnabled,
                library?.MaximumAudioQualityDistance,
                library?.SoundtrackQualityReportingEnabled,
                library?.SoundtrackQualityGateEnabled,
                library?.MaximumSoundtrackQualityDistance,
                ImagePerceptualReportingEnabled: library?.ImagePerceptualReportingEnabled,
                ImagePerceptualGateEnabled: library?.ImagePerceptualGateEnabled,
                MinimumImagePerceptualScore: library?.MinimumImagePerceptualScore));

    /// <summary>
    /// Finishes a successful encode's file before it is verified, so the file verified is the file
    /// kept: an M4A's tags and marker (#593), an MP4-family video's own tags and cover art (#598), a
    /// trimmed MP3's own tags and marker (#595), and an image's metadata and marker.
    /// </summary>
    internal async Task PrepareOutputForVerificationAsync(int jobId, JobWork work, CancellationToken cancellationToken)
    {
        if (FfmpegCommandBuilder.WritesTagsAfterEncode(work.Spec))
            await WriteMp4TagsAsync(jobId, work.Original.Path, work.Spec.OutputPath, cancellationToken);
        await CopyMovieTagsAsync(work, work.Spec.OutputPath, cancellationToken);

        // Unlike an M4A's, these are the file's only tags: without them the job stops here with the
        // reason, rather than at verification as a list of every tag lost.
        if (FfmpegCommandBuilder.WritesId3AfterEncode(work.Spec))
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var problem = await scope.ServiceProvider.GetRequiredService<MusicTagService>().SpliceId3TagsAsync(
                work.Original.Path, work.Spec.OutputPath, OptimisedMarkerValue, cancellationToken);
            if (problem is not null)
                throw new InvalidOperationException($"The trimmed MP3's own tags could not be put back: {problem}.");
        }

        // Stamp the portable marker on an image *before* verification, so the file that is
        // verified and replaced is the final, marked file. ffmpeg drops -metadata for
        // stills, so this is done out-of-band with exiftool; a failure only loses marker
        // portability (the DB history still prevents re-optimisation), so it never blocks.
        if (work.Spec.Kind == MediaKind.Image)
        {
            if (!await imageMarker.CopyMetadataAsync(
                    work.Original.Path, work.Spec.OutputPath, cancellationToken))
            {
                logger.LogWarning(
                    "Job {JobId}: could not copy source EXIF/ICC metadata; the default metadata " +
                    "verification gate will reject the output if the source carried either.", jobId);
            }

            if (!await imageMarker.WriteAsync(work.Spec.OutputPath, OptimisedMarkerValue, cancellationToken))
            {
                logger.LogWarning(
                    "Job {JobId}: could not write the portable image marker (exiftool missing or failed); " +
                    "re-optimisation is still prevented by the database.", jobId);
            }

            if (work.IsCalibration)
            {
                var referencePath = Path.Combine(
                    Path.GetDirectoryName(work.Spec.OutputPath)!,
                    ".optimisarr-comparison-reference.png");
                var reference = await imageReference.CreateAsync(
                    work.Original.Path,
                    referencePath,
                    cancellationToken,
                    work.Spec.ImageTileGridGroupIndex);
                if (!reference.Created)
                {
                    throw new InvalidOperationException(
                        $"Could not create the lossless image comparison reference: {reference.Error}");
                }

                if (!await imageMarker.CopyMetadataAsync(
                        work.Original.Path,
                        referencePath,
                        cancellationToken))
                {
                    logger.LogWarning(
                        "Job {JobId}: could not copy source colour metadata to the PNG comparison reference.",
                        jobId);
                }
            }
        }
    }

    /// <summary>
    /// FFmpeg writes an M4A's tags as the iTunes atoms it has, and drops the rest; the marker and the
    /// dropped tags are added here, before verification, so the file verified is the file kept (#593).
    /// A failure only warns: verification refuses the file if a source tag is then missing, and a
    /// missing marker costs only its portability, as for an image.
    /// </summary>
    private async Task WriteMp4TagsAsync(int jobId, string sourcePath, string outputPath, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var probe = scope.ServiceProvider.GetRequiredService<IMediaProbeService>();
        var source = await probe.ProbeAsync(sourcePath, cancellationToken);
        var output = await probe.ProbeAsync(outputPath, cancellationToken);
        var problem = !source.Success || !output.Success
            ? $"the files could not be probed: {source.Error ?? output.Error}"
            : await scope.ServiceProvider.GetRequiredService<MusicTagService>().CarryOverMp4TagsAsync(
                sourcePath, outputPath, source.FormatTags, output.FormatTags, source.TagLanguage, OptimisedMarkerValue, cancellationToken);
        if (problem is not null)
            logger.LogWarning("Job {JobId}: could not write the M4A's tags and marker: {Problem}", jobId, problem);
    }

    /// <summary>
    /// Puts an MP4-family video's own tags and cover art into the MP4-family file written from it, here
    /// or by a worker, in place of FFmpeg's (#598). Unlike an M4A's, FFmpeg wrote none worth keeping,
    /// so without them the job stops here with the reason, rather than at verification.
    /// </summary>
    private async Task CopyMovieTagsAsync(JobWork work, string outputPath, CancellationToken cancellationToken)
    {
        if (!FfmpegCommandBuilder.CopiesSourceMp4TagsAfterEncode(work.Spec)) return;
        await using var scope = scopeFactory.CreateAsyncScope();
        var problem = await scope.ServiceProvider.GetRequiredService<MusicTagService>().CopyMovieTagsAsync(
            work.Original.Path, outputPath, OptimisedMarkerValue, cancellationToken);
        if (problem is not null)
            throw new InvalidOperationException($"The original's tags and cover art could not be put into the new file: {problem}.");
    }

    /// <summary>
    /// Why a video's cover art would not come through the planned job, or null. It comes through only
    /// as the source's own tags copied into an MP4-family file (#598).
    /// </summary>
    /// <param name="sourcePictures">The pictures ffprobe marks as cover art in the source.</param>
    /// <param name="mp4TagRefusal">Why the source's tags cannot be copied, from reading them; see <see cref="Mp4MovieTagCarryOver.Refusal"/>.</param>
    internal static string? CoverArtRefusal(TranscodeSpec spec, int sourcePictures, string? mp4TagRefusal) =>
        sourcePictures == 0 || FfmpegCommandBuilder.CopiesSourceMp4TagsAfterEncode(spec) ? null
        : mp4TagRefusal is not null && TranscodeSpecResolver.IsMp4Container(Path.GetExtension(spec.OutputPath))
            ? $"Embedded cover art — {mp4TagRefusal}, so the file is left untouched (#598)"
            : "Embedded cover art — only an MP4, M4V or MOV written into MP4 or MOV can keep it, so the file is left untouched (#598)";

    /// <summary>
    /// Why a job's own spec keeps it on this server, or null. Each of these is measured against, or
    /// checked with, something only this server has: the reference it would be judged against, or
    /// a trim's measured window and the native comparison of the trimmed file with its source.
    /// </summary>
    internal static string? ServerOnlyRefusal(TranscodeSpec spec)
    {
        if (spec.Deinterlace)
            return "This source is deinterlaced, which runs on this server: a worker cannot deinterlace the reference it would judge the result against.";
        if (spec.Denoise != NoiseReduction.Off)
            return "This library reduces noise, which runs on this server: a worker cannot clean the reference it would judge the result against.";
        if (spec.SilenceTrim is not null || spec.AudioTrimOnly is not null)
            return "This music file has silence trimmed from its edges, which is measured and checked on this server.";
        if (FfmpegCommandBuilder.WritesTagsAfterEncode(spec))
            return "This music file is converted to M4A, and this server writes its tags into the file after the encode.";
        return null;
    }

    /// <summary>
    /// What verification holds a music file's sound to: the codec to expect, and for a trimmed file
    /// the window kept and, when it was not converted, the proof that its audio and tags are the
    /// source's own. A trim-only snapshot always carries both, so those checks cannot be skipped.
    /// </summary>
    internal static OriginalSnapshot WithSoundContract(OriginalSnapshot original, TranscodeSpec spec, Optimisarr.Core.Rules.RuleSettings rules) =>
        original with
        {
            SilenceTrim = spec.SilenceTrim,
            ExpectedAudioCodec = spec.Kind == MediaKind.Audio ? spec.AudioTrimOnly?.Codec ?? rules.TargetAudioCodec : null,
            AudioTrimOnly = spec.AudioTrimOnly,
        };

    /// <summary>
    /// Resolves one queued job into an assignment a remote worker could execute, or a reason it
    /// cannot. Runs the same preparation as local dispatch — fresh probes, crop detection, the
    /// picture and audio contract, verification policy — with the encoder chosen from the worker's
    /// proved capabilities and the command made portable. A refusal is ordinary and never throws.
    /// </summary>
    public async Task<RemoteWorkPlan> PrepareRemoteWorkAsync(
        int jobId,
        WorkerCapabilities worker,
        CancellationToken cancellationToken,
        bool forceStrictVerification = false,
        string? vmafModel = null)
    {
        using var jobLog = jobLogs.EnterJob(jobId);
        JobWork? prepared;
        try
        {
            prepared = await LoadWorkAsync(jobId, new EncodePlacement(worker), cancellationToken);
        }
        catch (JobNoLongerEligibleException ex)
        {
            // Nothing else would ever end a job only workers can claim. Refusing it again on every
            // poll would leave it queued for good, with no explanation.
            await SkipQueuedJobAsync(jobId, ex.Message, cancellationToken);
            return RemoteWorkPlan.Refused(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return RemoteWorkPlan.Refused(ex.Message);
        }

        if (prepared is not { } work)
        {
            return RemoteWorkPlan.Refused("The job or its media file no longer exists.");
        }

        if (ServerOnlyRefusal(work.Spec) is { } serverOnly)
        {
            return RemoteWorkPlan.Refused(serverOnly);
        }
        if (work.SuperResolution is { } superResolution)
        {
            return await PrepareRemoteSuperResolutionAsync(jobId, work, superResolution, worker, cancellationToken);
        }

        if (work.IsDisposable && work.Spec.Kind != MediaKind.Video)
            return RemoteWorkPlan.Refused("Audio and still-image comparisons currently run on this server; choose local placement.");
        if (!work.IsDisposable && work.AdaptiveSoundtrackQuality && work.Spec.Kind == MediaKind.Video
            && work.Spec.AudioEncoder is not null && !work.Spec.VideoOnly)
        {
            var selection = soundtrackSelections.TryTake(jobId, work.Original.Path, work.Spec, work.VerificationPolicy);
            if (selection is null)
                return RemoteWorkPlan.Refused("Choosing soundtrack bitrates on this server; the job will be offered when they are ready.");
            work = RebuildWorkWithSpec(work, work.Spec with { AudioTrackBitratesKbps = selection.SelectedBitrates() })
                with { SoundtrackSearch = selection };
        }

        var skippedPreviewSearches = work.IsDisposable && !work.IsCalibration
            ? SkippedPreviewSearches(work, work.VideoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf,
                videoSearchRuns: work.Spec.ClipSeconds is null)
            : (SkippedQualitySearch?)null;
        if (work.IsDisposable && work.Spec.ClipSeconds is { } seconds)
        {
            await using var sampleScope = scopeFactory.CreateAsyncScope();
            var sampleDb = sampleScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var sampleJob = await sampleDb.Jobs.AsNoTracking().Include(j => j.MediaFile)!.ThenInclude(f => f!.Library)
                .SingleAsync(j => j.Id == jobId, cancellationToken);
            var availability = workerSamples.TryTake(sampleJob, seconds, work.Spec.ClipStartSeconds ?? 0);
            if (availability.Refusal is { } refusal) return RemoteWorkPlan.Refused(refusal);
            if (availability.Sample is not { } sample)
                return RemoteWorkPlan.Refused("Preparing a short source sample for workers; it will be offered when ready.");
            var duration = MediaTimelineDuration.Resolve(work.Spec.Kind, sample.Probe.VideoDurationSeconds, sample.Probe.DurationSeconds);
            var spec = work.Spec with { ClipSeconds = null, ClipStartSeconds = null, InputTimestampOffsetSeconds = 0 };
            work = work with
            {
                Spec = spec,
                Arguments = FfmpegCommandBuilder.Build(spec, 0, work.VideoEncoder, OptimisedMarkerValue, hardwareDecode: false, hardwareToneMap: false),
                Original = work.Original with { Path = sample.Path, SizeBytes = sample.Bytes, DurationSeconds = duration,
                    AudioTrackCount = sample.Probe.AudioTrackCount, SubtitleTrackCount = sample.Probe.SubtitleTrackCount },
                DurationSeconds = duration, FrameCount = sample.Probe.FrameCount, VideoFrameRate = sample.Probe.VideoFrameRate,
                UsedHardwareDecode = false, UsedHardwareToneMap = false, WorkerSample = sample,
                VideoQualityStrategy = VideoQualityStrategy.Fixed
            };
        }
        if (work.IsDisposable)
            work = work with { VerificationPolicy = InteractiveVerificationPolicy(work.VerificationPolicy, work.IsCalibration, work.Spec.Kind) };

        var perceptual = work.Spec.Kind == MediaKind.Audio && work.AdaptiveAudioQuality
            || work.Spec.Kind == MediaKind.Image && work.AdaptiveImageQuality;
        if (perceptual && worker.ProtocolVersion < WorkerProtocol.PerceptualQualityVersion)
            return RemoteWorkPlan.Refused("Audio/image quality-first requires the new perceptual-search worker contract; this worker cannot run it yet.");
        RemotePerceptualSearchStep? perceptualStep = null;
        FrozenPerceptualEncoding? perceptualEncoding = null;
        if (perceptual)
        {
            JobRequirements Requirements(long bytes) => new(null, work.Spec.Kind == MediaKind.Audio ? work.Spec.AudioEncoder : null,
                null, VmafCapability.None, bytes, work.Spec.Kind, work.Spec.ImageEncoder, PerceptualSearch: true);
            // Reject missing tools/known-unaffordable memory before source metadata reads.
            // Full workspace admission still uses the frozen plan below, before any lease.
            var basic = WorkerCapabilityMatcher.Match(worker, Requirements(1));
            if (!basic.Accepted) return RemoteWorkPlan.Refused(string.Join(" ", basic.Reasons));
            try { (perceptualStep, perceptualEncoding) = await PlanRemotePerceptualAsync(work, cancellationToken); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            { return RemoteWorkPlan.Refused(error.Message); }
            var maximum = SizeBudget.MaxCandidateBytes(work.Original.SizeBytes, work.VerificationPolicy.RequireSizeReduction,
                work.IsDisposable, work.Spec.Kind, videoReencoded: work.Spec.VideoCodec is not null,
                work.VerificationPolicy.MinimumSizeSavingPercent);
            var scratch = WorkerScratchBudget.RequiredBytes(work.Original.SizeBytes, maximum, perceptualStep.Contract);
            if (scratch is null) return RemoteWorkPlan.Refused("The native search has no bounded working-space requirement.");
            var match = WorkerCapabilityMatcher.Match(worker, Requirements(scratch.Value));
            if (!match.Accepted) return RemoteWorkPlan.Refused(string.Join(" ", match.Reasons));
        }

        if (vmafModel is not null)
            work = work with { Original = work.Original with { VmafModel = vmafModel } };

        if (!WorkPlacementPolicy.MayRunOnWorker(work.Placement))
        {
            return RemoteWorkPlan.Refused("The library keeps its work on this server.");
        }

        var strictVerification = perceptual || forceStrictVerification || (await GetQueueSettingsAsync(cancellationToken)).WorkerVerificationRequired;


        // Video and audio share the transfer lifecycle; remux and image paths stay local.
        if (!(work.Spec.Kind == MediaKind.Image && perceptual) && work.Spec.Kind != MediaKind.Audio && (work.Spec.VideoCodec is null || work.VideoEncoder is null))
        {
            return RemoteWorkPlan.Refused("Only video and audio re-encodes are offered to remote workers.");
        }

        // Adaptive selection runs sample encodes on an encoder, and a quality proven on one means
        // nothing on another — which is exactly why the search now travels with the job rather than
        // being done here first. The worker measures the candidates this machine chooses, on the
        // encoder that will do the real encode.
        AdaptiveSearchStep? search = null;
        if (!work.IsCalibration && work.Spec.Kind == MediaKind.Video && work.VideoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf && work.AdaptiveVideoQuality is null)
        {
            search = work.VideoQuality is { } baseline
                ? await PlanAdaptiveStepAsync(jobId, baseline.Effective, worker, cancellationToken, work.Original.VmafModel)
                : null;

            // A search that cannot be expressed as commands — no quality gate, no readable source
            // picture, no windows — keeps the job here, where the local search can still run. That
            // is the behaviour this feature replaced, kept as its fallback.
            if (search is null)
            {
                return RemoteWorkPlan.Refused(
                    "A per-title quality search could not be planned for this job, so it stays on this server.");
            }
        }

        var (width, height) = work.SourcePicture is { } picture
            ? (work.Spec.CropTo?.Width ?? picture.Width, work.Spec.CropTo?.Height ?? picture.Height)
            : (0, 0);

        // The measurement seeks on the source's frame grid, which needs to know where its first
        // picture sits relative to its container start. That is not kept on the media record, so
        // the source is probed here; a failed probe only costs the grid alignment, not the plan.
        double? referenceContainerLead = null;
        string? referenceVideoCodec = null;
        var referenceFrameRate = work.Spec.TargetFrameRate ?? work.VideoFrameRate;
        if (work.Spec.Kind == MediaKind.Video && work.SourcePicture is not null && work.VerificationPolicy.QualityGateEnabled)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var sourceProbe = await scope.ServiceProvider
                .GetRequiredService<IMediaProbeService>()
                .ProbeAsync(work.Original.Path, cancellationToken);
            referenceVideoCodec = sourceProbe.VideoCodec;
            referenceContainerLead = ContainerLeadSeconds(sourceProbe);
            referenceFrameRate ??= sourceProbe.VideoFrameRate;
        }
        var quality = work.Spec.Kind == MediaKind.Video && work.SourcePicture is { } source
            ? RemoteQualityPlanner.Plan(
                work.VerificationPolicy,
                source.Width,
                source.Height,
                work.Original.IsHdr,
                work.Original.HdrConvertedToSdr,
                work.DurationSeconds,
                referenceFrameRate,
                referenceContainerLead,
                work.Spec.CropTo,
                work.Spec.FrameRate,
                referenceVideoCodec,
                work.Original.VmafModel)
            : null;

        return RemoteWorkPlan.For(new RemoteAssignment(
            work.VideoEncoder,
            work.Arguments,
            Path.GetExtension(work.Spec.OutputPath).TrimStart('.'),
            work.VerificationPolicy,
            quality?.Model ?? work.Original.VmafModel ?? QualityScoreCommandBuilder.ModelVersionFor(width, height,
                work.Original.IsHdr, referenceFrameRate, work.Spec.FrameRate is not null),
            quality,
            work.UsedHardwareDecode && work.VideoEncoder is not null ? RemoteHardwareDecoder(worker, work.VideoEncoder) : null,
            work.Spec.AudioEncoder,
            search,
            strictVerification ? new RemoteVerificationContract(work.Spec.Kind == MediaKind.Image ? 4 : work.Spec.Kind == MediaKind.Audio ? 2
                : work.VerificationPolicy.RequiresSoundtrackQuality(work.Original.AudioReencoded) ? 3 : 1, Guid.NewGuid(),
                work.Spec.Kind != MediaKind.Image && (work.VerificationPolicy.AudioLoudnessGateEnabled || work.VerificationPolicy.AudioClippingGateEnabled),
                work.VerificationPolicy.RequiresAudioQuality(work.Spec.Kind),
                work.Spec.Kind == MediaKind.Video && work.VerificationPolicy.RequiresSoundtrackQuality(work.Original.AudioReencoded)
                    ? VerificationService.SoundtrackRequest(work.Original) : null,
                CountVideoFrames: work.Spec.Kind == MediaKind.Video && work.Spec.FrameRate is null,
                Image: work.Spec.Kind == MediaKind.Image ? new(work.VerificationPolicy.ImageQualityGateEnabled,
                    work.VerificationPolicy.ImageMetadataGateEnabled, work.VerificationPolicy.RequiresImagePerceptualQuality(work.Spec.Kind)) : null) : null,
            JsonSerializer.Serialize(work, ReportJsonOptions),
            work.VideoQuality?.Requested,
            work.VideoQuality?.Effective,
            work.VideoQuality?.Mode,
            work.Spec.Kind, perceptualStep, perceptualEncoding, work.Spec.ImageEncoder, work.WorkerSample?.Bytes, work.WorkerSample is null ? null : work.DurationSeconds,
            work.SoundtrackSearch is null ? null : JsonSerializer.Serialize(work.SoundtrackSearch, ReportJsonOptions),
            skippedPreviewSearches));
    }

    /// <summary>
    /// Fails a job that is still queued, for a reason every machine would give. Only workers may be
    /// allowed to take it, and refusing it again on every poll would leave it queued for good.
    /// </summary>
    private async Task FailQueuedJobAsync(int jobId, string reason, CancellationToken cancellationToken)
    {
        await _dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var write = await db.BeginWriteAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(job => job.Id == jobId && job.Status == JobStatus.Queued, cancellationToken);
            if (job is null) return;
            var now = DateTimeOffset.UtcNow;
            job.Status = JobStatus.Failed;
            job.ErrorMessage = reason;
            job.FailureCategory = FailureClassifier.Classify(reason);
            job.FinishedAt = now;
            job.UpdatedAt = now;
            await ApplyFailureTrackingAsync(db, job, JobStatus.Failed);
            await db.SaveChangesAsync(cancellationToken);
            await write.CommitAsync(cancellationToken);
        }
        finally
        {
            _dbLock.Release();
        }
        logger.LogWarning("Job {JobId}: not encoded: {Reason}", jobId, reason);
        await NotifyJobFailedAsync(jobId, reason);
        await NotifyAsync();
    }

    /// <summary>
    /// Ends a job that has not started and must not run, as the local dispatcher does before
    /// encoding. Only a job still queued is touched, so a claim that has moved on keeps its state.
    /// </summary>
    internal async Task SkipQueuedJobAsync(int jobId, string reason, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        await using (var write = await db.BeginWriteAsync(cancellationToken))
        {
            var job = await db.Jobs.FirstOrDefaultAsync(job => job.Id == jobId && job.Status == JobStatus.Queued, cancellationToken);
            if (job is null) return;
            var now = DateTimeOffset.UtcNow;
            job.Status = JobStatus.Cancelled;
            job.ErrorMessage = $"Skipped before encoding: {reason}";
            job.FinishedAt = now;
            job.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await write.CommitAsync(cancellationToken);
        }
        logger.LogInformation("Job {JobId}: skipped before encoding — {Reason}", jobId, reason);
        await NotifyAsync();
    }

    /// <summary>
    /// Where an encode will run. Local work resolves its encoder from this machine's probe and may
    /// use its hardware decoder; remote work resolves it from the worker's proved capabilities and
    /// receives a portable command with placeholder paths.
    /// </summary>
    private readonly record struct EncodePlacement(WorkerCapabilities? RemoteWorker)
    {
        public static EncodePlacement Local => default;

        public bool IsRemote => RemoteWorker is not null;
    }

    private Task<JobWork?> LoadWorkAsync(int jobId, CancellationToken cancellationToken) =>
        LoadWorkAsync(jobId, EncodePlacement.Local, cancellationToken);

    private async Task<JobWork?> LoadWorkAsync(
        int jobId,
        EncodePlacement placement,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var job = await db.Jobs
            .AsNoTracking()
            .Include(j => j.MediaFile)!
            .ThenInclude(file => file!.Library)
            .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);

        if (job?.MediaFile is null)
        {
            return null;
        }

        var media = job.MediaFile;
        var library = media.Library;
        // Before any fresh probe, so a file a media manager replaced while it waited ends with a
        // plain reason rather than a raw probe error.
        ThrowIfSourceMissing(media.Path, library?.Path);
        // An existing path must be checked before preparation can pass it to any probe or decoder.
        if (File.Exists(media.Path) && !LibraryPathSafety.IsSafeFile(media.Path, library?.Path))
            throw new JobNoLongerEligibleException(LibraryPathSafety.Refusal);
        var rules = LibraryRuleResolution.Resolve(library);
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        var queueSettings = await settings.GetQueueSettingsAsync(cancellationToken);

        var isPreview = job.Type == JobType.Preview;
        var isCalibration = job.Type == JobType.Calibration;
        var isDisposable = isPreview || isCalibration;
        if (isCalibration && (job.CalibrationSessionId is null
            || media.MediaKind == MediaKind.Video
                && job.RequestedVideoQuality is null
            || media.MediaKind == MediaKind.Audio && job.RequestedAudioBitrateKbps is null
            || media.MediaKind == MediaKind.Image && job.RequestedImageQuality is null))
        {
            throw new InvalidOperationException("Calibration job is missing its session or requested quality.");
        }
        if (isCalibration && media.MediaKind == MediaKind.Video && job.RequestedRuleProfile is { } calibrationProfile)
        {
            rules = LibraryRuleResolution.ResolveVideoPreset(library!, calibrationProfile);
        }
        else if (isCalibration && media.MediaKind == MediaKind.Audio)
        {
            rules = rules with { AudioBitrateKbps = job.RequestedAudioBitrateKbps!.Value };
        }
        else if (isCalibration && media.MediaKind == MediaKind.Image)
        {
            rules = rules with { ImageQuality = job.RequestedImageQuality!.Value };
        }

        var isVideoJob = media.MediaKind is not (MediaKind.Audio or MediaKind.Image);

        // Freeze the feature choice before selecting a container or an audio contract. Planning
        // AAC/Opus here and copying later could leave TrueHD or Matroska ALAC in an unsafe MP4.
        SuperResolutionChoice? superResolution = null;
        if (!isDisposable && rules.TargetVideoCodec is not null && media.MediaKind == MediaKind.Video
            && library?.SuperResolutionEnabled == true)
        {
            var engine = await settings.GetSuperResolutionOptionsForAsync(
                library.SuperResolutionEngine, library.SuperResolutionModel, library.SuperResolutionScale, cancellationToken);
            if (SuperResolutionRouting.Applies(engine.Enabled, true, media.MediaKind, replaceBound: true))
                superResolution = new SuperResolutionChoice(engine, library.SuperResolutionQualityCheck);
        }
        rules = SuperResolutionRules(rules, superResolution is not null);
        var realJobUpscales = superResolution is not null;
        if (isDisposable && rules.TargetVideoCodec is not null && media.MediaKind == MediaKind.Video
            && library?.SuperResolutionEnabled == true)
        {
            var engine = await settings.GetSuperResolutionOptionsAsync(cancellationToken);
            realJobUpscales = SuperResolutionRouting.Applies(engine.Enabled, true, media.MediaKind, replaceBound: true);
        }

        // Language-based removal is destructive, so the inventory cache is never the authority at
        // dispatch time. Fresh-probe every source governed by either language rule and fail before
        // FFmpeg if that proof cannot be gathered. This also closes the same-size/same-mtime edge
        // case where a file was replaced without invalidating its cached track order.
        var needsSubtitleProbe = isVideoJob
            && ((media.SubtitleTrackCount ?? 0) > 0
                || TranscodeSpecResolver.IsMp4Container(Path.GetExtension(media.Path)));
        var needsAudioCopyProbe = isVideoJob && rules.VideoAudioCodec is null
            && TranscodeSpecResolver.IsMp4Container(OutputContainer.For(rules.TargetContainer, media.Path))
            && (media.AudioCodecs ?? "").Split(',').Any(codec => codec.Trim().Equals("alac", StringComparison.OrdinalIgnoreCase));
        var sourceAudioLanguages = TrackLanguages.ParseTrackLanguages(media.AudioLanguages);
        var needsLanguageProbe = isVideoJob && rules.KeepAudioLanguages.Count > 0;
        var sourceSubtitleLanguages = TrackLanguages.ParseTrackLanguages(media.SubtitleLanguages);
        var needsSubtitleLanguageProbe = isVideoJob && rules.KeepSubtitleLanguages.Count > 0;
        var sourceHasImageSubtitles = false;
        MediaProbeResult? freshSourceProbe = null;
        if (needsSubtitleProbe || needsLanguageProbe || needsSubtitleLanguageProbe || needsAudioCopyProbe)
        {
            var probe = scope.ServiceProvider.GetRequiredService<IMediaProbeService>();
            freshSourceProbe = await probe.ProbeAsync(media.Path, cancellationToken);
            if (!freshSourceProbe.Success)
            {
                throw new InvalidOperationException(
                    $"Fresh source probe required for safe track selection failed: {freshSourceProbe.Error ?? "no detail available"}");
            }

            sourceHasImageSubtitles = freshSourceProbe.HasImageSubtitles;
            if (needsLanguageProbe)
            {
                sourceAudioLanguages = freshSourceProbe.AudioTracks.Select(track => track.Language).ToList();
            }
            if (needsSubtitleLanguageProbe)
            {
                sourceSubtitleLanguages = freshSourceProbe.SubtitleLanguages;
            }
        }
        if (isPreview && isVideoJob)
        {
            freshSourceProbe ??= await scope.ServiceProvider
                .GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (!freshSourceProbe.Success)
            {
                throw new InvalidOperationException(
                    $"Fresh source probe required for an exact preview timeline failed: {freshSourceProbe.Error ?? "no detail available"}");
            }

            sourceHasImageSubtitles = freshSourceProbe.HasImageSubtitles;
        }
        // A frame-rate cap is planned from the source's average rate, which the inventory does not
        // keep. The fresh probe is authoritative; without one the cap would have to be guessed,
        // and a guessed rate decimates the wrong frames, so the job stops here instead. A keyframe
        // interval is counted in frames of the same rate, so it asks for the same probe.
        if (isVideoJob && (rules.MaxFrameRate is not null || rules.KeyframeIntervalSeconds is not null)
            && rules.TargetVideoCodec is not null)
        {
            freshSourceProbe ??= await scope.ServiceProvider
                .GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (!freshSourceProbe.Success)
            {
                throw new InvalidOperationException(rules.MaxFrameRate is not null
                    ? $"Fresh source probe required to apply the frame-rate cap failed: {freshSourceProbe.Error ?? "no detail available"}"
                    : $"Fresh source probe required to apply the keyframe interval failed: {freshSourceProbe.Error ?? "no detail available"}");
            }
        }
        // The eligibility check before encoding only judges a probed inventory row, so a known
        // interlaced file is refused here whatever its row says. A file probed before field order was
        // captured has no answer on record: ask, and keep the answer so the inventory shows the same
        // reason. A failed probe proves nothing and is not kept, so the later checks that need a
        // successful one still fail as they would have.
        // A library that deinterlaces also asks every time, because the encode and its verification
        // are planned from the answer here and a later probe could not change them. The answer is kept
        // whenever it differs, so the schedulers place the job by what the file really is.
        if (isVideoJob && rules.TargetVideoCodec is not null && (!isDisposable || rules.DeinterlaceVideo))
        {
            if (media.FieldOrder is null || rules.DeinterlaceVideo || freshSourceProbe is not null)
            {
                var asked = freshSourceProbe ?? await scope.ServiceProvider
                    .GetRequiredService<IMediaProbeService>()
                    .ProbeAsync(media.Path, cancellationToken);
                if (asked.Success)
                {
                    freshSourceProbe = asked;
                    if (asked.FieldOrder is { } answered && answered != media.FieldOrder)
                        await db.MediaFiles.Where(file => file.Id == media.Id)
                            .ExecuteUpdateAsync(set => set.SetProperty(file => file.FieldOrder, answered), cancellationToken);
                }
            }
            var refusedOrder = VideoFieldOrder.IsInterlaced(media.FieldOrder) ? media.FieldOrder : freshSourceProbe?.FieldOrder;
            if (!isDisposable && !rules.DeinterlaceVideo && VideoFieldOrder.IsInterlaced(refusedOrder))
                throw new JobNoLongerEligibleException(VideoFieldOrder.RefusalFor(refusedOrder!));
        }
        // A preview runs regardless, but warns about an interlaced source, and this probe has the answer.
        if (isPreview && isVideoJob && media.FieldOrder is null && freshSourceProbe is { Success: true, FieldOrder: { } previewFieldOrder })
        {
            await db.MediaFiles.Where(file => file.Id == media.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(file => file.FieldOrder, previewFieldOrder), cancellationToken);
        }
        var mediaDurationSeconds = isPreview && isVideoJob
            ? MediaTimelineDuration.Resolve(
                MediaKind.Video,
                freshSourceProbe!.VideoDurationSeconds,
                freshSourceProbe.DurationSeconds ?? media.DurationSeconds)
            : media.DurationSeconds;
        if (isPreview && isVideoJob && mediaDurationSeconds is not > 0)
        {
            throw new InvalidOperationException(
                "Could not determine the selected video's primary picture duration for Preview.");
        }

        // MP4/MOV has no tag for some Blu-ray audio (TrueHD, LPCM); copying one into an MP4 target
        // aborts the encode. The inventory already recorded the source's audio codecs, so this needs
        // no extra probe — the resolver falls back to MKV when such audio would be copied.
        var sourceHasMp4IncompatibleAudio = isVideoJob
            && TranscodeSpecResolver.IsMp4Container(OutputContainer.For(rules.TargetContainer, media.Path))
            && AudioContainerCompatibility.ContainsMp4Incompatible(media.AudioCodecs);

        // Each file's output lives under a per-media-file work root so two sources that share a
        // stem but differ by extension can never resolve to the same work path and clobber each
        // other's verified output before it is moved or replaced. A preview writes under its own
        // throwaway tree keyed by job id, kept apart from replace-bound output.
        // Black-bar removal is decided once per title and remembered on the job, so a retry
        // encodes the same picture the verified attempt did. Detection samples the same
        // deterministic windows the adaptive VMAF search uses; every failure mode yields no crop,
        // because encoding the full frame is the only answer that cannot lose picture.
        CropRect? detectedCrop = null;
        if (isVideoJob && rules.CropBlackBars && rules.TargetVideoCodec is not null)
        {
            if (job.DetectedCrop is not null)
            {
                detectedCrop = CropRect.TryParse(job.DetectedCrop);
            }
            else if (media.Width is > 0 && media.Height is > 0 && mediaDurationSeconds is > 0)
            {
                var detector = scope.ServiceProvider.GetRequiredService<CropDetectService>();
                detectedCrop = await detector.DetectAsync(
                    media.Path,
                    new PictureSize(media.Width.Value, media.Height.Value),
                    VmafWindowPlanner.PlanAdaptive(mediaDurationSeconds.Value),
                    cancellationToken);
                var decided = detectedCrop?.ToString() ?? "none";
                await WithJobAsync(job.Id, tracked => tracked.DetectedCrop = decided, cancellationToken);
            }
        }

        // Opus writes surround in the standard 5.1 order, so a source that declares the side
        // variant is mapped onto it. Only a six-channel source can carry that variant, so the
        // layout is read from a probe only where the answer can change the command. A source
        // whose tracks disagree about their layout keeps the layout it has.
        string? sourceAudioChannelLayout = null;
        if (rules.NormalizeOpusChannelLayout
            && media.MaxAudioChannels == AudioChannelLayoutPolicy.StandardSurroundChannelCount
            && AudioChannelLayoutPolicy.IsOpusEncoder(
                TranscodeSpecResolver.AudioEncoderFor(rules, media.MediaKind)))
        {
            freshSourceProbe ??= await scope.ServiceProvider
                .GetRequiredService<MediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            sourceAudioChannelLayout = freshSourceProbe.Success
                ? freshSourceProbe.UniformAudioChannelLayout
                : null;
            if (!freshSourceProbe.Success)
            {
                logger.LogInformation(
                    "Job {JobId} keeps its source surround layout: the layout probe failed ({Error})",
                    job.Id, freshSourceProbe.Error ?? "no detail available");
            }
        }

        // A music file the library does not convert may still be trimmed, keeping its format. Only
        // a job meant to replace its source does this: a preview shows the conversion, as before.
        var audioTrimOnly = media.MediaKind == MediaKind.Audio && !isDisposable
            ? Optimisarr.Core.Rules.CandidateEvaluator.TrimOnlyPlanFor(CandidateService.PropertiesOf(media), rules)
            : null;
        if (audioTrimOnly is not null)
        {
            // The plan keeps the codec the file has now, which a fresh probe proves; the inventory may
            // predate a change the next scan has not seen yet.
            freshSourceProbe ??= await scope.ServiceProvider.GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            var probedCodec = freshSourceProbe is { Success: true, AudioCodecs: [var only] } ? only : null;
            if (!string.Equals(probedCodec, audioTrimOnly.Codec, StringComparison.OrdinalIgnoreCase))
            {
                throw new JobNoLongerEligibleException(probedCodec is null
                    ? "The file could not be probed again just before trimming, so it is left as it is."
                    : $"The file's audio is now {probedCodec}, not the {audioTrimOnly.Codec} it was scanned as, so it is left as it is until the next scan.");
            }

            // Tags a trim would not keep unchanged stop the job before any work, and the reason stays
            // with the file so Candidates shows it until the file changes.
            var tags = await scope.ServiceProvider.GetRequiredService<MusicTagService>().ReadAsync(media.Path, cancellationToken);
            if (TrimOnlyTags.Refusal(tags) is { } tagRefusal)
            {
                await db.MediaFiles.Where(file => file.Id == media.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(file => file.TrimOnlyTagRefusal, tagRefusal), cancellationToken);
                throw new JobNoLongerEligibleException(tagRefusal);
            }
        }

        // An MP4-family video's own tags are copied into its new file only when reading them now shows
        // they can be, and the answer stays with the file so Candidates shows it until the file changes.
        // Without that, FFmpeg writes the tags as it did before #598.
        var sourcePictures = freshSourceProbe is { Success: true } ? freshSourceProbe.AttachedPictureCount : media.AttachedPictureCount;
        string? mp4TagRefusal = null;
        if (isVideoJob && TranscodeSpecResolver.IsMp4Container(Path.GetExtension(media.Path)))
        {
            var movieTags = await scope.ServiceProvider.GetRequiredService<MusicTagService>().ReadMovieTagsAsync(media.Path, cancellationToken);
            mp4TagRefusal = Mp4MovieTagCarryOver.Refusal(movieTags, sourcePictures);
            if (mp4TagRefusal != media.Mp4TagRefusal)
                await db.MediaFiles.Where(file => file.Id == media.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(file => file.Mp4TagRefusal, mp4TagRefusal), cancellationToken);
            // FFmpeg reads cover art stored ahead of the video as the first video stream, which every
            // comparison, picture-only encode and super-resolution pass would take for the film.
            if (sourcePictures > 0 && movieTags.Tags is { PicturesBeforeTracks: true })
                throw new JobNoLongerEligibleException($"Embedded cover art — {mp4TagRefusal}, so the file is left untouched (#598)");
        }

        var spec = TranscodeSpecResolver.Resolve(
            rules,
            media.Path,
            media.RelativePath,
            isPreview
                ? WorkOutputRoot.ForPreview(_workRoot, job.Id)
                : isCalibration && job.CalibrationSessionId is { } sessionId
                    ? WorkOutputRoot.ForCalibration(_workRoot, sessionId, job.Id)
                    : WorkOutputRoot.ForMediaFile(_workRoot, media.Id),
            media.IsHdr,
            isCalibration
                ? job.RequestedVideoQuality
                : library?.QualityCrf ?? rules.DefaultCrf,
            library?.EncoderPreset,
            media.MediaKind,
            sourceHasImageSubtitles,
            sourceHasMp4IncompatibleAudio,
            media.VideoCodec,
            media.MaxAudioChannels,
            media.IsVariableFrameRate == true,
            sourceAudioLanguages,
            sourceSubtitleLanguages,
            sourceWidth: media.Width,
            sourceHeight: media.Height,
            detectedCrop: detectedCrop,
            sourceFrameRate: freshSourceProbe?.Success == true ? freshSourceProbe.VideoFrameRate : null,
            sourceSubtitleCodecs: freshSourceProbe?.Success == true ? freshSourceProbe.SubtitleCodecs : null,
            sourceAudioCodecs: freshSourceProbe?.Success == true ? freshSourceProbe.AudioCodecs : null,
            adaptiveImageQuality: !isDisposable && library?.AdaptiveImageQuality == true,
            sourceAudioChannelLayout: sourceAudioChannelLayout,
            audioTrimOnly: audioTrimOnly,
            sourceMp4TagsCopyable: mp4TagRefusal is null);
        if (spec.VideoCodec is not null && rules.KeyframeIntervalSeconds is { } keyframeSeconds && spec.KeyframeIntervalFrames is null)
        {
            logger.LogInformation(
                "Job {JobId} keeps the encoder's default keyframe interval instead of {Seconds} s: the source's frame rate could not be read",
                job.Id, keyframeSeconds);
        }
        // The probe just made is the authority when there is one, as it is for the other source facts.
        var sourceFieldOrder = freshSourceProbe is { Success: true, FieldOrder: { } probedOrder } ? probedOrder : media.FieldOrder;
        spec = spec with
        {
            Deinterlace = isVideoJob && spec.VideoCodec is not null && VideoFieldOrder.Deinterlaces(rules.DeinterlaceVideo, sourceFieldOrder),
            Denoise = isVideoJob && spec.VideoCodec is not null ? rules.NoiseReduction : NoiseReduction.Off,
        };
        // The audio quality measurement compares windows at equal offsets in files of equal length, so
        // a library that measures it is never trimmed, whatever an older save left switched on.
        var trimsSilence = media.MediaKind == MediaKind.Audio && !isDisposable && rules.TrimAudioSilence
            && (spec.AudioEncoder is not null || spec.AudioTrimOnly is not null)
            && library is { AudioQualityReportingEnabled: false, AudioQualityGateEnabled: false, AdaptiveAudioQuality: false };
        var silenceReason = "";
        if (trimsSilence)
        {
            var silence = await PlanSilenceTrimAsync(scope, job, media, rules, freshSourceProbe, cancellationToken);
            var silenceTrim = silence.Plan;
            // A copy starts a little early, on a frame, and verification expects that window.
            if (silenceTrim is not null && spec.AudioTrimOnly is { Method: AudioTrimOnlyMethod.StreamCopy })
                silenceTrim = AudioTrimOnly.ForStreamCopy(silenceTrim);
            spec = spec with { SilenceTrim = silenceTrim };
            silenceReason = silence.Reason;
        }

        // A trim-only job with nothing to trim would only write the source again.
        if (spec.AudioTrimOnly is not null && spec.SilenceTrim is null)
        {
            throw new JobNoLongerEligibleException(trimsSilence
                ? $"{silenceReason} This file is not converted, so it is left as it is."
                : "Trimming silence cannot be combined with audio quality measurement yet, and this file is not converted.");
        }

        if (isVideoJob && !isDisposable && spec.VideoCodec is not null && spec.FrameRate is null)
        {
            // Decode-only sources with B-frames are mistimed by +genpts (#373). Without a reading the
            // job keeps the regeneration it always had: this refines timing, it is not a safety gate.
            // Decided before the input offset, which must be measured in the same timestamp mode.
            try
            {
                spec = spec with { RegeneratePresentationTimestamps = await scope.ServiceProvider
                    .GetRequiredService<SourceTimestampFacts>()
                    .NeedsGeneratedPresentationTimesAsync(media.Path, audioIsCopied: spec.AudioEncoder is null,
                        otherStreamsKept: !spec.VideoOnly, cancellationToken) };
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Job {JobId} keeps regenerated presentation times: the source timestamp read failed", job.Id);
            }
        }

        if (isVideoJob && !isDisposable && spec.VideoCodec is not null && spec.FrameRate is null
            && TranscodeSpecResolver.IsMp4Container(Path.GetExtension(spec.OutputPath)))
        {
            freshSourceProbe ??= await scope.ServiceProvider.GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (!freshSourceProbe.Success)
                throw new InvalidOperationException("Fresh source probe required for safe MP4 picture timing failed: " + freshSourceProbe.Error);
            // Correct the common input origin before hardware encoders see negative pictures.
            // This metadata-only head read shifts every retained track together.
            if (freshSourceProbe.ContainerStartSeconds is > 0)
                spec = spec with { InputTimestampOffsetSeconds = await scope.ServiceProvider.GetRequiredService<InputTimestampOffset>()
                    .MeasureAsync(media.Path, freshSourceProbe.ContainerStartSeconds, cancellationToken,
                        generatedPresentationTimes: spec.RegeneratePresentationTimestamps) };
        }

        if (isVideoJob && rules.VideoAudioCodec is null && TranscodeSpecResolver.IsMp4Container(OutputContainer.For(rules.TargetContainer, media.Path))
            && AudioContainerCompatibility.CopiedAlacNeedsMatroska(Path.GetExtension(media.Path),
                freshSourceProbe?.AudioCodecs, spec.RemoveAudioStreamIndexes ?? []))
        {
            if (!isDisposable && AudioContainerCompatibility.CopiedAlacFallbackHasNoWork(spec, freshSourceProbe?.AudioCodecs))
                throw new JobNoLongerEligibleException(
                    AudioContainerCompatibility.AlacRemuxNoChangeReason);
            logger.LogInformation("Job {JobId} uses Matroska to preserve the complete copied ALAC audio from its source container", job.Id);
        }

        if (isVideoJob && !spec.VideoOnly && TranscodeSpecResolver.IsMp4Container(Path.GetExtension(spec.OutputPath))
            && freshSourceProbe is { SubtitleTrackCount: > 0 })
        {
            var keptSubtitleIndexes = Enumerable.Range(0, freshSourceProbe.SubtitleTrackCount)
                .Where(index => spec.RemoveSubtitleStreamIndexes?.Contains(index) != true)
                .Select(index => index < freshSourceProbe.SubtitleStreamIndexes.Count
                    ? freshSourceProbe.SubtitleStreamIndexes[index] : null)
                .ToArray();
            if (keptSubtitleIndexes.Any(index => index is null))
                throw new InvalidOperationException("Fresh source subtitle stream indexes are required for safe MP4 planning.");
            var timeline = scope.ServiceProvider.GetRequiredService<SubtitleTimelineVerdicts>();
            if (await timeline.RequiresMatroskaAsync(media.Path, keptSubtitleIndexes.Select(index => index!.Value).ToArray(), cancellationToken))
            {
                spec = spec with { OutputPath = Path.ChangeExtension(spec.OutputPath, "mkv") };
                logger.LogInformation("Job {JobId} uses Matroska to preserve kept subtitle cue timelines that MP4 cannot safely represent", job.Id);
            }
        }

        // Cover art comes through only as the source's own tags copied into an MP4-family file (#598).
        // The container is now final, and the tags have just been read, so a file whose cover would be
        // lost stops here, before any work, rather than failing the artwork check after it.
        if (isVideoJob && !isDisposable && CoverArtRefusal(spec, sourcePictures, mp4TagRefusal) is { } coverArt)
            throw new JobNoLongerEligibleException(coverArt);

        // The inventory made the job eligible, but the mandatory fresh probe is authoritative.
        // If its current track set has nothing to remove, cancel cleanly instead of producing a
        // byte-for-byte no-op that can only fail the size-reduction gate and retry forever.
        if (!isDisposable && TrackCleanupHasNoRemovalWork(
                rules.Profile,
                spec.RemoveAudioStreamIndexes?.Count ?? 0,
                spec.RemoveSubtitleStreamIndexes?.Count ?? 0))
        {
            throw new JobNoLongerEligibleException(
                "No removable tracks remain after the fresh source probe");
        }

        // The inventory's track sizes made the file eligible, but the tracks the fresh probe says
        // will be removed are the ones that count, so a library's minimum saving is held to them.
        if (!isDisposable && TrackRemovalMinimumRefusal(
                CandidateService.PropertiesOf(media),
                rules,
                spec.RemoveAudioStreamIndexes ?? [],
                spec.RemoveSubtitleStreamIndexes ?? [],
                freshSourceProbe) is { } belowMinimum)
        {
            throw new JobNoLongerEligibleException(belowMinimum);
        }

        // A video preview only needs a short sample: encoding the whole file would be as slow as a
        // real transcode. Take it from the middle, where the content is representative rather than an
        // intro/black frames. Audio/image previews are already fast, so they run in full.
        if (isDisposable
            && (spec.Kind == MediaKind.Video && spec.VideoCodec is not null
                || isCalibration && spec.Kind == MediaKind.Audio))
        {
            var seconds = isCalibration
                ? job.CalibrationClipSeconds
                    ?? (spec.Kind == MediaKind.Audio
                        ? Optimisarr.Core.Calibration.BlindCalibrationPolicy.AudioSampleSeconds
                        : Optimisarr.Core.Calibration.BlindCalibrationPolicy.SampleSeconds)
                : PreviewClipPolicy.DurationSeconds;
            var start = isCalibration
                ? job.CalibrationClipStartSeconds ?? 0
                : PreviewClipPolicy.Plan(mediaDurationSeconds).StartSeconds;
            spec = spec with
            {
                ClipSeconds = seconds,
                ClipStartSeconds = start > 0 ? start : null,
                // A video slider preset can also change its audio/container contract (notably
                // Scott's bundle), so calibration must encode the complete preset output.
                VideoOnly = false
            };
        }

        // Tiled still containers (such as Apple HEIC) require routing their primary Tile Grid
        // stream group through -filter_complex rather than -map 0:v:0 (which only reads one tile).
        if (spec.Kind == MediaKind.Image)
        {
            freshSourceProbe ??= await scope.ServiceProvider.GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (freshSourceProbe.Success && freshSourceProbe.TileGridStreamGroupIndex is { } tileGridIndex)
            {
                spec = spec with { ImageTileGridGroupIndex = tileGridIndex };
            }
        }

        // Inventory has no frame-rate field. Model selection needs a fresh rate even for MKV
        // without subtitles, otherwise high-frame-rate sources silently enter the SDR v1 path.
        var modelSourceProbe = freshSourceProbe;
        if (isVideoJob && rules.TargetVideoCodec is not null && modelSourceProbe is null)
        {
            modelSourceProbe = await scope.ServiceProvider.GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (!modelSourceProbe.Success)
                throw new InvalidOperationException("Fresh source probe required for VMAF model selection failed.");
        }

        var original = WithSoundContract(new OriginalSnapshot(
            media.Path,
            media.SizeBytes,
            mediaDurationSeconds,
            media.AudioTrackCount ?? 0,
            media.SubtitleTrackCount ?? 0,
            media.IsHdr,
            spec.TonemapToSdr,
            media.MediaKind,
            // A video job whose audio was re-encoded (not copied) may legitimately normalise
            // the sample rate, so the audio-fidelity gate must treat it like an audio job.
            AudioReencoded: media.MediaKind != MediaKind.Audio && spec.AudioEncoder is not null
                && media.AudioTrackCount > (spec.RemoveAudioStreamIndexes?.Count ?? 0),
            // An operator-requested stereo downmix is an intentional channel reduction.
            AudioDownmixed: spec.DownmixToStereo,
            AudioFiltered: FfmpegCommandBuilder.ResolveAudioFilter(spec).Chain is not null,
            // A requested image downscale is an intentional dimension reduction, not corruption.
            ImageDownscaleRequested: spec.ImageScaleFilter is not null,
            // Remux-only work copies encoded video frames unchanged, so a perceptual comparison
            // would add a full decode pass without providing another safety signal.
            VideoReencoded: spec.VideoCodec is not null,
            IsDolbyVision: media.IsDolbyVision,
            SourceMp4TagsCopied: FfmpegCommandBuilder.CopiesSourceMp4TagsAfterEncode(spec),
            // ffprobe describes a still's encoded picture as a video stream too. Freeze its
            // codec so a readable file under the requested suffix cannot bypass format checks.
            ExpectedVideoCodec: spec.Kind == MediaKind.Image ? spec.ImageEncoder switch
                { "mjpeg" => "mjpeg", "libwebp" => "webp", _ => throw new InvalidOperationException("Unsupported image encoder.") }
                : spec.VideoCodec,
            // The size a downscale was told to produce. The gate holds the output to this rather
            // than to the source, and it is the same PictureSize the scale filter was built from.
            ExpectedWidth: spec.ExpectedSize?.Width,
            ExpectedHeight: spec.ExpectedSize?.Height,
            Crop: spec.CropTo,
            FrameRate: spec.FrameRate,
            Deinterlaced: spec.Deinterlace,
            Denoised: spec.Denoise,
            // The tracks the kept-languages rules remove on purpose; verification holds
            // the output to exactly this plan and judges fidelity against the kept tracks.
            RemovedAudioStreamIndexes: spec.RemoveAudioStreamIndexes,
            RemovedSubtitleStreamIndexes: spec.RemoveSubtitleStreamIndexes,
            // Track cleanup (no codec, no target container) promises the container type
            // is untouched; verification holds the output to that promise.
            ContainerMustMatch: rules.TargetVideoCodec is null && rules.TargetContainer is null,
            VmafModel: QualityScoreCommandBuilder.ModelForJob(job.VmafModel, job.WorkOutputPath is not null,
                spec.CropTo?.Width ?? modelSourceProbe?.Width ?? media.Width ?? 0,
                spec.CropTo?.Height ?? modelSourceProbe?.Height ?? media.Height ?? 0,
                media.IsHdr || modelSourceProbe?.IsHdr == true, modelSourceProbe?.VideoFrameRate, spec.FrameRate is not null, job.AdaptiveVideoQuality is not null)),
            spec, rules);

        // Only a video re-encode needs a hardware/software encoder resolved. A non-null
        // VideoCodec is exactly the case the command builder re-encodes video for (audio,
        // image, and remux specs all leave it null) — gate on that rather than the file's
        // MediaKind, so a video classified Unknown still gets the selected GPU encoder
        // instead of silently falling back to the CPU library encoder.
        string? videoEncoderName = null;
        EncoderQuality? videoQuality = null;
        int? adaptiveVideoQuality = null;
        if (spec.VideoCodec is not null)
        {
            var sourceBitDepth = PixelFormatInfo.Parse(
                freshSourceProbe?.PixelFormat ?? media.PixelFormat,
                freshSourceProbe?.BitsPerRawSample ?? media.BitsPerRawSample)?.BitDepth;
            spec = spec with
            {
                SourceBitDepth = sourceBitDepth,
                SourceColorRange = freshSourceProbe?.Success == true ? freshSourceProbe.ColorRange : null
            };
            // A worker's encoder is chosen from what it proved, under the queue's mode: CPU mode
            // is a software-encoding policy that binds workers too (#425), while a vendor mode
            // names this machine's GPU family and leaves the worker its own best hardware.
            var videoEncoder = placement.RemoteWorker is { } remoteWorker
                ? superResolution is not null
                    ? WorkerEncoderCatalogue.SelectForSuperResolution(
                        spec.VideoCodec,
                        queueSettings.EncoderMode,
                        remoteWorker.VideoEncoders,
                        remoteWorker.ProtocolVersion,
                        sourceBitDepth)
                    : WorkerEncoderCatalogue.Select(
                        spec.VideoCodec,
                        queueSettings.EncoderMode,
                        remoteWorker.VideoEncoders,
                        remoteWorker.ProtocolVersion,
                        sourceBitDepth,
                        job.AvoidIntelQsv)
                : await ResolveVideoEncoderAsync(
                    spec.VideoCodec,
                    queueSettings.EncoderMode,
                    sourceBitDepth,
                    job.AvoidIntelQsv,
                    cancellationToken);
            if (videoEncoder is { Succeeded: false })
            {
                throw new InvalidOperationException(videoEncoder.Error);
            }

            videoEncoderName = videoEncoder.EncoderName;
            adaptiveVideoQuality = AdaptiveQualityScope.For(
                job.AdaptiveVideoQuality, job.AdaptiveVideoQualityEncoder, videoEncoderName);
            var videoPreset = EncoderPresetPolicy.Resolve(videoEncoderName, spec.Preset);
            if (!videoPreset.Succeeded)
            {
                throw new InvalidOperationException(videoPreset.Error);
            }
            spec = spec with { Preset = videoPreset.FfmpegPreset };

            if (spec.Crf is { } requestedQuality)
            {
                videoQuality = library?.VideoQualityStrategy == VideoQualityStrategy.AdaptiveVmaf
                    && adaptiveVideoQuality is { } adaptiveQuality
                    ? EncoderQualityPolicy.ResolveAdaptive(
                        videoEncoderName,
                        requestedQuality,
                        adaptiveQuality,
                        job.QualityRetryCount,
                        job.AdaptiveVideoQualityRetry ?? 0)
                    : EncoderQualityPolicy.Resolve(
                        videoEncoderName,
                        requestedQuality,
                        job.QualityRetryCount);
                spec = spec with { Crf = videoQuality.Effective };
            }
            logger.LogInformation(
                "Job {JobId} will encode video with '{Encoder}' (mode {Mode}, quality {QualityMode} {Effective}; requested {Requested}, retry {Retry})",
                jobId,
                videoEncoderName,
                queueSettings.EncoderMode,
                videoQuality?.Mode,
                videoQuality?.Effective,
                videoQuality?.Requested,
                videoQuality?.RetryCount);
            if (videoPreset.Effort is not null)
            {
                if (videoPreset.FfmpegPreset is null)
                {
                    logger.LogInformation(
                        "Job {JobId} requested {Effort} encoder effort; '{Encoder}' uses its driver default",
                        jobId,
                        videoPreset.Effort,
                        videoEncoderName);
                }
                else
                {
                    logger.LogInformation(
                        "Job {JobId} resolved {Effort} encoder effort to preset '{Preset}' for '{Encoder}'",
                        jobId,
                        videoPreset.Effort,
                        videoPreset.FfmpegPreset,
                        videoEncoderName);
                }
            }
        }

        // The primary command honours the hardware-decode setting except for short disposable
        // video comparisons: exact source-frame selection matters more there, and hardware decoder
        // reordering around an input seek can move the clip several frames before its VMAF
        // reference. Hardware encoding remains enabled. Normal jobs retain the existing
        // hardware-decode path and transparent software fallback.
        // A remote worker decodes in hardware only with a decoder it proved by a real decode, and
        // only for the encoder family that decoder belongs to; otherwise its command decodes in
        // software, the path every filter here is proven on. A job whose hardware-decoded candidate
        // already came back corrupt decodes in software wherever it runs next.
        var remoteHardwareDecoder = placement.RemoteWorker is { } decodingWorker
            ? RemoteHardwareDecoder(decodingWorker, videoEncoderName)
            : null;
        // New GPU-surface paths start with the source format actually proved by the worker's
        // H.264 round-trip probe. Other codecs/profiles keep software decode and GPU encode.
        if (remoteHardwareDecoder is "qsv" or "vaapi" or "cuda"
            && !HardwareDecodePolicy.SupportsProvedWorkerSource(media.VideoCodec, media.PixelFormat,
                modelSourceProbe?.VideoProfile ?? media.VideoProfile))
            remoteHardwareDecoder = null;
        var hardwareDecode = !job.PreferSoftwareDecode
            && (placement.IsRemote ? remoteHardwareDecoder is not null : true)
            && HardwareDecodePolicy.ShouldUse(
            placement.IsRemote || queueSettings.HardwareDecode,
            isDisposable,
            spec.Kind,
            spec.VideoCodec,
            spec.ClipSeconds,
            // The downscale and crop are software filters; they cannot read frames a hardware
            // decoder leaves on the GPU. Software decode keeps them working; the hardware encoder is
            // unaffected. The fps filter only re-times frames and may well pass GPU surfaces through,
            // but that path is unproven here, and software decode is the one every filter is proven on.
            requiresSoftwareFilter: spec.DownscaleTo is not null
                || spec.CropTo is not null
                || spec.TargetFrameRate is not null,
            // Codecs outside the common local hardware-decode allowlist (such as XviD/DivX) decode
            // in software here; remote workers keep their own proved decoders.
            sourceDecodableHere: placement.IsRemote
                || HardwareDecodePolicy.LocalHardwareDecodes(modelSourceProbe?.VideoCodec ?? media.VideoCodec));
        string? hardwareToneMapTransfer = null;
        var hardwareToneMapDolbyVision = media.IsDolbyVision;
        var verificationPolicy = ResolveVerificationPolicy(
            queueSettings.VerificationPolicy,
            library);
        var vmafQualityGateEnabled = verificationPolicy.QualityGateEnabled;
        var needsHardwareToneMapConfirmation = queueSettings.HdrToneMapMode == HdrToneMapMode.Hardware
            && hardwareDecode
            && spec.TonemapToSdr
            && !vmafQualityGateEnabled
            && !media.IsDolbyVision
            && (videoEncoderName?.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase) == true
                || videoEncoderName?.EndsWith("_vaapi", StringComparison.OrdinalIgnoreCase) == true);
        if (needsHardwareToneMapConfirmation)
        {
            freshSourceProbe ??= await scope.ServiceProvider
                .GetRequiredService<IMediaProbeService>()
                .ProbeAsync(media.Path, cancellationToken);
            if (freshSourceProbe.Success)
            {
                hardwareToneMapTransfer = freshSourceProbe.ColorTransfer;
                hardwareToneMapDolbyVision = freshSourceProbe.IsDolbyVision;
            }
            else
            {
                logger.LogWarning(
                    "Job {JobId}: source colour metadata could not be freshly confirmed for hardware tone mapping; using software. {Error}",
                    jobId,
                    freshSourceProbe.Error);
            }
        }
        var hardwareToneMap = HardwareToneMapPolicy.ShouldUse(
            queueSettings.HdrToneMapMode,
            hardwareDecode,
            spec.TonemapToSdr,
            vmafQualityGateEnabled,
            hardwareToneMapDolbyVision,
            hardwareToneMapTransfer,
            videoEncoderName);
        // A remote command names no path on this machine: the worker substitutes its own copy of
        // the source and its own scratch output, and the output keeps the container extension the
        // contract chose. The thread limit is this machine's, so a worker receives none.
        if (placement.IsRemote)
        {
            spec = spec with
            {
                InputPath = WorkerProtocol.InputPlaceholder,
                OutputPath = WorkerProtocol.OutputPlaceholder + Path.GetExtension(spec.OutputPath)
            };
        }
        var threads = placement.IsRemote ? 0 : queueSettings.CpuThreadLimit;
        var primaryArguments = FfmpegCommandBuilder.Build(
            spec,
            threads,
            videoEncoderName,
            OptimisedMarkerValue,
            hardwareDecode,
            hardwareToneMap);
        var softwareArguments = FfmpegCommandBuilder.Build(
            spec,
            threads,
            videoEncoderName,
            OptimisedMarkerValue,
            hardwareDecode: false,
            hardwareToneMap: false);
        var usedHardwareDecode = !primaryArguments.SequenceEqual(softwareArguments);

        return new JobWork(
            spec,
            primaryArguments,
            videoEncoderName,
            videoQuality,
            isDisposable,
            isCalibration,
            mediaDurationSeconds,
            freshSourceProbe?.Success == true ? freshSourceProbe.FrameCount : media.FrameCount,
            freshSourceProbe?.Success == true ? freshSourceProbe.VideoFrameRate : null,
            library?.MoveOnComplete ?? false,
            library?.TargetFolder,
            library?.MoveOverwrite ?? false,
            media.Id,
            original,
            verificationPolicy,
            library?.VideoQualityStrategy ?? VideoQualityStrategy.Fixed,
            library?.WorkPlacement ?? WorkPlacement.Anywhere,
            adaptiveVideoQuality,
            AutoReplacePolicy.ReplacesAutomatically(library?.AutoReplace ?? false, library?.MoveOnComplete ?? false),
            queueSettings.CpuThreadLimit,
            hardwareDecode,
            hardwareToneMap,
            usedHardwareDecode ? softwareArguments : null,
            usedHardwareDecode,
            hardwareToneMap,
            media.Width is > 0 && media.Height is > 0
                ? new PictureSize(media.Width.Value, media.Height.Value)
                : null,
            SoftwareDecodeRetryReason: job.PreferSoftwareDecode
                ? (job.RetryReason ?? HardwareDecodeFallback.SoftwareDecodeRetryReason)
                : null,
            BypassSizePreflight: job.BypassSizePreflight,
            AdaptiveAudioQuality: library?.AdaptiveAudioQuality ?? false,
            AdaptiveImageQuality: library?.AdaptiveImageQuality ?? false,
            PerceptualSearch: ReadPerceptualRetry(job),
            AdaptiveSoundtrackQuality: library?.AdaptiveSoundtrackQuality ?? false,
            PerceptualRetryCount: job.QualityRetryCount,
            SourcePixelFormat: media.PixelFormat,
            SuperResolution: superResolution,
            RealJobUpscales: realJobUpscales);
    }

    /// <summary>
    /// The decoder a worker's command may use: VideoToolbox, when the worker proved it and the
    /// encoder is VideoToolbox too. Other families are not paired with a worker decoder yet.
    /// </summary>
    /// <summary>
    /// How far into its container a file's first picture sits, or null when ffprobe reported no
    /// usable starts. Shared with local verification so both measure the same quantity.
    /// </summary>
    internal static double? ContainerLeadSeconds(MediaProbeResult probe) =>
        probe.Success && probe.VideoStartSeconds is { } video && probe.ContainerStartSeconds is { } container
            ? video - container
            : null;

    private static string? RemoteHardwareDecoder(WorkerCapabilities worker, string? videoEncoder)
    {
        var decoder = videoEncoder?.ToLowerInvariant() switch
        {
            { } encoder when encoder.EndsWith("_videotoolbox", StringComparison.Ordinal) => "videotoolbox",
            { } encoder when encoder.EndsWith("_nvenc", StringComparison.Ordinal) => "cuda",
            { } encoder when encoder.EndsWith("_qsv", StringComparison.Ordinal) => "qsv",
            { } encoder when encoder.EndsWith("_vaapi", StringComparison.Ordinal) => "vaapi",
            _ => null
        };
        // Older Windows validators refuse GPU-surface arguments. Preserve their existing
        // software-decode commands until GPU-surface command support has been negotiated.
        if (decoder is "cuda" or "qsv" or "vaapi"
            && !string.Equals(worker.OperatingSystem, "linux", StringComparison.OrdinalIgnoreCase)
            && !(string.Equals(worker.OperatingSystem, "windows", StringComparison.OrdinalIgnoreCase)
                && worker.ProtocolVersion >= 3))
            return null;
        return decoder is not null && worker.HardwareDecoders.Contains(decoder, StringComparer.OrdinalIgnoreCase)
            ? decoder : null;
    }

    /// <summary>
    /// Runs a bounded, fail-open preparation search for an adaptive library. Every candidate uses
    /// the real picture contract and the canonical VMAF scorer over deterministic source windows.
    /// Preparation may choose an encoder quality; it can never authorise replacement, and any
    /// unavailable/noisy evidence falls back to the library's value before the normal full encode.
    /// </summary>
    private async Task<JobWork?> SelectAdaptiveQualityAsync(
        int jobId,
        int executionAttempt,
        JobWork work,
        CancellationToken cancellationToken)
    {
        var baseline = work.VideoQuality!.Effective;
        OwnedScratchWorkspace? scratch = null;

        await WithJobAsync(jobId, job =>
        {
            job.Status = JobStatus.Probing;
            job.Progress = AdaptiveQualityProgress.Started;
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);
        await NotifyAsync();

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var probeService = scope.ServiceProvider.GetRequiredService<MediaProbeService>();
            var qualityService = scope.ServiceProvider.GetRequiredService<QualityScoreService>();
            var sourceProbe = await probeService.ProbeAsync(work.Original.Path, cancellationToken);
            if (!sourceProbe.Success || sourceProbe.Width is not > 0 || sourceProbe.Height is not > 0)
            {
                return await FinishAdaptiveSelectionAsync(
                    jobId,
                    work,
                    baseline,
                    fellBack: true,
                    sourceProbe.Error ?? "source dimensions are unavailable",
                    cancellationToken);
            }

            // A subtitle, chapter, attachment, or data stream may extend the container far beyond
            // the actual programme. Place every adaptive sample on the primary picture timeline so
            // a middle/late seek cannot land after EOF and create an empty, unscorable candidate.
            var samplingDuration = MediaTimelineDuration.Resolve(
                MediaKind.Video,
                sourceProbe.VideoDurationSeconds,
                work.DurationSeconds);
            if (samplingDuration is not > 0)
            {
                return await FinishAdaptiveSelectionAsync(
                    jobId, work, baseline, fellBack: true, "source video duration is unavailable", cancellationToken);
            }

            var policy = work.VerificationPolicy;
            if (!policy.QualityGateEnabled)
            {
                return await FinishAdaptiveSelectionAsync(
                    jobId, work, baseline, fellBack: true, "the VMAF target is disabled", cancellationToken,
                    expected: true);
            }

            var windows = VmafWindowPlanner.PlanAdaptive(samplingDuration.Value);
            if (windows.Count == 0)
            {
                return await FinishAdaptiveSelectionAsync(
                    jobId, work, baseline, fellBack: true, "no representative windows could be planned", cancellationToken);
            }

            var maximumCandidateBytes = SizeBudget.MaxCandidateBytes(
                work.Original.SizeBytes,
                policy.RequireSizeReduction,
                work.IsDisposable,
                work.Spec.Kind,
                videoReencoded: work.Spec.VideoCodec is not null,
                policy.MinimumSizeSavingPercent);
            var sizeBasis = maximumCandidateBytes is null || work.BypassSizePreflight
                ? null
                : await MeasureSizeForecastBasisAsync(
                    jobId, work, windows, sourceProbe, samplingDuration.Value, cancellationToken);

            scratch = await OwnedScratchWorkspace.CreateAsync(scopeFactory, claims, _workRoot, jobId, executionAttempt,
                Path.GetDirectoryName(work.Spec.OutputPath)!, "adaptive-quality", logger, cancellationToken, IsWorkDirectoryReserved);
            var measured = new List<AdaptiveQualityProbe>();
            while (true)
            {
                var decision = AdaptiveQualitySearch.Decide(baseline, measured);
                var sizeReview = SizePreflight.Review(
                    sizeBasis,
                    measured,
                    measured.LastOrDefault(),
                    decision,
                    maximumCandidateBytes,
                    work.BypassSizePreflight);
                if (sizeReview.ShouldReject)
                {
                    await RejectPredictedSizeAsync(jobId, decision.SelectedQuality, work.VideoEncoder, sizeReview, cancellationToken);
                    return null;
                }

                if (decision.Complete)
                {
                    LogSizeForecast(logger, jobId, sizeReview);
                    return await FinishAdaptiveSelectionAsync(
                        jobId,
                        RebuildWorkAtQuality(work, decision.SelectedQuality),
                        decision.SelectedQuality,
                        decision.FellBack,
                        decision.Reason,
                        cancellationToken);
                }

                var candidate = await MeasureAdaptiveCandidateAsync(
                    jobId,
                    work,
                    decision.NextQuality!.Value,
                    measured.Count,
                    windows,
                    samplingDuration.Value,
                    sourceProbe,
                    policy,
                    qualityService,
                    probeService,
                    scratch,
                    cancellationToken);
                if (candidate is null)
                {
                    return await FinishAdaptiveSelectionAsync(
                        jobId,
                        work,
                        baseline,
                        fellBack: true,
                        "a sample encode or VMAF measurement was unavailable",
                        cancellationToken);
                }

                measured.Add(candidate);
                logger.LogInformation(
                    "Job {JobId}: adaptive quality candidate {Quality} {Outcome} the VMAF target with {EncodedBytes} encoded video bytes ({Scores})",
                    jobId,
                    candidate.Quality,
                    candidate.MeetsTarget ? "met" : "missed",
                    candidate.EncodedBytes,
                    AdaptiveProbeReport.Describe(candidate, policy));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Job {JobId}: adaptive quality preparation failed; using the library quality {Quality}",
                jobId,
                baseline);
            return await FinishAdaptiveSelectionAsync(
                jobId, work, baseline, fellBack: true, ex.Message, CancellationToken.None);
        }
        finally
        {
            if (scratch is not null) await scratch.DisposeAsync();
        }
    }

    private async Task<AdaptiveQualityProbe?> MeasureAdaptiveCandidateAsync(
        int jobId,
        JobWork work,
        int qualityValue,
        int candidateIndex,
        IReadOnlyList<VmafWindow> windows,
        double sourceVideoDurationSeconds,
        MediaProbeResult sourceProbe,
        VerificationPolicy policy,
        QualityScoreService qualityService,
        MediaProbeService probeService,
        OwnedScratchWorkspace scratch,
        CancellationToken cancellationToken)
    {
        var results = new List<QualityResult>(windows.Count);
        var windowBytesMeasured = new List<long>(windows.Count);
        for (var index = 0; index < windows.Count; index++)
        {
            var window = windows[index];
            var outputPath = Path.Combine(
                scratch.Root,
                $"q{qualityValue}-window{index}{Path.GetExtension(work.Spec.OutputPath)}");
            var sampleSpec = work.Spec with
            {
                OutputPath = outputPath,
                Crf = qualityValue,
                ClipStartSeconds = window.StartSeconds,
                ClipSeconds = window.DurationSeconds,
                // VMAF judges the primary picture only. Excluding unrelated tracks makes the
                // measured bytes a real video-size comparison and prevents copied audio or
                // subtitles from dominating a bounded quality probe.
                VideoOnly = true
            };
            var primary = FfmpegCommandBuilder.Build(
                sampleSpec,
                work.CpuThreadLimit,
                work.VideoEncoder,
                // Candidate windows seek into independently encoded long-GOP sources. Keep source
                // decode in software so decoder reordering cannot select adjacent frames and make
                // motion look like compression damage; the actual hardware encoder, video codec,
                // container, and picture filters remain unchanged. VMAF-gated HDR tone mapping
                // already uses the canonical software transform for the full job too.
                hardwareDecode: false,
                hardwareToneMap: false);

            FfmpegRun run;
            try
            {
                run = await RunFfmpegAsync(
                    jobId,
                    outputPath,
                    primary,
                    window.DurationSeconds,
                    FrameRatePlanner.ScaleFrameCount(
                        FfmpegProgressCalculator.ExpectedFramesForWindow(
                            sourceProbe.FrameCount,
                            sourceVideoDurationSeconds,
                            window.DurationSeconds,
                            sourceProbe.VideoFrameRate),
                        sourceProbe.VideoFrameRate,
                        work.Spec.TargetFrameRate),
                    IsHardwareEncoder(work.VideoEncoder),
                    cancellationToken,
                    progressMap: progress => AdaptiveQualityProgress.Map(
                        candidateIndex,
                        index,
                        windows.Count,
                        AdaptiveQualityPhase.Encoding,
                        progress));
            }
            finally { scratch.Capture(outputPath); }
            if (run.ExitCode != 0)
            {
                logger.LogWarning(
                    "Job {JobId}: adaptive sample {Sample} at quality {Quality} failed: {Error}",
                    jobId,
                    index + 1,
                    qualityValue,
                    run.Error);
                return null;
            }

            var windowBytes = new FileInfo(outputPath).Length;
            if (windowBytes <= 0)
            {
                logger.LogWarning(
                    "Job {JobId}: adaptive sample {Sample} at quality {Quality} produced no measurable bytes",
                    jobId,
                    index + 1,
                    qualityValue);
                return null;
            }
            windowBytesMeasured.Add(windowBytes);

            var candidateProbe = await probeService.ProbeAsync(outputPath, cancellationToken);
            var candidateDepth = PixelFormatInfo.Parse(candidateProbe.PixelFormat, candidateProbe.BitsPerRawSample)?.BitDepth;
            var context = new QualityMeasurementContext(
                sourceProbe.Width!.Value,
                sourceProbe.Height!.Value,
                work.Original.IsHdr,
                work.Original.HdrConvertedToSdr,
                ReferenceStartSeconds: window.StartSeconds,
                ReferenceDurationSeconds: sourceVideoDurationSeconds,
                DistortedStartSeconds: null,
                MeasureDurationSeconds: window.DurationSeconds,
                FrameSubsample: policy.VmafFrameSubsample,
                // Selection is a correctness decision rather than a throughput optimisation.
                // Software decode gives repeatable frame ordering across CPU/QSV/NVENC/VA-API.
                Acceleration: VmafAcceleration.None,
                // A capped encode kept every other frame; decimating the reference the same way
                // lines the judged frames up with the kept ones.
                ReferenceFrameRate: work.Spec.TargetFrameRate ?? sourceProbe.VideoFrameRate,
                ReferenceCrop: work.Spec.CropTo,
                ReferenceDecimation: work.Spec.FrameRate,
                ReferenceDeinterlace: work.Spec.Deinterlace,
                ReferenceDenoise: work.Spec.Denoise,
                // As on a worker: the candidate is a clip cut out of the source, so the reference
                // window is cut before its cadence is normalised rather than after.
                DistortedIsCutClip: true,
                ModelVersion: work.Original.VmafModel,
                EncodedVideo: candidateDepth is { } bits && candidateProbe.Width is { } width && candidateProbe.Height is { } height
                    ? new(width, height, bits) : null);
            var measurementProgress = new Progress<double>(progress =>
            {
                var mapped = AdaptiveQualityProgress.Map(
                    candidateIndex,
                    index,
                    windows.Count,
                    AdaptiveQualityPhase.Measuring,
                    progress);
                _ = UpdateProgressAsync(jobId, mapped);
                _ = BroadcastProgressAsync(jobId, mapped, null, null, null);
            });
            var result = await qualityService.MeasureAsync(
                work.Original.Path,
                outputPath,
                context,
                cancellationToken,
                measurementProgress);
            result = await VmafSoftwareConfirmation.ConfirmAsync(
                result,
                policy,
                () => qualityService.MeasureAsync(
                    work.Original.Path,
                    outputPath,
                    VmafSoftwareConfirmation.SoftwareContext(context),
                    cancellationToken));
            if (!result.Measured || result.Scores is null)
            {
                logger.LogWarning(
                    "Job {JobId}: adaptive sample {Sample} at quality {Quality} could not be scored: {Error}",
                    jobId,
                    index + 1,
                    qualityValue,
                    result.Error);
                return null;
            }

            results.Add(result);
            await scratch.TryDeleteAsync(outputPath);
        }

        var combined = QualityScoreAggregator.Combine(
            results,
            "Adaptive early, middle and late samples");
        return combined.Scores is { } scores
            ? new AdaptiveQualityProbe(
                qualityValue,
                VmafSoftwareConfirmation.MeetsGate(scores, policy),
                windowBytesMeasured.Sum(),
                scores,
                windowBytesMeasured)
            : null;
    }

    private async Task<JobWork> FinishAdaptiveSelectionAsync(
        int jobId,
        JobWork work,
        int selectedQuality,
        bool fellBack,
        string reason,
        CancellationToken cancellationToken,
        // True only where falling back is the configured answer rather than a failure to learn
        // anything: a library with no quality gate has nothing for a search to measure against.
        bool expected = false)
    {
        await WithJobAsync(jobId, job =>
        {
            job.Status = JobStatus.Transcoding;
            job.Progress = 0;
            job.RecordAdaptiveVideoQuality(selectedQuality, work.VideoEncoder);
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);
        // A fall-back is a warning, not news. The search running and learning nothing is the
        // feature not working, and logged at the same level as a success it is indistinguishable
        // from one: a hundred and seven jobs fell back over a fortnight, encoded at the library's
        // quality, came out larger than their sources and failed the size gate, and the line saying
        // so scrolled past among the ordinary ones.
        //
        // A library with no quality gate is the exception. There is nothing to search against and
        // nothing wrong, so that stays ordinary information.
        logger.Log(
            AdaptiveSelectionOutcome.SeverityOf(fellBack, expected),
            "Job {JobId}: adaptive quality {Outcome}; full encode will use {Mode} {Quality}. {Reason}",
            jobId,
            AdaptiveSelectionOutcome.Describe(fellBack, expected),
            work.VideoQuality?.Mode,
            selectedQuality,
            reason);
        await NotifyAsync();
        return work;
    }

    internal async Task RejectPredictedSizeAsync(
        int jobId, int selectedQuality, string? encoder, SizePreflightAssessment forecast, CancellationToken cancellationToken)
    {
        await _dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null || job.Status != JobStatus.Probing) return;
            SizePredictionFailure.Apply(job, selectedQuality, forecast.Reason, DateTimeOffset.UtcNow, rejectedOn: encoder);
            await ApplyFailureTrackingAsync(db, job, JobStatus.Failed);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally { _dbLock.Release(); }
        logger.LogInformation(
            "Job {JobId}: full encode rejected by a size prediction; samples were {Ratio:P1} of the source video, projecting {ProjectedBytes} bytes",
            jobId, forecast.VideoRatio, forecast.ProjectedBytes);
        await NotifyAsync();
    }

    internal async Task FailLegacySizeReviewsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var held = await db.Jobs.Where(j => j.Type == JobType.Normal && j.Status == JobStatus.AwaitingSizeReview)
            .ToListAsync(cancellationToken);
        foreach (var job in held)
        {
            SizePredictionFailure.Apply(job, job.AdaptiveVideoQuality, job.ErrorMessage, DateTimeOffset.UtcNow);
            await ApplyFailureTrackingAsync(db, job, JobStatus.Failed);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (held.Count > 0)
        {
            logger.LogInformation("Marked {Count} existing size-review jobs as predicted size failures; originals were unchanged", held.Count);
            await NotifyAsync();
        }
    }

    /// <summary>
    /// Fails a job before any encoding when its library saves optimised files into a folder the
    /// rule refuses, which would otherwise only be found out after the whole encode, here or on a
    /// worker. True when the job was failed: nothing has been written and the original is
    /// untouched. Failed rather than skipped, so automatic queueing does not pick the file up again
    /// every cycle while the folder stays wrong.
    /// </summary>
    public async Task<bool> RefusedForSaveFolderAsync(int jobId, CancellationToken cancellationToken)
    {
        string? saveFolder;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            saveFolder = await db.Libraries.AsNoTracking()
                .Where(library => library.MoveOnComplete
                    && db.Jobs.Any(job => job.Id == jobId && job.LibraryId == library.Id))
                .Select(library => library.TargetFolder)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (saveFolder is null
            || await SaveElsewhere().RefusalBeforeEncodingAsync(saveFolder, cancellationToken) is not { } refusal)
        {
            return false;
        }

        await CompleteAsync(jobId, JobStatus.Failed, error: refusal);
        await NotifyJobFailedAsync(jobId, refusal);
        logger.LogWarning("Job {JobId}: not encoded — {Reason}", jobId, refusal);
        return true;
    }

    /// <summary>
    /// Fails a job before any encoding when its source's own picture ends so far short of its audio
    /// that the Source video timeline gate must reject every encode of it (#241). True when the job
    /// was failed. Everything else — a clear source, an unreadable one, an indeterminate scan — goes
    /// on to be encoded and verified as before, so this can only save work, never withhold it.
    /// </summary>
    public async Task<bool> HeldBySourceTimelineAsync(int jobId, string sourcePath, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var verdict = await scope.ServiceProvider
            .GetRequiredService<ISourceTimelinePreflight>()
            .CheckAsync(sourcePath, cancellationToken);
        if (!verdict.Short)
        {
            return false;
        }

        await CompleteAsync(jobId, JobStatus.Failed, error: verdict.Reason);
        logger.LogInformation("Job {JobId}: {Reason}", jobId, verdict.Reason);
        return true;
    }

    /// <summary>
    /// What the source itself spent on the sample windows, for the size forecast. Null, with the
    /// reason logged, when the windows cannot be read: the forecast then abstains and the final
    /// size gate is left to decide, exactly as before any forecast existed.
    /// </summary>
    private async Task<SizeForecastBasis?> MeasureSizeForecastBasisAsync(
        int jobId,
        JobWork work,
        IReadOnlyList<VmafWindow> windows,
        MediaProbeResult sourceProbe,
        double samplingDurationSeconds,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var measured = await scope.ServiceProvider
            .GetRequiredService<ISourceWindowBytesProbe>()
            .MeasureAsync(work.Original.Path, windows, sourceProbe.ContainerStartSeconds, cancellationToken);
        var basis = measured is null
            ? null
            : SizeForecastBasis.From(work.Original.SizeBytes, measured, work.Spec, samplingDurationSeconds);
        if (basis is null)
        {
            logger.LogInformation(
                "Job {JobId}: source bytes over the sample windows could not be read; no size forecast for this search",
                jobId);
        }
        return basis;
    }

    /// <summary>
    /// The size-forecast basis for a search a worker is running. Measured here, on the control
    /// plane's own copy of the source, because the worker's copy is the same bytes and the
    /// judgement belongs here; the worker only reports what its samples came to.
    /// </summary>
    public async Task<SizeForecastBasis?> MeasureSizeForecastBasisAsync(
        int jobId,
        WorkerCapabilities worker,
        CancellationToken cancellationToken)
    {
        JobWork? work;
        try
        {
            work = await LoadWorkAsync(jobId, new EncodePlacement(worker), cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or JobNoLongerEligibleException)
        {
            return null;
        }
        if (work is not { } loaded)
        {
            return null;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var sourceProbe = await scope.ServiceProvider
            .GetRequiredService<IMediaProbeService>()
            .ProbeAsync(loaded.Original.Path, cancellationToken);
        // The same windows the worker was asked to encode, planned from the same timeline.
        var samplingDuration = MediaTimelineDuration.Resolve(
            MediaKind.Video,
            sourceProbe.VideoDurationSeconds,
            loaded.DurationSeconds);
        if (samplingDuration is not > 0)
        {
            return null;
        }

        return await MeasureSizeForecastBasisAsync(
            jobId,
            loaded,
            VmafWindowPlanner.PlanAdaptive(samplingDuration.Value),
            sourceProbe,
            samplingDuration.Value,
            cancellationToken);
    }

    /// <summary>
    /// Every forecast that let a job through is logged beside the one that rejected a job, so its
    /// accuracy can be checked against the finished file rather than taken on trust.
    /// </summary>
    internal static void LogSizeForecast(ILogger logger, int jobId, SizePreflightAssessment forecast)
    {
        if (forecast.ProjectedBytes is { } projected)
        {
            logger.LogInformation(
                "Job {JobId}: size forecast — samples were {Ratio:P1} of the source video over the same scenes, projecting {ProjectedBytes} bytes ({Change:+0.0;-0.0}% against the source)",
                jobId, forecast.VideoRatio, projected, forecast.ProjectedPercentChange);
        }
    }

    private static JobWork RebuildWorkAtQuality(JobWork work, int selectedQuality)
    {
        var spec = work.Spec with { Crf = selectedQuality };
        var primary = FfmpegCommandBuilder.Build(
            spec,
            work.CpuThreadLimit,
            work.VideoEncoder,
            OptimisedMarkerValue,
            work.HardwareDecodeRequested,
            work.HardwareToneMapRequested);
        var software = FfmpegCommandBuilder.Build(
            spec,
            work.CpuThreadLimit,
            work.VideoEncoder,
            OptimisedMarkerValue,
            hardwareDecode: false,
            hardwareToneMap: false);
        return work with
        {
            Spec = spec,
            Arguments = primary,
            VideoQuality = work.VideoQuality! with { Effective = selectedQuality },
            SoftwareFallbackArguments = primary.SequenceEqual(software) ? null : software,
            UsedHardwareDecode = !primary.SequenceEqual(software)
        };
    }

    internal static bool TrackCleanupHasNoRemovalWork(
        RuleProfile profile,
        int audioRemovalCount,
        int subtitleRemovalCount) =>
        profile == RuleProfile.TrackCleanup && audioRemovalCount + subtitleRemovalCount == 0;

    /// <summary>
    /// Why a job that only removes tracks would save too little for its library's minimum, or null
    /// when it saves enough, sets no minimum, or does more than remove tracks. Sizes come from the
    /// fresh probe when there is one, because they line up with the tracks it just listed.
    /// </summary>
    internal static string? TrackRemovalMinimumRefusal(
        MediaProperties media,
        RuleSettings rules,
        IReadOnlyList<int> audioRemovals,
        IReadOnlyList<int> subtitleRemovals,
        MediaProbeResult? freshProbe)
    {
        var minimum = TrackSavingMinimum.Of(rules);
        if (!minimum.IsSet || audioRemovals.Count + subtitleRemovals.Count == 0 || !CandidateEvaluator.OnlyRemovesTracks(media, rules))
        {
            return null;
        }

        return minimum.Refusal(TrackRemovalSaving.Measure(
            media.SizeBytes,
            freshProbe?.AudioTrackBytes ?? media.AudioTrackBytes,
            audioRemovals,
            freshProbe?.SubtitleTrackBytes ?? media.SubtitleTrackBytes,
            subtitleRemovals));
    }

    private sealed class JobNoLongerEligibleException(string message) : Exception(message);

    private sealed class LibraryUnavailableException(string? folder)
        : InvalidOperationException(MissingSource.LibraryUnavailableMessage(folder));

    /// <summary>
    /// A source a media manager upgraded, renamed or removed while its job waited ends the job as
    /// skipped, without a failure notification. A library folder that cannot be seen is an outage
    /// and fails loudly instead, so a dropped share is never mistaken for a run of upgrades (#610).
    /// </summary>
    private static void ThrowIfSourceMissing(string sourcePath, string? libraryRoot)
    {
        var (verdict, unavailableFolder) = MissingSource.Inspect(sourcePath, libraryRoot);
        switch (verdict)
        {
            case MissingSourceVerdict.Replaced:
                throw new JobNoLongerEligibleException(MissingSource.SkipReason);
            case MissingSourceVerdict.LibraryUnavailable:
                throw new LibraryUnavailableException(unavailableFolder);
        }
    }

    private async Task ThrowIfSourceMissingAsync(int jobId, string sourcePath, CancellationToken cancellationToken)
    {
        if (File.Exists(sourcePath)) return;
        await using var scope = scopeFactory.CreateAsyncScope();
        var libraryRoot = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs
            .AsNoTracking()
            .Where(job => job.Id == jobId)
            .Select(job => job.MediaFile!.Library!.Path)
            .FirstOrDefaultAsync(cancellationToken);
        ThrowIfSourceMissing(sourcePath, libraryRoot);
    }

    internal sealed record FfmpegRun(int ExitCode, string? Error, string? Log, bool SizeGateFailed = false);

    private async Task<FfmpegRun> RunFfmpegAsync(
        int jobId,
        string outputPath,
        IReadOnlyList<string> arguments,
        double? durationSeconds,
        int? expectedFrameCount,
        bool hardwareEncoder,
        CancellationToken cancellationToken,
        bool reportProgress = true,
        Func<double, double>? progressMap = null,
        long? maxCandidateBytes = null,
        long? minCandidateBytes = null,
        string? ffmpegOverride = null)
    {
        // Every attempt must recreate the directory: rejecting a candidate prunes its empty
        // parent. Reserve it before creation so another job's cleanup cannot remove it while
        // FFmpeg is opening the output; keep that reservation through retries and cancellation.
        using var outputDirectory = WorkPaths.PrepareOutputDirectory(outputPath, ReserveWorkDirectory);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(ffmpegOverride) ? transcodeOptions.Ffmpeg : ffmpegOverride,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        using var trace = ToolTrace.Start(process.StartInfo);
        process.Start();

        // Make this ffmpeg visible to the metrics broadcaster so it can read the process's GPU
        // counters, and flag whether it uses a hardware encoder for the sidebar indicator.
        using var registration = encodes.Track(process.Id, hardwareEncoder);
        // A job claimed just before a manual pause landed must not keep encoding through it.
        pauseManager.OnEncodeStarted(process.Id);

        // FFmpeg's machine-readable progress protocol is isolated on stdout. Stderr remains a
        // diagnostic stream, and both pipes are consumed concurrently so neither can block FFmpeg.
        var stallMonitor = new EncodeStallMonitor(DateTimeOffset.UtcNow);
        var progressTask = ReadProgressAsync(
            process,
            jobId,
            durationSeconds,
            expectedFrameCount,
            reportProgress,
            progressMap,
            stallMonitor,
            cancellationToken);
        var stderrTask = ReadStderrAsync(process, trace, cancellationToken);

        EncodeWaitResult? stopped = null;
        try
        {
            stopped = await WaitForExitOrStallAsync(
                process, jobId, stallMonitor, outputPath, maxCandidateBytes, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            KillQuietly(process);
            try
            {
                // Observe both readers after terminating their writer. Cancellation is already the
                // outcome, so any shutdown-only pipe exception must not replace it.
                await Task.WhenAll(progressTask, stderrTask);
            }
            catch (Exception)
            {
                // The original cancellation remains authoritative.
            }
            throw;
        }

        await progressTask;
        var stderr = await stderrTask;
        // Stopped on purpose: the reason is recorded as the job's, not as FFmpeg failing.
        if (stopped is null) trace.Completed(process.ExitCode);
        if (stopped?.BudgetExceededAtBytes is { } observed)
        {
            return new FfmpegRun(-1,
                $"Size saving: candidate reached {observed:n0} bytes, exceeding the {maxCandidateBytes:n0}-byte budget before encoding finished.",
                stderr.Log,
                SizeGateFailed: true);
        }
        if (stopped?.Stall is { } stalledAs)
        {
            // A killed process reports a signal exit, never zero; the guard keeps a stall from ever
            // being read as success should a platform report otherwise.
            var exitCode = process.ExitCode == 0 ? -1 : process.ExitCode;
            return new FfmpegRun(exitCode, stallMonitor.Describe(stalledAs), stderr.Log);
        }

        // FFmpeg can finish and write its final mux overhead between budget polls. Apply the
        // frozen limit once more before any decode or VMAF work on the completed file.
        if (process.ExitCode == 0 && maxCandidateBytes is { } maximum
            && TryReadOutputSize(outputPath) is { } finalBytes
            && SizeBudget.Exceeded(finalBytes, maximum))
        {
            return new FfmpegRun(-1,
                $"Size saving: finished candidate is {finalBytes:n0} bytes, exceeding the {maximum:n0}-byte budget.",
                stderr.Log,
                SizeGateFailed: true);
        }

        if (process.ExitCode == 0 && minCandidateBytes is { } minimum
            && TryReadOutputSize(outputPath) is { } finalSize
            && SizeBudget.Below(finalSize, minimum))
        {
            return new FfmpegRun(-1,
                $"Compression ceiling: finished candidate is {finalSize:n0} bytes, below the {minimum:n0}-byte floor.",
                stderr.Log,
                SizeGateFailed: true);
        }

        return process.ExitCode == 0
            ? new FfmpegRun(process.ExitCode, null, null)
            : new FfmpegRun(process.ExitCode, stderr.Tail, stderr.Log);
    }

    private static readonly TimeSpan StallCheckInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SizeBudgetCheckInterval = TimeSpan.FromSeconds(2);

    // Waits for ffmpeg to exit, asking the stall monitor on a timer whether it still deserves the
    // wait. A stalled process is killed and the kind of stall returned so the caller can fail the
    // job with a reason instead of holding a queue slot until someone restarts the container.
    private sealed record EncodeWaitResult(EncodeStallKind? Stall = null, long? BudgetExceededAtBytes = null);

    private async Task<EncodeWaitResult?> WaitForExitOrStallAsync(
        Process process,
        int jobId,
        EncodeStallMonitor stallMonitor,
        string outputPath,
        long? maxCandidateBytes,
        CancellationToken cancellationToken)
    {
        var exited = process.WaitForExitAsync(cancellationToken);
        var checkInterval = maxCandidateBytes is null ? StallCheckInterval : SizeBudgetCheckInterval;
        while (await Task.WhenAny(exited, Task.Delay(checkInterval, cancellationToken)) != exited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (maxCandidateBytes is { } maximum
                && TryReadOutputSize(outputPath) is { } bytes
                && SizeBudget.Exceeded(bytes, maximum))
            {
                logger.LogInformation(
                    "Job {JobId}: size-saving budget exceeded at {ObservedBytes} bytes (limit {MaxBytes}); stopping encode",
                    jobId, bytes, maximum);
                KillQuietly(process);
                await exited;
                return new EncodeWaitResult(BudgetExceededAtBytes: bytes);
            }
            if (stallMonitor.Check(DateTimeOffset.UtcNow, pauseManager.IsPaused) is not { } stall)
            {
                continue;
            }

            logger.LogWarning("Job {JobId}: {Reason}", jobId, stallMonitor.Describe(stall));
            KillQuietly(process);
            await exited;
            return new EncodeWaitResult(Stall: stall);
        }

        await exited;
        return null;
    }

    private static long? TryReadOutputSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed record FfmpegStderr(string? Tail, string? Log);

    // Reads the stable -progress protocol from stdout. Persisted progress is throttled to roughly
    // one-percent steps, while live telemetry is sent for every block. Both paths fail independently
    // and recover on the next block so a transient database or SignalR error cannot stop pipe
    // consumption and deadlock an otherwise healthy encode.
    private async Task ReadProgressAsync(
        Process process,
        int jobId,
        double? durationSeconds,
        int? expectedFrameCount,
        bool reportProgress,
        Func<double, double>? progressMap,
        EncodeStallMonitor stallMonitor,
        CancellationToken cancellationToken)
    {
        var parser = new FfmpegProgressProtocolParser();
        var lastObserved = 0.0;
        var lastPersisted = 0.0;
        var hasPersisted = false;
        var persistenceWarningLogged = false;
        var broadcastWarningLogged = false;

        string? line;
        while ((line = await process.StandardOutput.ReadLineAsync(cancellationToken)) is not null)
        {
            // Every line is proof of life, parsed or not; the final block starts the exit clock.
            var parsed = parser.ParseLine(line);
            if (parsed is { IsFinal: true })
            {
                stallMonitor.FinalReported(DateTimeOffset.UtcNow);
            }
            else
            {
                stallMonitor.Touch(DateTimeOffset.UtcNow);
            }

            if (parsed is not { } sample || !reportProgress)
            {
                continue;
            }

            // The final block is worth reporting even when it carries nothing measurable (a source
            // with neither a duration nor a frame count): "finishing" is a fact about the process,
            // not a reading of the bar.
            var reading = FfmpegProgressCalculator.Measure(durationSeconds, expectedFrameCount, sample);
            var estimateExhausted = reading?.EstimateExhausted ?? false;
            if (reading is not { } measuredReading)
            {
                if (!sample.IsFinal)
                {
                    continue;
                }

                measuredReading = new FfmpegProgressReading(lastObserved, EstimateExhausted: false);
            }
            var measuredProgress = measuredReading.Progress;

            // Some inputs contain discontinuous timestamps. Never let one make the visible or
            // persisted bar move backwards.
            var progress = Math.Max(
                lastObserved,
                progressMap?.Invoke(measuredProgress) ?? measuredProgress);
            lastObserved = progress;

            if (progress > lastPersisted && (!hasPersisted || progress - lastPersisted >= 0.01))
            {
                try
                {
                    await UpdateProgressAsync(jobId, progress);
                    lastPersisted = progress;
                    hasPersisted = true;
                }
                catch (Exception ex)
                {
                    if (!persistenceWarningLogged)
                    {
                        logger.LogWarning(
                            ex,
                            "Job {JobId}: progress persistence failed; continuing to consume FFmpeg progress",
                            jobId);
                        persistenceWarningLogged = true;
                    }
                }
            }

            // Two cases have nothing left to estimate. After FFmpeg's final block the output is
            // complete and only the exit remains, so the UI is told "finishing". When every clock
            // has run past its expected end the encode is still going but the expectation was
            // wrong, so a seconds-left figure would be computed from a bar that can no longer
            // move; speed and fps stay, the estimate goes.
            var eta = !sample.IsFinal && !estimateExhausted && sample.Speed is { } speed && durationSeconds is > 0
                ? FfmpegProgressParser.EstimateRemainingSeconds(
                    durationSeconds.Value,
                    measuredProgress * durationSeconds.Value,
                    speed)
                : null;
            try
            {
                await BroadcastProgressAsync(jobId, progress, sample.Fps, sample.Speed, eta, sample.IsFinal);
            }
            catch (Exception ex)
            {
                if (!broadcastWarningLogged)
                {
                    logger.LogWarning(
                        ex,
                        "Job {JobId}: live progress broadcast failed; continuing to consume FFmpeg progress",
                        jobId);
                    broadcastWarningLogged = true;
                }
            }
        }
    }

    // Keeps the last few stderr lines for a one-line failure message and the complete bounded
    // diagnostic stream for the API. Progress is on stdout, so no warning or error is filtered out.
    // The tail holds distinct lines: FFmpeg repeats a warning once per stream, and a file with
    // twenty audio tracks buries the one line that says what actually went wrong under twenty
    // identical copies of something harmless. The full log keeps every copy.
    private static async Task<FfmpegStderr> ReadStderrAsync(
        Process process,
        ToolRun trace,
        CancellationToken cancellationToken)
    {
        var tail = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var log = new FfmpegLogBuffer();

        string? line;
        while ((line = await process.StandardError.ReadLineAsync(cancellationToken)) is not null)
        {
            log.Append(line);
            trace.Line(line);
            if (!seen.Add(line))
            {
                continue;
            }

            tail.Enqueue(line);
            while (tail.Count > 12)
            {
                seen.Remove(tail.Dequeue());
            }
        }

        return new FfmpegStderr(
            tail.Count > 0 ? string.Join('\n', tail) : null,
            log.ToLog());
    }

    // Translate known ffmpeg failures into a clear, actionable reason; fall back to the raw
    // stderr tail for anything unrecognised. Reserved partial outputs retain their diagnostic row.
    private async Task FailFromFfmpegRunAsync(int jobId, int executionAttempt, string outputPath, FfmpegRun run)
    {
        var error = FfmpegErrorInterpreter.Explain(run.Error)
            ?? run.Error
            ?? $"ffmpeg exited with code {run.ExitCode}";
        if (await FailStoppedOutputAsync(jobId, executionAttempt, outputPath, error, run.SizeGateFailed))
            await NotifyJobFailedAsync(jobId, error);
    }

    internal Task<bool> FailStoppedOutputAsync(int jobId, int executionAttempt, string outputPath,
        string error, bool sizeGateFailed) =>
        CompleteAsync(jobId, JobStatus.Failed, error: error,
            immediateAutoExclusion: sizeGateFailed ? ImmediateAutoExclusionReason.SizeSaving : ImmediateAutoExclusionReason.None,
            executionAttempt: executionAttempt, discardStoppedOutput: true, expectedOutputPath: outputPath);

    private async Task BeginTranscodeAsync(
        int jobId,
        TranscodeSpec spec,
        IReadOnlyList<string> arguments,
        string? videoEncoder,
        EncoderQuality? videoQuality,
        CancellationToken cancellationToken)
    {
        // The audio filter the command actually carries, recorded on the job so the queue can
        // show what was done to the audio without the operator reading the whole command.
        var audioFilter = FfmpegCommandBuilder.ResolveAudioFilter(spec);
        if (audioFilter.Layout.Blocked)
        {
            logger.LogInformation(
                "Job {JobId} keeps the source surround layout: {Reason}",
                jobId, audioFilter.Layout.Reason);
        }

        await WithJobAsync(jobId, job =>
        {
            job.WorkOutputPath = spec.OutputPath;
            job.FfmpegArguments = string.Join(' ', arguments);
            job.AppliedAudioFilter = FfmpegCommandBuilder.AudioFilterChain(spec);
            job.VideoEncoder = videoEncoder;
            job.RequestedVideoQuality = videoQuality?.Requested;
            job.EffectiveVideoQuality = videoQuality?.Effective;
            job.VideoQualityMode = videoQuality?.Mode;
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);
    }

    private Task UpdateProgressAsync(int jobId, double progress) =>
        WithJobAsync(jobId, job =>
        {
            job.Progress = progress;
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, CancellationToken.None);

    /// <summary>
    /// Number of terminal failures of a file's current version before it is auto-excluded. Surfaces
    /// on the library's Excluded tab and is fully reversible there.
    /// </summary>
    private const int AutoExcludeFailureThreshold = AutoExclusionPolicy.DefaultFailureThreshold;

    private async Task<bool> CompleteAsync(
        int jobId,
        JobStatus status,
        double? progress = null,
        string? error = null,
        ImmediateAutoExclusionReason immediateAutoExclusion = ImmediateAutoExclusionReason.None,
        int? executionAttempt = null,
        bool discardStoppedOutput = false,
        string? expectedOutputPath = null,
        bool countFailure = true)
    {
        await _dbLock.WaitAsync(CancellationToken.None);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var write = await db.BeginWriteAsync();
            var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, CancellationToken.None);
            if (job is null || executionAttempt is { } expected && (job.ExecutionAttempt != expected
                    || job.Status is not (JobStatus.Probing or JobStatus.Transcoding or JobStatus.Verifying or JobStatus.Cancelled))
                || job.Status == JobStatus.Cancelled && status != JobStatus.Cancelled
                || expectedOutputPath is not null && job.WorkOutputPath != expectedOutputPath)
            {
                return false;
            }

            if (discardStoppedOutput && executionAttempt is { } owner)
                await RuntimeOutputCleanup.TryDiscardAsync(db, claims, job, owner, _workRoot,
                    IsWorkDirectoryReserved, CancellationToken.None, _running.ContainsKey);
            job.Status = status;
            if (progress is { } value)
            {
                job.Progress = value;
            }
            if (error is not null)
            {
                job.ErrorMessage = error;
            }
            // Classify and store the reason once, the moment it fails, so the diagnostics summary can
            // group in the database and the class is stable even if the message is later edited.
            if (status == JobStatus.Failed)
            {
                job.FailureCategory = FailureClassifier.Classify(job.ErrorMessage);
            }
            if (status == JobStatus.Cancelled) job.FinishedAt ??= DateTimeOffset.UtcNow;
            else job.FinishedAt = DateTimeOffset.UtcNow;
            job.UpdatedAt = DateTimeOffset.UtcNow;

            if (status != JobStatus.Failed || countFailure)
                await ApplyFailureTrackingAsync(db, job, status, immediateAutoExclusion);
            await db.SaveChangesAsync(CancellationToken.None);
            await write.CommitAsync();
            return true;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    internal static void ResetForSoftwareDecode(Job job, DateTimeOffset nowUtc)
    {
        job.Status = JobStatus.Transcoding;
        job.Progress = 0;
        job.VerificationPassed = null;
        // This is the same source attempt, with a different decoder; retain its identity.
        job.VerifiedSourceSha256 = null;
        job.VerifiedOutputSha256 = null;
        job.VerifiedAt = null;
        job.OutputSizeBytes = null;
        job.UpdatedAt = nowUtc;
    }

    // Begin a fresh attempt on a claimed job. A retry must not carry the previous attempt's
    // failure state: clearing the error and its classification means a job that later succeeds is
    // no longer grouped as a failure (the stale-category bug), and a retry in flight never shows a
    // reason from the run before it. Internal so the pure field reset can be unit tested.
    internal static void PrepareForAttempt(Job job, DateTimeOffset nowUtc)
    {
        job.Status = JobStatus.Transcoding;
        job.SkippedQualitySearches = null;
        job.Attempt += 1;
        job.ExecutionAttempt += 1;
        job.AdaptiveAudioBitrateKbps = null;
        job.AdaptiveImageQuality = null;
        if (job.RetryReason != "HigherPerceptualQualityRetry") job.PerceptualSearchJson = null;
        job.SoundtrackSearchJson = null;
        job.StartedAt = nowUtc;
        job.UpdatedAt = nowUtc;
        job.ErrorMessage = null;
        job.FailureCategory = null;
        job.ProcessLog = null;
        job.FfmpegArguments = null;
        job.VideoEncoder = null;
        // Calibration's requested quality is the candidate being tested, not a stale result.
        if (job.Type == JobType.Normal) job.RequestedVideoQuality = null;
        job.EffectiveVideoQuality = null;
        job.VideoQualityMode = null;
        job.WorkOutputPath = null;
        job.OutputSizeBytes = null;
        job.VerificationPassed = null;
        job.SourceSha256 = null;
        job.VerifiedSourceSha256 = null;
        job.VerifiedOutputSha256 = null;
        job.VerificationReportJson = null;
        job.VerifiedAt = null;
        job.AcceptedBelowTargetAt = null;
        // Measured again for each attempt: the file at the path may not be the one measured before.
        job.DetectedSilenceTrim = null;
        job.FinishedAt = null;
    }

    // Keep a durable per-file failure tally so a file that keeps failing is excluded automatically
    // (and shown on the Excluded tab) rather than offered forever. Deterministic size/VMAF outcomes
    // can exclude immediately; a successful encode clears the streak. Excluding here never touches
    // the original — it only stops the file being re-offered.
    // Internal so the pure DB effect can be unit tested without standing up the whole dispatcher.
    internal static async Task ApplyFailureTrackingAsync(
        OptimisarrDbContext db,
        Job job,
        JobStatus status,
        ImmediateAutoExclusionReason immediateAutoExclusion = ImmediateAutoExclusionReason.None)
    {
        // Interactive comparison work is disposable evidence, not an optimisation attempt. A bad
        // preview/calibration clip must never count against, exclude, or clear the source file.
        if (job.Type != JobType.Normal)
        {
            return;
        }

        var media = await db.MediaFiles.FirstOrDefaultAsync(f => f.Id == job.MediaFileId);
        if (media is null)
        {
            return;
        }

        if (status == JobStatus.Failed)
        {
            media.FailureCount += 1;
            media.UpdatedAt = DateTimeOffset.UtcNow;

            if ((immediateAutoExclusion != ImmediateAutoExclusionReason.None
                    || AutoExclusionPolicy.ShouldExclude(media.FailureCount, AutoExcludeFailureThreshold))
                && !await db.Exclusions.AnyAsync(e => e.Path == media.Path))
            {
                db.Exclusions.Add(new Exclusion
                {
                    Path = media.Path,
                    LibraryId = media.LibraryId,
                    RelativePath = media.RelativePath,
                    Reason = immediateAutoExclusion switch
                    {
                        ImmediateAutoExclusionReason.SizeSaving =>
                            "Auto-excluded after the output failed a configured size gate",
                        ImmediateAutoExclusionReason.VmafAfterHigherQualityRetry =>
                            "Auto-excluded after VMAF failed the higher-quality retry",
                        ImmediateAutoExclusionReason.VmafAtMaximumQuality =>
                            "Auto-excluded after VMAF failed at the maximum encoder quality",
                        _ => $"Auto-excluded after {media.FailureCount} failed attempts"
                    },
                    Source = ExclusionSource.RepeatedFailures
                });
            }
        }
        else if (status is JobStatus.Completed or JobStatus.ReadyToReplace && media.FailureCount != 0)
        {
            // The encode produced a verified output, so the failure streak is over.
            media.FailureCount = 0;
            media.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    // A clean ffmpeg exit only means the transcode ran; it does not mean the output
    // is sound. Verification is the gate to ReadyToReplace: a full-decode health
    // check plus duration/stream/size comparison against the original. A failed
    // report leaves the job Failed with the output retained for inspection — the
    // original is never touched either way.
    private enum VerificationDisposition
    {
        /// <summary>The job reached a terminal state, a queued retry, or replacement.</summary>
        Finished,

        /// <summary>
        /// The hardware-decoded output failed the way a corrupt decode fails. The report is saved;
        /// the caller owns the software re-encode because only it holds the fallback command.
        /// </summary>
        RetryWithSoftwareDecode
    }

    internal static VmafAcceleration SelectServerVerificationAcceleration(
        string? videoEncoder,
        bool usedHardwareDecode,
        bool encodedRemotely) =>
        encodedRemotely
            ? VmafAcceleration.None
            : VmafAccelerationSelector.Select(videoEncoder, usedHardwareDecode);

    private async Task<VerificationDisposition> VerifyAndFinishAsync(
        int jobId,
        int executionAttempt,
        string outputPath,
        JobWork work,
        CancellationToken cancellationToken,
        bool softwareDecodeRetryAvailable = false,
        RemoteQuality? remoteQuality = null,
        RemoteVerificationEvidence? remoteEvidence = null,
        bool encodedRemotely = false)
    {
        await WithJobAsync(jobId, job =>
        {
            job.Status = JobStatus.Verifying;
            // The transcode left progress at ~100%; reset it so the verification (VMAF) pass
            // reports its own 0..100% rather than appearing already finished.
            job.Progress = 0;
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);
        await NotifyAsync();

        await using var sourceGuard = work.IsDisposable && work.WorkerSample is null ? null : FileContentIdentity.OpenAttemptGuard(work.Original.Path, "The source is unavailable for verification.");
        await using var outputGuard = work.IsDisposable && work.WorkerSample is null ? null : FileContentIdentity.OpenAttemptGuard(outputPath, "The candidate is unavailable for verification.");
        string? verifiedSource = null;
        string? verifiedOutput = null;
        if (!work.IsDisposable || work.WorkerSample is not null)
        {
            await using var identityScope = scopeFactory.CreateAsyncScope();
            var identityDb = identityScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var expected = await identityDb.Jobs.AsNoTracking().Where(job => job.Id == jobId && job.ExecutionAttempt == executionAttempt)
                .Select(job => job.SourceSha256).SingleOrDefaultAsync(cancellationToken);
            await FileContentIdentity.RequireMatchAsync(work.Original.Path, expected,
                "The source changed since this attempt began, or its identity is missing.", cancellationToken);
            verifiedSource = expected;
            verifiedOutput = await FileContentIdentity.HashAttemptAsync(outputPath, "The candidate is unavailable for verification.", cancellationToken);
        }

        var settings = await GetQueueSettingsAsync(cancellationToken);
        var policy = work.VerificationPolicy;
        if (work.IsDisposable) policy = InteractiveVerificationPolicy(policy, work.IsCalibration, work.Spec.Kind);
        var clip = BuildVerificationClip(
            work.IsDisposable,
            work.IsCalibration,
            work.Spec.Kind,
            work.Spec.ClipSeconds,
            work.Spec.ClipStartSeconds,
            outputPath);
        await using var referenceScratch = clip is not null && VerificationClipLifecycle.DeleteReferenceAfterVerification(clip)
            ? await OwnedScratchWorkspace.CreateAsync(scopeFactory, claims, _workRoot, jobId, executionAttempt,
                Path.GetDirectoryName(outputPath)!, "verification-reference", logger, cancellationToken, IsWorkDirectoryReserved)
            : null;
        if (referenceScratch is not null) clip = clip! with
            { ReferencePath = Path.Combine(referenceScratch.Root, Path.GetFileName(clip!.ReferencePath)) };
        // The VMAF pass is the long part of verification; surface its live progress on the same
        // job.Progress + SignalR channel the transcode uses. The reader already throttles to ~1%
        // steps, and both helpers serialise (job lock / hub), so fire-and-forget is safe here.
        var qualityProgress = new Progress<double>(fraction =>
        {
            _ = UpdateProgressAsync(jobId, fraction);
            _ = BroadcastProgressAsync(jobId, fraction, null, null, null);
        });
        // Mark verification as active work so the metrics broadcaster keeps sampling CPU load
        // (the VMAF pass runs its own ffmpeg outside the encode registry).
        VerificationOutcome outcome;
        using (remoteEvidence is null ? encodes.TrackVerification() : null)
        {
            var vmafAcceleration = SelectServerVerificationAcceleration(
                work.VideoEncoder,
                work.UsedHardwareDecode,
                encodedRemotely);
            outcome = await verification.VerifyAsync(
                work.Original,
                outputPath,
                policy,
                cancellationToken,
                clip,
                qualityProgress,
                vmafAcceleration,
                remoteQuality,
                remoteEvidence,
                referenceScratch is null ? null : new VerificationScratchCallbacks(referenceScratch.Capture, referenceScratch.TryDeleteAsync));
        }
        if (!work.IsDisposable || work.WorkerSample is not null)
        {
            await FileContentIdentity.RequireMatchAsync(work.Original.Path, verifiedSource,
                "The source changed or became unavailable during verification.", cancellationToken);
            await FileContentIdentity.RequireMatchAsync(outputPath, verifiedOutput,
                "The candidate changed or became unavailable during verification.", cancellationToken);
        }

        outcome = outcome with
        {
            Report = outcome.Report with
            {
                PerceptualSearch = work.PerceptualSearch,
                SoundtrackSearch = work.SoundtrackSearch,
                Context = new VerificationContext(
                    work.VideoEncoder,
                    work.VideoQuality?.Requested,
                    work.VideoQuality?.Effective,
                    work.VideoQuality?.Mode,
                    work.VideoQuality?.RetryCount ?? work.PerceptualRetryCount,
                    outcome.VmafSampling,
                    policy.MinimumVmafHarmonicMean,
                    policy.MinimumVmafMin,
                    policy.MinimumVmafCatastrophicMin,
                    work.SoftwareDecodeRetryReason,
                    remoteEvidence is null ? "Server" : "Worker")
            }
        };
        var reportJson = JsonSerializer.Serialize(outcome.Report, ReportJsonOptions);

        await WithJobAsync(jobId, job =>
        {
            RecordVerdict(job, outcome, reportJson, verifiedSource, verifiedOutput, DateTimeOffset.UtcNow);
            job.CalibrationReferenceStartSeconds = work.IsCalibration
                ? work.WorkerSample?.PresentationOffset ?? outcome.ReferenceStartSeconds
                : null;
        }, CancellationToken.None);

        if (!outcome.Report.Passed)
        {
            if (!work.IsDisposable && work.PerceptualSearch is { Result.Decision.FellBack: false } search
                && (work.Spec.Kind == MediaKind.Image && work.AdaptiveImageQuality || work.Spec.Kind == MediaKind.Audio && work.AdaptiveAudioQuality))
            {
                var baseline = search.Result.Probes.First().Value;
                var plan = work.Spec.Kind == MediaKind.Image ? PerceptualQualityPlan.Image(search.Encoder, baseline)
                    : PerceptualQualityPlan.Audio(search.Encoder, baseline);
                var value = work.Spec.Kind == MediaKind.Image ? work.Spec.ImageQuality : work.Spec.AudioBitrateKbps;
                if (value is { } current && PerceptualQualityRetryPolicy.Next(work.Spec.Kind, plan, current,
                    work.PerceptualRetryCount, outcome.Report, policy) is { } next)
                {
                    await QueuePerceptualRetryAsync(jobId, executionAttempt, outputPath, search with { RetryValue = next });
                    return VerificationDisposition.Finished;
                }
            }
            var sourceFailure = HardwareDecodeFallback.SourceFailureBlockingRetry(outcome.Report);
            if (sourceFailure is not null)
            {
                logger.LogWarning(
                    "Job {JobId}: retry suppressed because unchanged source check {FailedGate} failed",
                    jobId, sourceFailure);
            }
            // Asked before the higher-quality retry: a corrupt decode fails at every quality, so
            // re-encoding it at a higher one would only spend a second encode on the same rubbish.
            if (softwareDecodeRetryAvailable
                && !work.IsDisposable
                && HardwareDecodeFallback.ShouldRetryAfterVerification(
                    outcome.Report,
                    policy.MinimumVmafCatastrophicMin))
            {
                logger.LogWarning(
                    "Job {JobId}: the hardware-decoded output failed verification with the signature of "
                    + "decoder corruption ({Failures}); re-encoding with software decode",
                    jobId,
                    string.Join("; ", outcome.Report.Checks
                        .Where(check => check.Outcome == CheckOutcome.Failed)
                        .Select(check => check.Name)));
                return VerificationDisposition.RetryWithSoftwareDecode;
            }

            if (sourceFailure is null && !work.IsDisposable && VmafRetryPolicy.ShouldRetry(
                    outcome.Report,
                    work.VideoQuality?.RetryCount ?? 0,
                    work.VideoQuality?.Effective))
            {
                await QueueHigherQualityRetryAsync(jobId, executionAttempt, outputPath);
                return VerificationDisposition.Finished;
            }

            var failed = outcome.Report.Checks
                .Where(check => check.Outcome == CheckOutcome.Failed)
                .ToList();
            var summary = "Verification failed: " + string.Join("; ", failed.Select(check => check.Name));
            if (sourceFailure is not null)
            {
                summary += $". Retry skipped: {sourceFailure} failed on the unchanged source.";
            }
            logger.LogWarning(
                "Job {JobId} verification failed: {Failures}",
                jobId,
                string.Join("; ", failed.Select(check => $"{check.Name}: {check.Detail}")));
            await CompleteAsync(
                jobId,
                JobStatus.Failed,
                error: summary,
                immediateAutoExclusion: AutoExclusionPolicy.ImmediateReason(
                    outcome.Report,
                    work.VideoQuality?.RetryCount ?? 0,
                    work.VideoQuality?.Effective));
            await NotifyJobFailedAsync(jobId, summary);
            return VerificationDisposition.Finished;
        }

        if (work.IsDisposable)
        {
            await CompleteAsync(jobId, JobStatus.Completed, progress: 1.0);
            return VerificationDisposition.Finished;
        }

        await FinishSuccessfulJobAsync(jobId, outputPath, work, settings.DryRunMode);
        return VerificationDisposition.Finished;
    }

    // Internal so a test can prove a failed verdict keeps the file identity Accept anyway depends on.
    internal static void RecordVerdict(
        Job job, VerificationOutcome outcome, string reportJson, string? verifiedSource, string? verifiedOutput, DateTimeOffset nowUtc)
    {
        job.SourceSizeBytes = outcome.SourceSizeBytes;
        job.OutputSizeBytes = outcome.OutputSizeBytes;
        job.VerificationReportJson = reportJson;
        job.VerificationPassed = outcome.Report.Passed;
        // Kept whatever the verdict: a person may accept a file that missed only its picture
        // target, and replacing it needs proof these are still the bytes that were judged.
        job.VerifiedSourceSha256 = verifiedSource;
        job.VerifiedOutputSha256 = verifiedOutput;
        job.VerifiedAt = nowUtc;
        job.UpdatedAt = nowUtc;
    }

    /// <summary>
    /// Measures a music file's silence and remembers the decision on the job for the rest of this
    /// attempt; a new attempt measures again, because the file at the path may have changed. Every
    /// doubt resolves to no trim (see <see cref="SilenceTrimPlanner.Decide"/>), and only a file that
    /// was measured and has nothing to trim is recorded as such (see <see cref="SilenceTrimRecord"/>).
    /// </summary>
    private async Task<SilenceTrimDecision> PlanSilenceTrimAsync(
        AsyncServiceScope scope, Job job, MediaFile media, Optimisarr.Core.Rules.RuleSettings rules,
        MediaProbeResult? freshProbe, CancellationToken cancellationToken)
    {
        if (job.DetectedSilenceTrim is { } decided) return SilenceTrimRecord.Read(decided);

        var probe = freshProbe ?? await scope.ServiceProvider.GetRequiredService<MediaProbeService>().ProbeAsync(media.Path, cancellationToken);
        var source = new SilenceTrimSource(
            probe.Success,
            probe.DurationSeconds,
            probe.AudioTrackCount,
            probe.MaxAudioSampleRate,
            StartIsTimed: probe.SubtitleTrackCount > 0
                || SilenceTrimPlanner.HasStartTimedTags(probe.FormatTags)
                // Audiobooks carry chapters, and a sidecar .lrc times its lines from the start.
                || Path.GetExtension(media.Path).Equals(".m4b", StringComparison.OrdinalIgnoreCase)
                || File.Exists(Path.ChangeExtension(media.Path, ".lrc")));
        var measurement = source is { Probed: true, AudioStreamCount: 1 }
            ? await scope.ServiceProvider.GetRequiredService<SilenceDetectService>().DetectAsync(
                media.Path, rules.AudioSilenceThresholdDb, rules.AudioSilenceMinimumSeconds, cancellationToken)
            : null;
        var decision = SilenceTrimPlanner.Decide(source, measurement, rules.AudioSilenceThresholdDb);

        var stored = SilenceTrimRecord.For(decision, rules.AudioSilenceThresholdDb, rules.AudioSilenceMinimumSeconds);
        await WithJobAsync(job.Id, tracked => tracked.DetectedSilenceTrim = stored, cancellationToken);
        logger.LogInformation("Job {JobId}: {Decision}", job.Id, decision.Reason);
        return decision;
    }

    internal static VerificationClip? BuildVerificationClip(
        bool isDisposable,
        bool isCalibration,
        MediaKind kind,
        int? clipSeconds,
        int? clipStartSeconds,
        string outputPath) =>
        isDisposable && clipSeconds is { } seconds
            ? new VerificationClip(
                seconds,
                clipStartSeconds,
                Path.Combine(
                    Path.GetDirectoryName(outputPath)!,
                    kind == MediaKind.Audio
                        ? ".optimisarr-comparison-reference.flac"
                        : ".optimisarr-comparison-reference.mkv"),
                RetainReference: isCalibration,
                // Candidate files still encode the complete preset. Only the unchanged original
                // reference is video-only, which gives verification an exact picture window and
                // enables the frame-alignment probe for long-GOP sources.
                VideoOnly: isCalibration && kind == MediaKind.Video)
            : null;

    private static bool StoppedOnQsvTimestamps(string? encoder, FfmpegRun run) =>
        run.ExitCode != 0 && !run.SizeGateFailed && IntelQsvTimestampFallback.Applies(encoder, run.Log ?? run.Error);

    private async Task QueueWithoutIntelQsvAsync(
        int jobId, int executionAttempt, string outputPath, string? processLog, string? error)
    {
        if (!await RetryAfterCleanupAsync(jobId, executionAttempt, outputPath, job =>
            JobAttemptHistory.RequeueWithoutIntelQsv(job, workerName: null, processLog, DateTimeOffset.UtcNow),
            CancellationToken.None,
            rejectedError: FfmpegErrorInterpreter.Explain(error) ?? error)) return;
        await NotifyAsync();
        Wake();
    }

    internal async Task QueueHigherQualityRetryAsync(int jobId, int executionAttempt, string outputPath)
    {
        if (!await RetryAfterCleanupAsync(jobId, executionAttempt, outputPath, job =>
        {
            JobAttemptHistory.Archive(job, "HigherQualityRetry", DateTimeOffset.UtcNow);
            job.Status = JobStatus.Queued;
            job.QualityRetryCount += 1;
            job.Progress = 0;
            job.ErrorMessage = null;
            job.FailureCategory = null;
            job.ProcessLog = null;
            job.WorkOutputPath = null;
            job.OutputSizeBytes = null;
            job.VerificationPassed = null;
            job.SourceSha256 = null;
            job.VerifiedSourceSha256 = null;
            job.VerifiedOutputSha256 = null;
            job.VerificationReportJson = null;
            job.VerifiedAt = null;
            job.FinishedAt = null;
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, CancellationToken.None)) return;
        logger.LogInformation(
            "Job {JobId}: VMAF was the only failed gate; queued one deterministic higher-quality retry.",
            jobId);
        await NotifyAsync();
        Wake();
    }

    // On success the original is never touched. If the library collects outputs in a
    // target folder, move our work output there and mark the job Completed; otherwise
    // leave it in the work directory as ReadyToReplace (safe replacement is a later phase).
    private async Task FinishSuccessfulJobAsync(int jobId, string outputPath, JobWork work, bool dryRunMode)
    {
        var requiresReview = work.SuperResolution is not null;
        if (!requiresReview && (work.MoveOnComplete || work.AutoReplace))
        {
            // A recovered completion may carry an older plan; the persisted attempt flag is
            // authoritative even if the global feature switch has since been turned off.
            await using var scope = scopeFactory.CreateAsyncScope();
            requiresReview = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().Jobs
                .AsNoTracking().Where(job => job.Id == jobId).Select(job => job.SuperResolutionApplied)
                .FirstOrDefaultAsync(CancellationToken.None);
        }
        if (!requiresReview && work is { MoveOnComplete: true, TargetFolder: { } targetFolder })
        {
            // Resolve against this file's own work root so the per-media-file id segment is not
            // mirrored into the target folder — the destination keeps the library's structure.
            var mediaWorkRoot = WorkOutputRoot.ForMediaFile(_workRoot, work.MediaFileId);
            var saved = await SaveElsewhere().SaveAsync(mediaWorkRoot, outputPath, targetFolder, work.MoveOverwrite);
            if (saved.Error is { } error)
            {
                // Failing here keeps the just-produced output in the work dir for inspection.
                await CompleteAsync(jobId, JobStatus.Failed, progress: 1.0, error: error);
                await NotifyJobFailedAsync(jobId, error);
                return;
            }

            var destination = saved.Destination!;
            // The output left the work dir; clean up its now-empty per-media scratch tree.
            WorkPaths.PruneEmptyAncestors(_workRoot, outputPath, IsWorkDirectoryReserved);

            await WithJobAsync(jobId, job =>
            {
                job.Status = JobStatus.Completed;
                job.Progress = 1.0;
                job.WorkOutputPath = destination;
                job.FinishedAt = DateTimeOffset.UtcNow;
                job.UpdatedAt = DateTimeOffset.UtcNow;
            }, CancellationToken.None);
            return;
        }

        var willAutoReplace = !requiresReview && work.AutoReplace && !dryRunMode;
        if (willAutoReplace)
        {
            _autoReplacing[jobId] = 0;
        }

        try
        {
            await CompleteAsync(jobId, JobStatus.ReadyToReplace, progress: 1.0);

            // Hands-off replacement, when the library opts in and dry-run mode is off. The output
            // already passed every verification gate; ReplaceAsync still quarantines the original
            // first and records a rollback, so the safety model holds. A failure (e.g. an unwritable
            // folder) leaves the job ReadyToReplace for a manual retry rather than touching the original.
            if (willAutoReplace)
            {
                var guarded = await pauseManager.TryRunSerialAutomaticActionAsync(async () =>
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var replacement = scope.ServiceProvider.GetRequiredService<ReplacementService>();
                    return await replacement.ReplaceAutomaticallyAsync(jobId, CancellationToken.None);
                }, CancellationToken.None);
                if (!guarded.Started)
                {
                    return;
                }

                var result = guarded.Value!;
                if (result.Kind == ReplacementResultKind.Success)
                {
                    logger.LogInformation("Job {JobId}: auto-replaced the original (library auto-replace).", jobId);
                }
                else if (result.Kind == ReplacementResultKind.AlreadyCompleted)
                {
                    // Already replaced concurrently; nothing left to do or record in the job log.
                }
                else if (result.Permanent)
                {
                    // This replacement can never succeed (see ReplacementActionResult.Permanent), so fail
                    // the job now rather than leaving it ReadyToReplace for the reconcile sweep to retry.
                    if (!result.FailureAlreadyRecorded)
                        await CompleteAsync(jobId, JobStatus.Failed, error: result.Message);
                    logger.LogWarning(
                        "Job {JobId}: auto-replace cannot complete ({Kind}): {Message}. Marked Failed (will not retry).",
                        jobId, result.Kind, result.Message);
                }
                else
                {
                    logger.LogWarning(
                        "Job {JobId}: auto-replace did not complete ({Kind}): {Message}. Left ReadyToReplace for manual replace.",
                        jobId, result.Kind, result.Message);
                }
                await NotifyAsync();
            }
        }
        finally
        {
            if (willAutoReplace)
            {
                _autoReplacing.TryRemove(jobId, out _);
            }
        }
    }

    private SaveElsewhere SaveElsewhere() => new(scopeFactory, environment);

    // RunFfmpegAsync has reaped its process before cancellation reaches this handler.
    internal Task HandleCancelledAsync(int jobId, int executionAttempt) =>
        CompleteAsync(jobId, JobStatus.Cancelled, executionAttempt: executionAttempt, discardStoppedOutput: true);

    private async Task<bool> RetryAfterCleanupAsync(int jobId, int executionAttempt, string outputPath,
        Action<Job> prepareRetry, CancellationToken token,
        string? rejectedError = null)
    {
        await _dbLock.WaitAsync(token);
        RuntimeCleanupResult result;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            await using var write = await db.BeginWriteAsync(token);
            result = await RuntimeOutputCleanup.TryRetryAsync(db, claims, jobId, executionAttempt,
                outputPath, _workRoot, IsWorkDirectoryReserved, prepareRetry, token, rejectedError,
                _running.ContainsKey);
            await write.CommitAsync(token);
        }
        finally { _dbLock.Release(); }
        if (result != RuntimeCleanupResult.Discarded)
        {
            logger.LogWarning("Job {JobId} attempt {Attempt}: automatic retry cleanup {Result}; no new encode started",
                jobId, executionAttempt, result);
            await NotifyAsync();
        }
        return result == RuntimeCleanupResult.Discarded;
    }

    private async Task WithJobAsync(int jobId, Action<Job> mutate, CancellationToken cancellationToken)
    {
        await _dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null)
            {
                return;
            }

            mutate(job);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _dbLock.Release();
        }
    }

    public async Task<QueueDispatchStatus> GetDispatchStatusAsync(CancellationToken cancellationToken)
    {
        var settings = await GetQueueSettingsAsync(cancellationToken);
        var limits = settings.EffectiveWorkloadSlots(Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        var running = RunningSlots();
        var activity = await activityMonitor.GetActivityAsync(cancellationToken);
        var decision = EvaluateDispatchPolicy(settings, activity);
        var freeDiskBytes = WorkPaths.TryGetAvailableFreeSpace(_workRoot);

        // When dispatch is otherwise ready but nothing runs, explain whether the backlog is just
        // waiting for closed per-library windows (the common "why isn't it running?" surprise).
        var waitingReason = decision.CanStart && _running.Count == 0
            ? await DescribeWindowWaitAsync(cancellationToken)
            : null;

        var lanes = await GetWorkloadLanesAsync(settings, limits, running, decision,
            waitingReason, cancellationToken);

        var pause = pauseManager.Snapshot;
        return new QueueDispatchStatus(
            decision.CanStart,
            decision.BlockedReason,
            pause.IsPaused,
            pause.Mode,
            pause.RunningEncodesSuspended,
            pause.SuspendedEncodeCount,
            pause.FailedEncodeCount,
            _running.Count,
            settings.MaxConcurrentJobs,
            settings.MinFreeDiskBytes,
            settings.CpuThreadLimit,
            settings.EncoderMode,
            encodes.AnyHardware,
            freeDiskBytes,
            _workRoot,
            waitingReason,
            lanes,
            ActivityPauseEvaluator.HoldsExplainingThePause(activity, pause.IsPaused).Select(PlaybackHoldDto.From).ToList());
    }

    private async Task<IReadOnlyList<WorkloadLaneStatus>> GetWorkloadLanesAsync(
        QueueSettings settings, WorkloadSlots limits, WorkloadSlots running,
        DispatchDecision decision, string? waitingReason, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var queued = await db.Jobs.AsNoTracking()
            .Where(job => job.Status == JobStatus.Queued)
            .Select(job => new { job.Id, job.LibraryId, job.Type, job.EnqueuedAt,
                Kind = job.MediaFile != null ? job.MediaFile.MediaKind : MediaKind.Unknown,
                FieldOrder = job.MediaFile != null ? job.MediaFile.FieldOrder : null })
            .ToListAsync(cancellationToken);
        var delivered = await DeliveredWorkloadsAsync(db, cancellationToken);
        var superResolution = await scope.ServiceProvider.GetRequiredService<SettingsStore>()
            .GetSuperResolutionOptionsAsync(cancellationToken);
        var libraries = await db.Libraries.AsNoTracking()
            .Select(library => new { library.Id, library.WorkPlacement, library.SuperResolutionEnabled, library.SuperResolutionEngine,
                library.SuperResolutionModel, library.SuperResolutionScale, library.DeinterlaceVideo,
                library.NoiseReduction, library.AudioTargetCodec, library.AutoEnqueueEnabled, library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd })
            .ToDictionaryAsync(library => library.Id, library => library, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var availability = await WorkerAvailability.ResolveAsync(db, settings.RemoteWorkersEnabled,
            scope.ServiceProvider.GetRequiredService<RemoteWorkersFeature>(), now, cancellationToken);
        var remoteWorkersOn = availability.RemoteWorkersOn;
        var scheduled = queued.Select(job => new QueuedJob(job.Id, job.LibraryId, 0,
            job.EnqueuedAt, IgnoreLibraryWindow: job.Type != JobType.Normal,
            Placement: job.LibraryId is { } id
                && libraries.TryGetValue(id, out var library)
                    ? EffectivePlacement(library.WorkPlacement, VideoFieldOrder.Deinterlaces(library.DeinterlaceVideo, job.FieldOrder)
                        || NoiseReductionFilter.KeepsOnServer(library.NoiseReduction, job.Kind)
                        || AudioTarget.KeepsOnServer(library.AudioTargetCodec, job.Kind))
                    : WorkPlacement.Anywhere,
            Kind: job.Kind,
            WorkerRequired: job.Type != JobType.Normal && job.LibraryId is { } requiredId
                && libraries.TryGetValue(requiredId, out var requiredLibrary)
                && requiredLibrary.WorkPlacement == WorkPlacement.WorkerOnly
                && !VideoFieldOrder.Deinterlaces(requiredLibrary.DeinterlaceVideo, job.FieldOrder)
                && !NoiseReductionFilter.KeepsOnServer(requiredLibrary.NoiseReduction, job.Kind)
                && !AudioTarget.KeepsOnServer(requiredLibrary.AudioTargetCodec, job.Kind),
            SuperResolution: job.LibraryId is { } upscalingId && libraries.TryGetValue(upscalingId, out var upscaling)
                ? SuperResolutionNeed(superResolution, upscaling.SuperResolutionEnabled, upscaling.SuperResolutionEngine,
                    upscaling.SuperResolutionModel, upscaling.SuperResolutionScale, job.Kind, replaceBound: job.Type == JobType.Normal)
                : null)).ToList();
        var autoWindows = libraries.Values.Where(library => library.AutoEnqueueEnabled)
            .ToDictionary(library => library.Id,
                library => (library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd));
        var withinWindow = JobScheduler.WithinLibraryWindows(scheduled, autoWindows,
            TimeOnly.FromDateTime(DateTime.Now));
        // Use the same first-runnable clock and placement policy as dispatch. Counting every
        // PreferWorker job as local made the lane cards claim there was local work ready while the
        // scheduler was correctly reserving it for a sidecar.
        var local = SelectLocallyRunnable(withinWindow, _firstRunnableAt,
            remoteWorkersOn, job => availability.CouldTake(job.SuperResolution), now);
        var localIds = local.Select(job => job.Id).ToHashSet();
        var workerWaiting = withinWindow.Count(job => !localIds.Contains(job.Id));
        var videoWaiting = local.Count(job => JobScheduler.LaneFor(job.Kind) == WorkloadLane.Video)
            + delivered.Count(job => job.Lane == WorkloadLane.Video);
        var nonVideoWaiting = local.Count(job => JobScheduler.LaneFor(job.Kind) == WorkloadLane.NonVideo);
        var evidenceWaiting = delivered.Count(job => job.Lane == WorkloadLane.Evidence);
        var workers = remoteWorkersOn
            ? await db.Workers.AsNoTracking()
                .Where(worker => worker.RevokedAt == null && worker.DrainRequestedAt == null)
                .Select(worker => new { worker.MaxConcurrency, worker.LastSeenAt })
                .ToListAsync(cancellationToken)
            : [];
        var remoteCapacity = workers.Where(worker => WorkerLiveness.IsOnline(worker.LastSeenAt, now))
            .Sum(worker => Math.Max(0, worker.MaxConcurrency));
        var remoteActive = remoteWorkersOn
            ? await db.Jobs.AsNoTracking().CountAsync(job => job.Status == JobStatus.Leased, cancellationToken)
            : 0;
        var finalisation = scope.ServiceProvider.GetRequiredService<ReplacementCoordinator>();
        string? Reason(int waiting, int active, int capacity, string label) =>
            waiting == 0 ? null : !decision.CanStart ? decision.BlockedReason
            : capacity == 0 ? $"No extra {label} slots are configured. These jobs can use a free video slot."
            : active >= capacity ? $"All {label} slots are busy."
            : waitingReason ?? "Eligible jobs are being considered for the next dispatch.";
        return
        [
            new("Video", running.Video, limits.Video, videoWaiting,
                Reason(videoWaiting, running.Video, limits.Video, "video")),
            new("NonVideo", running.NonVideo, limits.NonVideo, nonVideoWaiting,
                Reason(nonVideoWaiting, running.NonVideo, limits.NonVideo, "non-video")),
            new("Evidence", running.Evidence, limits.Evidence, evidenceWaiting,
                Reason(evidenceWaiting, running.Evidence, limits.Evidence, "evidence validation")),
            new("Finalization", finalisation.Active, ReplacementCoordinator.Capacity, finalisation.Waiting,
                finalisation.Waiting > 0 ? "Both finalisation slots are busy; this source is waiting for a safe replacement turn." : null),
            new("Workers", remoteActive, remoteCapacity, workerWaiting,
                workerWaiting == 0 ? null : waitingReason ?? (remoteCapacity == 0 ? "No accepting worker is online."
                    : remoteActive >= remoteCapacity ? "All worker slots are busy."
                    : "Waiting for an eligible worker to claim these jobs."))
        ];
    }

    private async Task<string?> DescribeWindowWaitAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        var queuedByLibrary = await db.Jobs
            .AsNoTracking()
            .Where(job => job.Type == JobType.Normal && job.Status == JobStatus.Queued)
            .GroupBy(job => job.LibraryId)
            .Select(group => new { LibraryId = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        if (queuedByLibrary.Count == 0)
        {
            return null;
        }

        var libraries = (await db.Libraries
            .AsNoTracking()
            .Select(library => new
            {
                library.Id,
                library.Name,
                library.AutoEnqueueEnabled,
                library.AutoEnqueueWindowStart,
                library.AutoEnqueueWindowEnd,
            })
            .ToListAsync(cancellationToken))
            .ToDictionary(library => library.Id);

        var queues = queuedByLibrary.Select(entry =>
        {
            var library = entry.LibraryId is { } id && libraries.TryGetValue(id, out var match) ? match : null;
            var windowed = library is { AutoEnqueueEnabled: true };
            return new QueueWaitReason.LibraryQueue(
                library?.Name ?? "Unassigned",
                entry.Count,
                windowed ? library!.AutoEnqueueWindowStart : null,
                windowed ? library!.AutoEnqueueWindowEnd : null);
        }).ToList();

        return QueueWaitReason.Describe(queues, TimeOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>
    /// Clears the pending queue to reset state (e.g. after a rules change): cancels anything in
    /// flight, then removes all Queued and ReadyToReplace jobs and discards their /work outputs.
    /// No original is ever touched — ReadyToReplace jobs hold only a verified, not-yet-applied
    /// output (no replacement, no rollback), so discarding them loses recomputable work, never
    /// data. Returns the number of jobs removed.
    /// </summary>
    public async Task<int> ClearPendingQueueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();

        // This is a normal-queue operation. Keep interactive preview/calibration work owned by its
        // panel; otherwise a queue cleanup would silently strand a hidden comparison session.
        var runningJobIds = await db.Jobs
            .Where(job => job.Type == JobType.Normal
                && (job.Status == JobStatus.Probing
                    || job.Status == JobStatus.Transcoding
                    || job.Status == JobStatus.Verifying))
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);
        foreach (var jobId in runningJobIds)
        {
            RequestCancel(jobId);
        }

        // Snapshot IDs only, then refresh each bounded batch while holding the writer. A large
        // queue must not keep other control-plane writes waiting for the entire cleanup.
        var statuses = new[] { JobStatus.Queued, JobStatus.AwaitingVerification,
            JobStatus.AwaitingSizeReview, JobStatus.ReadyToReplace };
        var ids = await db.Jobs.AsNoTracking().Where(job => job.Type == JobType.Normal
            && statuses.Contains(job.Status)).Select(job => job.Id).ToListAsync(cancellationToken);
        var cleared = 0;
        foreach (var batch in ids.Chunk(64))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var pending = await db.Jobs.Where(job => batch.Contains(job.Id)
                && job.Type == JobType.Normal && statuses.Contains(job.Status)
                && !db.Replacements.Any(r => r.JobId == job.Id && JobClearing.LiveReplacementStatuses.Contains(r.Status)))
                .ToListAsync(cancellationToken);
            var clearable = new List<Job>();
            foreach (var job in pending)
            {
                if (await TryDiscardWorkOutputAsync(db, job, cancellationToken)) clearable.Add(job);
            }
            db.Jobs.RemoveRange(clearable);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            cleared += clearable.Count;
        }
        await NotifyAsync();
        return cleared;
    }

    /// <summary>
    /// Manually pauses the queue: no new dispatch or automatic replacement starts, and supported
    /// platforms suspend running transcodes without losing progress. Verification already underway
    /// is allowed to finish and is disclosed in the returned status.
    /// </summary>
    public async Task PauseQueueAsync(CancellationToken cancellationToken)
    {
        await pauseManager.PauseAsync(cancellationToken);
        logger.LogInformation("Queue paused by the operator: {Reason}", pauseManager.Snapshot.BlockedReason);
        await NotifyAsync();
    }

    /// <summary>Resumes suspended encodes and only then reopens durable queue dispatch.</summary>
    public async Task<QueueResumeResult> ResumeQueueAsync(CancellationToken cancellationToken)
    {
        var result = await pauseManager.ResumeAsync(cancellationToken);
        await NotifyAsync();
        if (result.Resumed)
        {
            logger.LogInformation("Queue resumed by the operator.");
            Wake();
        }
        return result;
    }

    private async Task<QueueSettings> GetQueueSettingsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        return await settings.GetQueueSettingsAsync(cancellationToken);
    }

    private DispatchDecision EvaluateDispatchPolicy(
        QueueSettings settings,
        ActivityDecision activity,
        bool ignoreServicesActivity = false) =>
        DispatchPolicyEvaluator.Evaluate(
            settings.MinFreeDiskBytes,
            WorkPaths.TryGetAvailableFreeSpace(_workRoot),
            activity.Active,
            activity.Reason,
            ignoreServicesActivity,
            pauseManager.IsPaused,
            pauseManager.Snapshot.BlockedReason);

    private async Task<EncoderSelection> ResolveVideoEncoderAsync(
        string? targetCodec,
        EncoderMode encoderMode,
        int? sourceBitDepth,
        bool avoidIntelQsv,
        CancellationToken cancellationToken)
    {
        if (targetCodec is null)
        {
            return EncoderSelection.Success("copy");
        }

        var detected = await hardware.DetectAsync(cancellationToken);
        return EncoderSelector.Select(targetCodec, encoderMode, detected.Encoders, sourceBitDepth, avoidIntelQsv);
    }

    // A hardware encoder is named after its API (e.g. hevc_qsv, h264_vaapi, hevc_nvenc, hevc_amf,
    // hevc_videotoolbox); the software libraries (libx265, libx264, libsvtav1) are not. Used to
    // flag GPU-backed work.
    private static bool IsHardwareEncoder(string? encoder) =>
        encoder is not null
        && (encoder.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase)
            || encoder.EndsWith("_vaapi", StringComparison.OrdinalIgnoreCase)
            || encoder.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase)
            || encoder.EndsWith("_amf", StringComparison.OrdinalIgnoreCase)
            || encoder.EndsWith("_videotoolbox", StringComparison.OrdinalIgnoreCase));

    private Task NotifyAsync() => hub.Clients.All.SendAsync("jobsChanged");

    // Best effort: tell configured notification targets a job failed. Resolves the
    // file path in its own scope and never lets a notification error escape.
    private async Task NotifyJobFailedAsync(int jobId, string error)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var path = await db.Jobs
                .Where(job => job.Id == jobId
                    && job.Type == JobType.Normal
                    && job.MediaFile != null)
                .Select(job => job.MediaFile!.Path)
                .FirstOrDefaultAsync();
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
            await notifications.NotifyFailureAsync(path, error, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failure notification for job {JobId} failed", jobId);
        }
    }

    // Live transcode telemetry. Sent as a lightweight payload (not persisted beyond
    // job.Progress) so the UI can move the bar and show speed/ETA without re-fetching.
    private Task BroadcastProgressAsync(
        int jobId,
        double progress,
        double? fps,
        double? speed,
        double? etaSeconds,
        bool finishing = false) =>
        hub.Clients.All.SendAsync("jobProgress", new { jobId, progress, fps, speed, etaSeconds, finishing });

    /// <summary>
    /// Deletes a persisted scratch output before its job row is retried or removed. Paths outside
    /// the owned work root (for example a completed move-to-folder output) are deliberately ignored.
    /// The caller must own the database writer through its fresh job read and final commit.
    /// A false result means the row and diagnostics must be retained for retry.
    /// </summary>
    public Task<bool> TryDiscardWorkOutputAsync(OptimisarrDbContext db, Job job, CancellationToken token) =>
        _running.ContainsKey(job.Id) ? Task.FromResult(false)
            : QueueOutputCleanup.TryDiscardAsync(db, claims, job, _workRoot, IsWorkDirectoryReserved, token,
                isJobRunning: _running.ContainsKey);

    // Held for as long as FFmpeg is writing into the directory. Reference counted, because two
    // concurrent jobs on the same media file legitimately share one.
    private IDisposable ReserveWorkDirectory(string directory)
    {
        var key = NormaliseDirectory(directory);
        _reservedWorkDirectories.AddOrUpdate(key, 1, static (_, count) => count + 1);
        return new WorkDirectoryReservation(_reservedWorkDirectories, key);
    }

    /// <summary>
    /// Which of the jobs eligible to run right now this machine may take itself.
    ///
    /// Separated from the dispatch loop because the bug it fixes is invisible in the policy it
    /// calls: <see cref="WorkPlacementPolicy.MayRunLocally"/> was always correct, and was simply
    /// being handed the wrong instant. Passing the moment a job became runnable, rather than the
    /// moment it was enqueued, is the whole of the fix, and it is only testable if the choice of
    /// instant lives somewhere a test can reach.
    /// </summary>
    /// <summary>
    /// True when no worker can be offered this job yet, because its library chooses a per-title
    /// quality and this job has not been given one. The search runs here, so until it has, the job
    /// belongs to this machine whatever the placement says.
    /// </summary>
    internal static bool AwaitsLocalQualityChoice(QueuedJob job, IReadOnlySet<int> adaptiveLibraryIds) =>
        !job.QualityChosen && job.LibraryId is { } libraryId && adaptiveLibraryIds.Contains(libraryId);

    internal static List<QueuedJob> SelectLocallyRunnable(
        IReadOnlyList<QueuedJob> withinWindow,
        IReadOnlyDictionary<int, DateTimeOffset> firstRunnableAt,
        bool remoteWorkersEnabled,
        Func<QueuedJob, bool> aWorkerCouldTakeIt,
        DateTimeOffset nowUtc) =>
        withinWindow
            .Where(job => !job.WorkerRequired && WorkPlacementPolicy.MayRunLocally(
                job.Placement,
                remoteWorkersEnabled,
                aWorkerCouldTakeIt(job),
                // Never the enqueue time. A job parked outside its library's window was not being
                // offered to anybody, so counting that wait against a worker's head start hands
                // the work straight to this machine the instant the window opens.
                firstRunnableAt.TryGetValue(job.Id, out var runnableSince) ? runnableSince : nowUtc,
                nowUtc))
            .ToList();

    /// <summary>
    /// Forgets jobs that have left the queue, so a long-running server does not accumulate a
    /// timestamp for every job it has ever dispatched.
    /// </summary>
    private void PruneFirstRunnable(IReadOnlyCollection<QueuedJob> queued)
    {
        if (_firstRunnableAt.IsEmpty)
        {
            return;
        }

        var stillQueued = queued.Select(job => job.Id).ToHashSet();
        foreach (var id in _firstRunnableAt.Keys)
        {
            if (!stillQueued.Contains(id))
            {
                _firstRunnableAt.TryRemove(id, out _);
            }
        }
    }

    internal bool IsWorkDirectoryReserved(string directory) =>
        _reservedWorkDirectories.ContainsKey(NormaliseDirectory(directory));

    private static string NormaliseDirectory(string directory)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
        {
            return directory;
        }
    }

    private sealed class WorkDirectoryReservation(
        ConcurrentDictionary<string, int> reservations,
        string key) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            while (reservations.TryGetValue(key, out var count))
            {
                if (count <= 1)
                {
                    if (reservations.TryRemove(new KeyValuePair<string, int>(key, count)))
                    {
                        return;
                    }
                }
                else if (reservations.TryUpdate(key, count - 1, count))
                {
                    return;
                }
            }
        }
    }

    private void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not kill ffmpeg process");
        }
    }

}

/// <summary>The ffmpeg binary used for transcoding (see OPTIMISARR_FFMPEG).</summary>
public sealed record TranscodeOptions(string Ffmpeg, string? ImageFfmpeg = null)
{
    public string EffectiveImageFfmpeg => string.IsNullOrWhiteSpace(ImageFfmpeg) ? Ffmpeg : ImageFfmpeg;
}

public sealed record QueueDispatchStatus(
    bool CanStart,
    string? BlockedReason,
    // True only for the operator's manual pause, so the UI can offer Resume — the automatic
    // gates (playback, low disk) clear themselves and must not.
    bool ManuallyPaused,
    string ManualPauseMode,
    bool RunningEncodesSuspended,
    int SuspendedEncodeCount,
    int PauseFailedEncodeCount,
    int RunningJobs,
    int MaxConcurrentJobs,
    long MinFreeDiskBytes,
    int CpuThreadLimit,
    EncoderMode EncoderMode,
    bool HardwareAccelerated,
    long? FreeDiskBytes,
    string WorkRoot,
    // Set when dispatch is ready but nothing starts because every queued job's library window is
    // shut (e.g. "1605 job(s) waiting for the TV optimise window (00:00–05:00)"). Null otherwise.
    string? WaitingReason,
    IReadOnlyList<WorkloadLaneStatus>? WorkloadLanes = null,
    // What is playing and who is watching while media-server playback holds the queue; empty
    // otherwise. Never logged: the BlockedReason text stays a count.
    IReadOnlyList<PlaybackHoldDto>? PlaybackHolds = null);

public sealed record PlaybackHoldDto(
    string Watcher,
    string Kind,
    string? Title,
    string? Series,
    int? Season,
    int? Episode,
    int? Year,
    string? Artist,
    string? User,
    string? Device,
    bool Paused,
    string? ArtworkUrl = null)
{
    public static PlaybackHoldDto From(PlaybackHold hold) => new(
        hold.Watcher,
        hold.Session.Kind.ToString(),
        hold.Session.Title,
        hold.Session.Series,
        hold.Session.Season,
        hold.Session.Episode,
        hold.Session.Year,
        hold.Session.Artist,
        hold.Session.User,
        hold.Session.Device,
        hold.Session.Paused,
        hold.WatcherId is { } watcherId && hold.Session.Artwork is { } artwork
            ? $"/api/playback/{artwork.ProxyKey(watcherId)}/artwork"
            : null);
}

public sealed record WorkloadLaneStatus(string Lane, int Active, int Capacity, int Waiting, string? Reason);
