using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Scheduling;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

/// <summary>
/// One job handed to one worker, with the deadline by which it must renew or lose it.
/// The encode policy is resolved here rather than by the worker: the control plane owns the rules,
/// and <see cref="Arguments"/> is the exact FFmpeg command this machine would have run for the
/// worker's encoder. Two tokens stand in for paths — <see cref="WorkerProtocol.InputPlaceholder"/>
/// for the worker's copy of the source and <see cref="WorkerProtocol.OutputPlaceholder"/>, carrying
/// <see cref="OutputExtension"/>, for its candidate. No path on this machine is ever sent: the
/// source is fetched by lease, and a worker substitutes only its own scratch paths.
/// </summary>
internal sealed record AssignmentDto(
    Guid LeaseId,
    int JobId,
    /// <summary>What is being encoded, for the worker to show. A job number alone tells an
    /// operator standing at the Mac nothing about which of their files is being worked on.</summary>
    string Title,
    long SourceBytes,
    string? VideoEncoder,
    string Vmaf,
    DateTimeOffset ExpiresUtc,
    int RenewWithinSeconds,
    IReadOnlyList<string> Arguments,
    string OutputExtension,
    QualityRequirementDto Quality,
    /// <summary>
    /// The first candidate of a per-title quality search, when this job needs one. The worker
    /// measures it, reports, and is told what to measure next until it is given a quality to encode
    /// at. Null when the quality is already settled and the encode can start immediately.
    /// </summary>
    AdaptiveSearchStepDto? Search = null,
    RemoteVerificationContract? FullVerification = null,
    long? MaxCandidateBytes = null,
    long? MinCandidateBytes = null,
    Optimisarr.Core.Workers.WorkerMediaInfo? SourceMedia = null,
    MediaKind Kind = MediaKind.Video,
    string? AudioEncoder = null,
    RemotePerceptualSearchStep? PerceptualSearch = null,
    string? ImageEncoder = null,
    long? RequiredScratchBytes = null,
    /// <summary>The engine run and its FFmpeg stages, from protocol 18. Null for every other job.</summary>
    RemoteSuperResolutionAssignment? SuperResolution = null);

internal sealed record SizeBudgetExceededRequest(long ObservedBytes);
internal sealed record SizeBudgetUndershotRequest(long ObservedBytes);

/// <summary>
/// One candidate of the per-title quality search, on the wire.
///
/// <para>Its measurement is the same <see cref="QualityRequirementDto"/> the assignment's own
/// quality gate uses, and that is the point. The planner's
/// <see cref="Optimisarr.Core.Workers.RemoteQualityContract"/> carries only the five facts the
/// server needs to keep on the lease, and sending that shape instead meant a sidecar holding one
/// type for "how to measure quality" met two different shapes: the macOS decoder required the
/// three missing fields and gave up, leaving `search` silently null, so every searched job was
/// encoded at the library's baseline with no probe ever reported. One shape on the wire is what
/// stops that happening again.</para>
/// </summary>
internal sealed record AdaptiveSearchStepDto(
    int Quality,
    IReadOnlyList<IReadOnlyList<string>> SampleCommands,
    QualityRequirementDto Measurement);

/// <summary>
/// Puts a planned search on the wire in the shape a worker already understands.
///
/// <para>The values come from the contract that was stored on the lease, not from the policy: a
/// report is validated against what the lease holds, so telling the worker a different model or a
/// different threshold than the one it will be judged by would be an invitation to measure the
/// wrong thing. Only the two facts the contract does not carry — how far the commands subsample,
/// and whether they score a clip — are read from the policy the commands were built from.</para>
/// </summary>
internal static class AdaptiveSearchWire
{
    public static AdaptiveSearchStepDto? From(AdaptiveSearchStep? step, VerificationPolicy policy) =>
        step is null
            ? null
            : new AdaptiveSearchStepDto(
                step.Quality,
                step.SampleCommands,
                new QualityRequirementDto(
                    // A search exists only where there is a gate to search against, so this is
                    // always true; it is sent because the worker's measurement reads it.
                    Measure: true,
                    step.Measurement.Model,
                    policy.VmafFrameSubsample,
                    policy.ClipVmafEnabled,
                    step.Measurement.MinimumHarmonicMean,
                    step.Measurement.MinimumMinimum,
                    step.Measurement.Commands,
                    step.Measurement.Sampling));
}

/// <summary>
/// What the worker's VMAF evidence will be held to. The thresholds and model are stated so the
/// worker measures against the policy this machine will judge by, and its evidence can be bound to
/// them; a score taken under an easier policy or another model is evidence about something else.
/// </summary>
internal sealed record QualityRequirementDto(
    bool Measure,
    string Model,
    int FrameSubsample,
    bool ClipVmaf,
    double MinimumHarmonicMean,
    double MinimumMinimum,
    /// <summary>
    /// The server's own libvmaf command per measurement window, with <c>{{distorted}}</c>,
    /// <c>{{reference}}</c> and <c>{{log}}</c> standing in for the worker's paths. Empty when nothing
    /// is to be measured. The worker returns the raw JSON logs in this order.
    /// </summary>
    IReadOnlyList<IReadOnlyList<string>> Commands,
    /// <summary>How the windows sample the file, for the report.</summary>
    string Sampling,
    /// <summary>
    /// The same windows measured frame by frame, used instead of <c>Commands</c> when the worker
    /// finds its candidate holds exactly as many frames as the source. Null when not offered.
    /// </summary>
    IReadOnlyList<IReadOnlyList<string>>? FramePairedCommands = null);

/// <summary>The libvmaf logs a worker returns, one per command it was sent, bound to both hashes.</summary>
internal sealed record QualityEvidenceRequest(
    string SourceSha256,
    string CandidateSha256,
    IReadOnlyList<string> Logs);

/// <summary>
/// What a worker measured for one candidate quality in the per-title search: the bytes its sample
/// encodes produced, and the raw libvmaf logs. It reports no verdict, because whether a candidate
/// met the target needs the library's policy and the pooling rules, and both live here.
/// </summary>
internal sealed record AdaptiveProbeRequest(
    int Quality,
    long EncodedBytes,
    IReadOnlyList<string> Logs,
    /// <summary>
    /// The same bytes split by window, in command order, so the size forecast can say which
    /// scenes grew. Optional for workers that predate it; when sent it must add up to
    /// <c>encodedBytes</c>.
    /// </summary>
    IReadOnlyList<long>? WindowEncodedBytes = null);

/// <summary>
/// Measure this next, or stop searching and encode at this quality. Never both.
/// </summary>
internal sealed record AdaptiveProbeDirectionDto(
    AdaptiveSearchStepDto? NextStep,
    int? SelectedQuality,
    string Reason,
    /// <summary>
    /// The encode to run once the search is over, replacing the arguments the assignment carried.
    ///
    /// <para>Those were built before a quality existed, so they name the library's value. Encoding
    /// with them would run the whole title at the baseline and quietly discard everything the
    /// search just measured.</para>
    /// </summary>
    IReadOnlyList<string>? Arguments = null);

/// <summary>The pooled scores the server read from those logs.</summary>
internal sealed record QualityEvidenceAcceptedDto(
    Guid LeaseId,
    double? VmafHarmonicMean,
    double? VmafFifthPercentile,
    double? VmafMin,
    int? FrameCount);

internal sealed record LeaseRenewedDto(Guid LeaseId, DateTimeOffset ExpiresUtc, string? LogLevel = null);

/// <summary>
/// What a worker may say about a job when it renews. Both optional: an older sidecar renews with
/// no body and the claim is simply extended. Stage is a name from <see cref="RemoteStage"/>;
/// encoded seconds is ffmpeg's own out_time, which the server scales against the source duration.
/// </summary>
internal sealed record RenewRequest(
    string? Stage = null,
    double? EncodedSeconds = null,
    /// <summary>
    /// How busy the worker's machine is, 0-1. Carried here as well as on the check-in because a
    /// renewal happens every few seconds while a job runs, so this is the figure an operator
    /// watching an encode actually sees. Both optional; absent leaves the last reading alone.
    /// </summary>
    double? CpuBusyFraction = null,
    double? GpuBusyFraction = null);

internal static class WorkerLeaseEndpoints
{
    private static readonly JsonSerializerOptions EvidenceJson = new(JsonSerializerDefaults.Web);

    private const string KeyframeIntervalUpdate =
        "This library's keyframe interval requires an updated sidecar (protocol 15).";

    private const string SvtAv1VarianceBoostUpdate =
        "Stronger adaptive quantisation for AV1 requires an updated sidecar (protocol 19).";

    private sealed record ClaimAttempt(AssignmentDto? Assignment);

    public static void MapWorkerLeaseEndpoints(this WebApplication app)
    {
        var claimHistory = new ConcurrentDictionary<int, ClaimHistory>();
        // Serialize short worker-claim commits among themselves so two concurrent claims do not hit
        // SQLite's BEGIN DEFERRED read-to-write upgrade SQLITE_BUSY, while remaining independent of
        // long-running automatic replacements (which serialize on QueuePauseManager's own serial gate).
        var claimCommitGate = new SemaphoreSlim(1, 1);

        // A worker asking for something to do. 204 when there is nothing it can run, which is the
        // ordinary answer most of the time and not an error.
        app.MapPost("/api/workers/claim", async (
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            QueuePauseManager pauseManager,
            CandidateService eligibility,
            IHostEnvironment environment,
            WorkerUploadOptions uploadOptions,
            TimeProvider clock,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("Optimisarr.Api.Workers.Claim");
            if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused)
            {
                return refused;
            }

            var worker = await WorkerAuth.ResolveAsync(http, db, cancellationToken);
            if (worker is null)
            {
                return WorkerGate.Unauthenticated();
            }

            if (pauseManager.IsPaused) return Results.NoContent();

            var now = DateTimeOffset.UtcNow;

            // Reclaim before offering. A job whose holder went away must come back to the queue,
            // and doing it here means no separate sweeper has to be running for work to recover.
            await ReclaimExpiredAsync(db, now, cancellationToken);
            // Reclamation has saved its changes. Drop its tracked job graph before scanning
            // untracked batches, so a reclaimed candidate can be attached once at claim time.
            db.ChangeTracker.Clear();
            db.Attach(worker);

            // A worker that has stopped checking in is not given new work: it may be mid-shutdown,
            // and a job handed over now would only sit until the lease lapsed.
            if (!WorkerLiveness.IsOnline(worker.LastSeenAt, now) || worker.RevokedAt is not null)
            {
                return Results.NoContent();
            }

            // An operator asked this worker to finish what it holds and take no more. Its renewals
            // and deliveries are untouched; only new offers stop.
            if (worker.DrainRequestedAt is not null)
            {
                return Results.NoContent();
            }

            var held = await db.JobLeases
                .CountAsync(lease => lease.WorkerId == worker.Id && lease.State == LeaseState.Held, cancellationToken);
            if (held >= worker.MaxConcurrency)
            {
                return Results.NoContent();
            }

            var capabilities = worker.ToCapabilities();
            var queueSettings = await settings.GetQueueSettingsAsync(cancellationToken);
            var encoderMode = queueSettings.EncoderMode;
            var recordedOtherProblemThisPoll = false;
            // The encoder catalogue drops VideoToolbox below protocol 15, so such a Mac would move to
            // software without a word. Say it on the worker's card, once, until it updates.
            if (capabilities.ProtocolVersion < WorkerProtocol.KeyframeIntervalVersion
                && capabilities.VideoEncoders.Any(encoder => encoder.EndsWith("_videotoolbox", StringComparison.Ordinal)))
            {
                if (worker.LastProblem != WorkerProblems.OlderVideoToolbox)
                {
                    WorkerProblems.Record(worker, WorkerProblems.OlderVideoToolbox, now);
                    await db.SaveChangesAsync(cancellationToken);
                }
                recordedOtherProblemThisPoll = true;
            }
            var serverSuperResolution = await settings.GetSuperResolutionOptionsAsync(cancellationToken);

            // Keep the queue projection light, and scan bounded batches until an assignment is
            // found. A batch is a loading limit, never a visibility limit: cleanup, incompatible
            // encoders, local-only jobs and recent handbacks must not hide later video work.
            var queued = await db.Jobs
                .AsNoTracking()
                .Where(job => job.Status == JobStatus.Queued
                    && !db.Exclusions.Any(exclusion => exclusion.Path == job.MediaFile!.Path))
                .Select(job => new { job.Id, job.LibraryId, job.Priority, job.EnqueuedAt, job.Type })
                .ToListAsync(cancellationToken);
            if (queued.Count == 0) return Results.NoContent();

            // Obey the same per-library optimise window as local dispatch before ordering,
            // staging checks, or probing, so a closed library costs no source probes and cannot
            // hide open libraries behind its backlog.
            var withinWindow = await LibraryWindows.FilterOpenAsync(
                db,
                queued.Select(job => new QueuedJob(
                    job.Id,
                    job.LibraryId,
                    job.Priority,
                    job.EnqueuedAt,
                    IgnoreLibraryWindow: job.Type != JobType.Normal)),
                clock,
                cancellationToken);
            if (withinWindow.Count == 0) return Results.NoContent();

            var history = claimHistory.GetOrAdd(worker.Id, _ => new ClaimHistory());

            // Probe staging free space once per claim poll (even when MinFreeDiskBytes == 0) and
            // subtract remaining bytes committed by currently held leases on this server so we
            // never lease work that cannot fit on staging without looping through 507 handbacks.
            var stagingRoot = WorkPaths.Resolve(environment);
            var stagingFreeBytes = uploadOptions.AvailableFreeSpace(stagingRoot);
            long committedStagingBytes = 0;
            long? effectiveAvailableStagingBytes = null;
            if (stagingFreeBytes is null)
            {
                if (history.ShouldWarnUnknownStagingSpace(now))
                {
                    logger.LogWarning(
                        "Staging free space for '{StagingDirectory}' could not be read; skipping free-space reserve check before remote claim for worker {WorkerId}.",
                        stagingRoot,
                        worker.Id);
                }
            }
            else
            {
                committedStagingBytes = await ComputeCommittedStagingBytesAsync(db, cancellationToken);
                effectiveAvailableStagingBytes = Math.Max(0L, stagingFreeBytes.Value - committedStagingBytes);
            }

            var ordered = JobScheduler.FairOrder(withinWindow, history.LastLibraryId)
                .Select(job => job.Id).ToList();
            var skipped = 0;
            string? lastReason = null;
            long? smallestStagingSkippedRequiredBytes = null;
            var updateRequestRecorded = false;

            async Task SkipUntilUpdatedAsync(string reason)
            {
                skipped++;
                lastReason = reason;
                // Recorded once per poll, not once per job, so a long queue costs one write.
                if (!updateRequestRecorded)
                {
                    WorkerProblems.Record(worker, reason, now);
                    await db.SaveChangesAsync(cancellationToken);
                    updateRequestRecorded = true;
                    recordedOtherProblemThisPoll = true;
                }
            }

            foreach (var batch in ordered.Chunk(25))
            {
                var shortlist = batch.ToList();
                var loaded = await db.Jobs
                    .AsNoTracking()
                    .Include(job => job.MediaFile)!
                    .ThenInclude(file => file!.Library)
                    .Where(job => shortlist.Contains(job.Id))
                    .ToListAsync(cancellationToken);

                // Who has already given these jobs back, and when. Read in one query rather than per
                // candidate: the shortlist is 25 jobs and this runs on every check-in from every worker.
                var handbacks = await db.JobLeases
                    .AsNoTracking()
                    .Where(lease => shortlist.Contains(lease.JobId)
                        && lease.State == LeaseState.Released
                        && (lease.EndReason == null || lease.EndReason == LeaseEndReason.CapacityUnavailable))
                    .Select(lease => new { lease.JobId, lease.WorkerId, lease.EndedAt, lease.EndReason })
                    .ToListAsync(cancellationToken);
                // Distinct workers, not refusals: see HandbackPolicy.MaxRefusingWorkers. One machine
                // refusing the same job three times is one machine's opinion.
                var refusingWorkers = handbacks
                    .Where(handback => handback.EndReason == null)
                    .GroupBy(h => h.JobId)
                    .ToDictionary(g => g.Key, g => g.Select(h => h.WorkerId).Distinct().Count());
                // A refusal and a capacity return each start their own wait: a capacity return earns
                // only the ordinary pause, and must not restart the longer wait old refusals earned.
                var lastRefusalHere = handbacks
                    .Where(h => h.WorkerId == worker.Id && h.EndReason == null)
                    .GroupBy(h => h.JobId)
                    .ToDictionary(g => g.Key, g => g.Max(h => h.EndedAt));
                var lastCapacityReturnHere = handbacks
                    .Where(h => h.WorkerId == worker.Id && h.EndReason == LeaseEndReason.CapacityUnavailable)
                    .GroupBy(h => h.JobId)
                    .ToDictionary(g => g.Key, g => g.Max(h => h.EndedAt));
                // Each refusal from this machine doubles its own wait; see HandbackPolicy.MaxCooldown.
                var refusalsHere = handbacks
                    .Where(h => h.WorkerId == worker.Id && h.EndReason == null)
                    .GroupBy(h => h.JobId)
                    .ToDictionary(g => g.Key, g => g.Count());

                var candidates = shortlist
                    .Select(id => loaded.FirstOrDefault(job => job.Id == id))
                    .Where(job => job is not null)
                    .Select(job => job!)
                    .ToList();

                foreach (var job in candidates)
                {
                    if (job.MediaFile is null)
                    {
                        continue;
                    }

                    if (File.Exists(job.MediaFile.Path)
                        && !LibraryPathSafety.IsSafeFile(job.MediaFile.Path, job.MediaFile.Library?.Path))
                    {
                        skipped++;
                        lastReason = LibraryPathSafety.Refusal;
                        continue;
                    }

                    // An older sidecar refuses -g, so a library with a keyframe interval is out of its
                    // reach. Said here, before preparation probes every such job on every poll.
                    if (job.MediaFile.MediaKind == MediaKind.Video
                        && job.MediaFile.Library?.KeyframeIntervalSeconds is not null
                        && capabilities.ProtocolVersion < WorkerProtocol.KeyframeIntervalVersion)
                    {
                        await SkipUntilUpdatedAsync(KeyframeIntervalUpdate);
                        continue;
                    }

                    // Workers poll, and full preparation probes the source. Rule out the jobs that
                    // preparation would refuse anyway from what is already loaded, so a queue of
                    // local-only or remux jobs does not cost an ffprobe per candidate per poll.
                    // Preparation repeats these refusals itself; this is only the cheap first pass.
                    var superResolution = SuperResolutionNeed(job, serverSuperResolution);
                    if (!PlausiblyOfferable(job, capabilities, encoderMode, superResolution))
                    {
                        skipped++;
                        lastReason = "Queued work includes jobs this worker cannot encode or that must run on this server.";
                        continue;
                    }

                    // An option only a newer sidecar accepts, so this too is said before the source is probed.
                    if (capabilities.ProtocolVersion < WorkerProtocol.SvtAv1VarianceBoostVersion
                        && NeedsSvtAv1VarianceBoost(job, capabilities, encoderMode, superResolution))
                    {
                        await SkipUntilUpdatedAsync(SvtAv1VarianceBoostUpdate);
                        continue;
                    }

                    // A job this worker already gave back, or that too many workers have given back.
                    // Offering it again straight away is a loop that re-downloads the source each time.
                    lastRefusalHere.TryGetValue(job.Id, out var refusedAt);
                    lastCapacityReturnHere.TryGetValue(job.Id, out var returnedAt);
                    refusingWorkers.TryGetValue(job.Id, out var refusedBy);
                    refusalsHere.TryGetValue(job.Id, out var refusedHere);
                    if (!HandbackPolicy.MayOffer(refusedAt, refusedBy, now, refusedHere))
                    {
                        skipped++;
                        lastReason = HandbackPolicy.Explain(refusedAt, refusedBy, now, refusedHere);
                        continue;
                    }
                    if (!HandbackPolicy.MayOffer(returnedAt, workersWhoRefused: 0, now))
                    {
                        skipped++;
                        lastReason = HandbackPolicy.Explain(returnedAt, workersWhoRefused: 0, now);
                        continue;
                    }

                    // Share the local dispatcher's current rules, including durable exclusions.
                    if (job.Type == JobType.Normal && await eligibility.EvaluateFileAsync(job.MediaFileId, cancellationToken)
                        is { IsEligible: false } verdict)
                    {
                        skipped++;
                        lastReason = verdict.Reason;
                        await dispatcher.SkipQueuedJobAsync(job.Id, verdict.Reason, cancellationToken);
                        db.Entry(job).State = EntityState.Detached;
                        continue;
                    }

                    // Cheap pre-preparation staging headroom check from already-loaded file and
                    // library fields so a long queue under low staging space does not run
                    // source-timeline or preparation ffprobes on every candidate and time out
                    // the worker's claim request. Post-preparation and claimCommitGate remain authoritative.
                    if (effectiveAvailableStagingBytes is { } preAvailableStaging)
                    {
                        long preRequiredStagingBytes;
                        if (superResolution is not null)
                        {
                            preRequiredStagingBytes = CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(
                                job.MediaFile.SizeBytes, superResolution.Scale);
                        }
                        else if (job.Type == JobType.Normal)
                        {
                            var preMax = SizeBudget.MaxCandidateBytes(
                                job.MediaFile.SizeBytes,
                                job.MediaFile.Library?.RequireSizeReduction ?? true,
                                disposable: false,
                                job.MediaFile.Library?.MinimumSizeSavingPercent);
                            preRequiredStagingBytes = Math.Max(1L, preMax ?? job.MediaFile.SizeBytes);
                        }
                        else
                        {
                            preRequiredStagingBytes = 1L;
                        }

                        if (!CandidateUploadBudget.CheckFreeSpace(
                            preAvailableStaging,
                            queueSettings.MinFreeDiskBytes,
                            preRequiredStagingBytes).Allowed)
                        {
                            skipped++;
                            smallestStagingSkippedRequiredBytes = smallestStagingSkippedRequiredBytes is { } currentSmallest
                                ? Math.Min(currentSmallest, preRequiredStagingBytes)
                                : preRequiredStagingBytes;
                            lastReason = WorkerProblems.StagingStorageClaimBlocked(
                                stagingFreeBytes!.Value,
                                committedStagingBytes,
                                smallestStagingSkippedRequiredBytes.Value,
                                queueSettings.MinFreeDiskBytes);
                            continue;
                        }
                    }

                    // A source whose own picture stops well short of its audio fails verification
                    // whatever encodes it. Checked here, where a worker would otherwise download it and
                    // spend the whole encode first; cached per source, so each poll costs nothing more.
                    if (job.Type == JobType.Normal
                        && job.MediaFile.MediaKind == MediaKind.Video
                        && await dispatcher.HeldBySourceTimelineAsync(job.Id, job.MediaFile.Path, cancellationToken))
                    {
                        skipped++;
                        lastReason = "The source timeline requires review before encoding.";
                        continue;
                    }

                    // The same save-folder refusal the local dispatcher makes, before a worker
                    // downloads the source and spends the whole encode only to be refused at finish.
                    if (job.Type == JobType.Normal && await dispatcher.RefusedForSaveFolderAsync(job.Id, cancellationToken))
                    {
                        skipped++;
                        lastReason = "The library's folder for optimised files can't be used.";
                        db.Entry(job).State = EntityState.Detached;
                        continue;
                    }

                    // Preparation remains authoritative, including fresh source facts and policy.
                    // Refusals are summarised when the worker cannot find any suitable queued work.
                    var plan = await dispatcher.PrepareRemoteWorkAsync(job.Id, capabilities, cancellationToken);
                    if (plan.Assignment is not { } assignment)
                    {
                        skipped++;
                        lastReason = plan.Reason;
                        continue;
                    }

                    var requiredProtocol = WorkerProtocol.MinimumForAssignment(assignment.Arguments, assignment.Kind, assignment.VmafModel,
                        assignment.Quality is not null || assignment.Search is not null, assignment.FullVerification?.SoundtrackQuality is not null, assignment.FullVerification?.CountVideoFrames == true, assignment.PerceptualSearch is not null,
                        assignment.FullVerification?.SoundtrackQuality?.DownmixToStereo == true,
                        superResolution: assignment.SuperResolution is not null);
                    if (worker.ProtocolVersion < requiredProtocol)
                    {
                        skipped++;
                        lastReason = requiredProtocol == WorkerProtocol.SvtAv1VarianceBoostVersion
                            ? SvtAv1VarianceBoostUpdate
                            : requiredProtocol == WorkerProtocol.SuperResolutionVersion
                            ? "Super-resolution requires an updated sidecar (protocol 18)."
                            : requiredProtocol == WorkerProtocol.AmfConstantQualityVersion
                            ? "AMD AMF encoding requires an updated sidecar (protocol 16)."
                            : requiredProtocol == WorkerProtocol.KeyframeIntervalVersion
                            ? KeyframeIntervalUpdate
                            : requiredProtocol == WorkerProtocol.SoundtrackTimingVersion
                            ? "Soundtrack quality requires an updated sidecar with exact duration and decoder pre-roll preparation (protocol 14)."
                            : requiredProtocol == WorkerProtocol.TrackBitrateVersion
                            ? "Per-soundtrack bitrates require an updated sidecar (protocol 12)."
                            : requiredProtocol == 9
                            ? "Picture preservation requires an updated sidecar (protocol 9)."
                            : requiredProtocol == 8
                            ? "Soundtrack quality assessment requires an updated sidecar (protocol 8)."
                            : requiredProtocol == 7
                            ? "VMAF v1 requires an updated sidecar with proved HD/UHD models and candidate-format probing (protocol 7)."
                            : requiredProtocol == 6
                            ? "Standalone audio requires an updated sidecar (protocol 6)."
                            : requiredProtocol >= 5
                            ? "This H.264 encode preserves declared colour range. Update the sidecar to support protocol 5."
                            : "This job converts MP4 timed-text subtitles to Matroska. Update the sidecar to support protocol 4.";
                        WorkerProblems.Record(worker, lastReason, now);
                        await db.SaveChangesAsync(cancellationToken);
                        recordedOtherProblemThisPoll = true;
                        continue;
                    }

                    if (assignment.FullVerification is not null && worker.ProtocolVersion < 2)
                    {
                        skipped++;
                        lastReason = "Sidecar-only verification requires an updated sidecar (protocol 2).";
                        WorkerProblems.Record(worker, "Sidecar-only verification requires an updated sidecar (protocol 2).", now);
                        await db.SaveChangesAsync(cancellationToken);
                        recordedOtherProblemThisPoll = true;
                        continue;
                    }

                    var maximumOutputBytes = SizeBudget.MaxCandidateBytes(assignment.SourceBytes ?? job.MediaFile.SizeBytes,
                        assignment.Verification.RequireSizeReduction, job.Type is JobType.Preview or JobType.Calibration,
                        assignment.Verification.MinimumSizeSavingPercent);
                    var requiredStagingBytes = assignment.SuperResolution is { } upscale
                        ? CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(assignment.SourceBytes ?? job.MediaFile.SizeBytes, upscale.Scale)
                        : Math.Max(1L, maximumOutputBytes ?? assignment.SourceBytes ?? job.MediaFile.SizeBytes);
                    if (effectiveAvailableStagingBytes is { } availableStaging)
                    {
                        var stagingDecision = CandidateUploadBudget.CheckFreeSpace(
                            availableStaging,
                            queueSettings.MinFreeDiskBytes,
                            requiredStagingBytes);
                        if (!stagingDecision.Allowed)
                        {
                            skipped++;
                            smallestStagingSkippedRequiredBytes = smallestStagingSkippedRequiredBytes is { } currentSmallest
                                ? Math.Min(currentSmallest, requiredStagingBytes)
                                : requiredStagingBytes;
                            lastReason = WorkerProblems.StagingStorageClaimBlocked(
                                stagingFreeBytes!.Value,
                                committedStagingBytes,
                                smallestStagingSkippedRequiredBytes.Value,
                                queueSettings.MinFreeDiskBytes);
                            continue;
                        }
                    }

                    var scratchBytes = assignment.SuperResolution?.RequiredScratchBytes
                        ?? WorkerScratchBudget.RequiredBytes(assignment.SourceBytes ?? job.MediaFile.SizeBytes, maximumOutputBytes, assignment.PerceptualSearch?.Contract);
                    if (scratchBytes is null)
                    {
                        skipped++; lastReason = "A bounded working-space requirement could not be calculated for this job.";
                        continue;
                    }
                    // The server measures an upscaled candidate itself, so its worker needs no VMAF.
                    var workerMeasuresVmaf = assignment.SuperResolution is null
                        && assignment.Verification.RequiresVmaf(assignment.Kind, true);
                    var requirements = new JobRequirements(
                        VideoEncoder: assignment.VideoEncoder,
                        // Null when the audio is copied. When the command names one it has to be
                        // proved: the library form offers Opus and MP3, and a sidecar whose FFmpeg
                        // lacks libopus or libmp3lame can only fail the job and hand it straight back.
                        AudioEncoder: assignment.AudioEncoder,
                        // Named only when the command actually uses one, and then it must be proved.
                        HardwareDecoder: assignment.HardwareDecoder,
                        // Only a job whose policy will judge VMAF needs a worker that can score it.
                        Vmaf: workerMeasuresVmaf ? VmafCapability.Cpu : VmafCapability.None,
                        ScratchBytes: scratchBytes.Value,
                        Kind: assignment.Kind, ImageEncoder: assignment.ImageEncoder,
                        PerceptualSearch: assignment.PerceptualSearch is not null,
                        SuperResolution: assignment.SuperResolution?.Requirement);

                    var match = WorkerCapabilityMatcher.Match(capabilities, requirements);
                    if (!match.Accepted)
                    {
                        // Information, not Debug. A paired worker sitting idle beside a full queue is
                        // the single most confusing thing this feature can do, and the reason was
                        // written only at a level nobody runs in production.
                        skipped++;
                        lastReason = string.Join(" ", match.Reasons);
                        continue;
                    }

                    // Preparation may probe a source. Hold the claim gate and pause guard only for
                    // the short claim commit, so slow preparation cannot delay an operator's pause
                    // and concurrent worker claims do not collide on SQLite's deferred write lock.
                    AutomaticPauseGuardResult<ClaimAttempt> committed;
                    await claimCommitGate.WaitAsync(cancellationToken);
                    try
                    {
                        committed = await pauseManager.TryRunAutomaticActionAsync(async () =>
                        {
                            // Preparation can outlive a cancellation. Recheck while holding the write
                            // transaction so this claim cannot turn a cancelled job back into leased work.
                            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                            // Track only the job about to be claimed; skipped batches stay untracked.
                            db.Entry(job).State = EntityState.Unchanged;
                            await db.Entry(job).ReloadAsync(cancellationToken);
                            if (db.Entry(job).State == EntityState.Detached || job.Status != JobStatus.Queued)
                            {
                                db.Entry(job).State = EntityState.Detached;
                                return new ClaimAttempt(null);
                            }
                            if (job.Type == JobType.Normal && await eligibility.EvaluateFileAsync(job.MediaFileId, cancellationToken)
                                is { IsEligible: false })
                            {
                                db.Entry(job).State = EntityState.Detached;
                                return new ClaimAttempt(null);
                            }
                            if (!await LibraryWindows.IsJobOpenAsync(db, job.LibraryId, job.Type, clock, cancellationToken))
                            {
                                lastReason = "The library's optimise window closed while preparing this job.";
                                db.Entry(job).State = EntityState.Detached;
                                return new ClaimAttempt(null);
                            }
                            // Read held-lease commitments before re-probing free space inside the
                            // serialized claim commit gate so a chunk landing between the two reads
                            // errs conservatively rather than overstating available staging headroom.
                            var committedNow = await ComputeCommittedStagingBytesAsync(db, cancellationToken);
                            if (uploadOptions.AvailableFreeSpace(stagingRoot) is { } freeNow)
                            {
                                stagingFreeBytes = freeNow;
                                var effectiveNow = Math.Max(0L, freeNow - committedNow);
                                if (!CandidateUploadBudget.CheckFreeSpace(effectiveNow, queueSettings.MinFreeDiskBytes, requiredStagingBytes).Allowed)
                                {
                                    committedStagingBytes = committedNow;
                                    effectiveAvailableStagingBytes = effectiveNow;
                                    smallestStagingSkippedRequiredBytes = smallestStagingSkippedRequiredBytes is { } currentSmallest
                                        ? Math.Min(currentSmallest, requiredStagingBytes)
                                        : requiredStagingBytes;
                                    skipped++;
                                    lastReason = WorkerProblems.StagingStorageClaimBlocked(
                                        freeNow,
                                        committedNow,
                                        smallestStagingSkippedRequiredBytes.Value,
                                        queueSettings.MinFreeDiskBytes);
                                    db.Entry(job).State = EntityState.Detached;
                                    return new ClaimAttempt(null);
                                }
                            }
                            var lease = WorkerLease.Acquire(Guid.NewGuid(), job.Id, worker.Id, now);
                            var maxCandidateBytes = SizeBudget.MaxCandidateBytes(
                                assignment.SourceBytes ?? job.MediaFile.SizeBytes, assignment.Verification.RequireSizeReduction,
                                job.Type is JobType.Preview or JobType.Calibration,
                                assignment.Verification.MinimumSizeSavingPercent);
                            var minCandidateBytes = SizeBudget.MinCandidateBytes(
                                assignment.SourceBytes ?? job.MediaFile.SizeBytes, assignment.Verification.RequireSizeReduction,
                                job.Type is JobType.Preview or JobType.Calibration,
                                assignment.Verification.MaximumSizeSavingPercent);

                            db.JobLeases.Add(new JobLease
                            {
                                Id = lease.Id,
                                JobId = lease.JobId,
                                WorkerId = lease.WorkerId,
                                AcquiredAt = lease.AcquiredUtc,
                                ExpiresAt = lease.ExpiresUtc,
                                State = lease.State,
                                // Bound to the lease so delivery names the candidate by the contract, not by
                                // the source; the replacement's final extension comes from that name.
                                OutputExtension = assignment.OutputExtension,
                                MaxCandidateBytes = maxCandidateBytes,
                                MinCandidateBytes = minCandidateBytes,
                                HardwareDecoder = assignment.HardwareDecoder,
                                // What the worker was asked to measure, fixed now so the evidence it returns is
                                // judged against this, not against a policy that may have changed since.
                                // The first candidate to measure, and how. Held on the lease so a report can be
                                // checked against the question that was actually asked.
                                AdaptiveAskedQuality = assignment.Search?.Quality,
                                AdaptiveContractJson = assignment.Search is null
                                    ? null
                                    : JsonSerializer.Serialize(assignment.Search.Measurement, EvidenceJson),
                                PerceptualSearchStateJson = assignment.PerceptualSearch is { } perceptual
                                    ? JsonSerializer.Serialize(RemotePerceptualSearchState.Start(perceptual.Contract, assignment.PerceptualEncoding), PerceptualWorkerWork.Json) : null,
                                VerificationWorkJson = assignment.VerificationWorkJson,
                                VerificationContractJson = assignment.FullVerification is null ? null
                                    : JsonSerializer.Serialize(assignment.FullVerification, EvidenceJson),
                                QualityContractJson = assignment.Quality is null
                                    ? null
                                    : JsonSerializer.Serialize(assignment.Quality, EvidenceJson),
                            });

                            // The exclusion that matters: off the queue, so this machine will not also run it.
                            job.Status = JobStatus.Leased;
                            job.ExecutionAttempt += 1;
                            job.Progress = 0;
                            job.StartedAt = now;
                            job.FinishedAt = null;
                            job.UpdatedAt = now;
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
                            job.PerceptualSearchJson = null;
                            job.SoundtrackSearchJson = assignment.SoundtrackSearchJson;
                            job.SkippedQualitySearches = assignment.SkippedQualitySearches;
                            job.AdaptiveAudioBitrateKbps = null;
                            job.AdaptiveImageQuality = null;
                            job.VerifiedAt = null;
                            // The queue shows these for every job. For a remote job they must be what the
                            // worker will actually run, not whatever this server last ran for it.
                            job.VideoEncoder = assignment.VideoEncoder;
                            job.FfmpegArguments = string.Join(' ', assignment.Arguments);
                            job.RequestedVideoQuality = assignment.RequestedVideoQuality;
                            job.EffectiveVideoQuality = assignment.EffectiveVideoQuality;
                            job.VideoQualityMode = assignment.VideoQualityMode;
                            job.VmafModel = assignment.VmafModel;
                            // Set on every claim, so an ordinary attempt is not held for review as an
                            // upscale because of the attempt before it.
                            job.SuperResolutionApplied = assignment.SuperResolution is not null;
                            job.SuperResolutionRun = assignment.SuperResolution?.OptionsFor(string.Empty, string.Empty).RunDescription;

                            if (WorkerProblems.IsStagingStorageProblem(worker.LastProblem))
                            {
                                var trackedWorker = await db.Workers.SingleOrDefaultAsync(w => w.Id == worker.Id, cancellationToken);
                                if (trackedWorker is not null && WorkerProblems.IsStagingStorageProblem(trackedWorker.LastProblem))
                                {
                                    WorkerProblems.Clear(trackedWorker);
                                }
                            }

                            try
                            {
                                await db.SaveChangesAsync(cancellationToken);
                                await transaction.CommitAsync(cancellationToken);
                            }
                            catch (DedupeReservationConflictException)
                            {
                                db.ChangeTracker.Clear();
                                return new ClaimAttempt(null);
                            }
                            catch (DbUpdateException)
                            {
                                // Another worker claimed it in the gap. The unique index on held leases is what
                                // makes that a database error rather than two holders, so move on and try the
                                // next candidate rather than treating it as a failure.
                                db.ChangeTracker.Clear();
                                return new ClaimAttempt(null);
                            }

                            history.LastLibraryId = job.LibraryId;
                            history.ResetExplanation();
                            logger.LogInformation("Job {JobId} offered to worker {Worker} after skipping {Skipped} unsuitable jobs.",
                                job.Id, worker.Name, skipped);
                            var policy = assignment.Verification;
                            return new ClaimAttempt(new AssignmentDto(
                                lease.Id,
                                job.Id,
                                // The file name rather than the whole relative path: the worker shows this in
                                // a narrow menu, and the folders above it are the server's business.
                                Path.GetFileName(job.MediaFile.RelativePath),
                                assignment.SourceBytes ?? job.MediaFile.SizeBytes,
                                assignment.VideoEncoder,
                                requirements.Vmaf.ToString(),
                                lease.ExpiresUtc,
                                (int)WorkerLiveness.HeartbeatInterval.TotalSeconds,
                                assignment.Arguments,
                                assignment.OutputExtension,
                                new QualityRequirementDto(
                                    workerMeasuresVmaf,
                                    assignment.VmafModel,
                                    policy.VmafFrameSubsample,
                                    policy.ClipVmafEnabled,
                                    policy.MinimumVmafHarmonicMean,
                                    policy.MinimumVmafMin,
                                    assignment.Quality?.Commands ?? [],
                                    assignment.Quality?.Sampling ?? "None",
                                    assignment.Quality?.FramePairedCommands),
                                AdaptiveSearchWire.From(assignment.Search, policy),
                                assignment.FullVerification,
                                maxCandidateBytes,
                                minCandidateBytes,
                                new WorkerMediaInfo(job.MediaFile.VideoCodec, job.MediaFile.Width, job.MediaFile.Height,
                                    assignment.SourceDurationSeconds ?? job.MediaFile.DurationSeconds, job.MediaFile.Container, job.MediaFile.AudioCodecs,
                                    job.MediaFile.PixelFormat), assignment.Kind, assignment.AudioEncoder, assignment.PerceptualSearch, assignment.ImageEncoder,
                                assignment.PerceptualSearch is null && assignment.SuperResolution is null ? null : scratchBytes,
                                assignment.SuperResolution));
                        }, cancellationToken);
                    }
                    finally
                    {
                        claimCommitGate.Release();
                    }
                    if (!committed.Started) return Results.NoContent();
                    if (committed.Value?.Assignment is { } offered) return Results.Ok(offered);
                }

            }
            var shouldExplain = history.ShouldExplain(now);
            if (smallestStagingSkippedRequiredBytes is { } requiredForNext && stagingFreeBytes is { } measuredFree)
            {
                var stagingProblem = WorkerProblems.StagingStorageClaimBlocked(
                    measuredFree,
                    committedStagingBytes,
                    requiredForNext,
                    queueSettings.MinFreeDiskBytes);
                var existingIsStaging = WorkerProblems.IsStagingStorageProblem(worker.LastProblem);
                var problemAged = existingIsStaging
                    && (worker.LastProblemAt is null || now - worker.LastProblemAt.Value >= WorkerProblems.StagingRefreshInterval);

                if (shouldExplain)
                {
                    logger.LogWarning(
                        "Server staging storage '{StagingDirectory}' cannot fit the next queued file for worker {Worker} ({AvailableBytes} free, {CommittedBytes} committed, {RequiredBytes} required, {ReserveBytes} reserve).",
                        stagingRoot,
                        worker.Name,
                        measuredFree,
                        committedStagingBytes,
                        requiredForNext,
                        queueSettings.MinFreeDiskBytes);
                }

                if (!recordedOtherProblemThisPoll && (shouldExplain || problemAged))
                {
                    var trackedWorker = await db.Workers.SingleOrDefaultAsync(w => w.Id == worker.Id, cancellationToken);
                    if (trackedWorker is not null)
                    {
                        WorkerProblems.Record(trackedWorker, stagingProblem, now);
                        await db.SaveChangesAsync(cancellationToken);
                    }
                }
            }
            else if (shouldExplain)
            {
                logger.LogInformation(
                    "Worker {Worker} has free capacity, but none of {Queued} queued jobs can be offered. {Reason}",
                    worker.Name, withinWindow.Count, lastReason ?? "Current eligibility, source timeline or verification requirements prevent an offer.");
            }

            return Results.NoContent();
        })
        .WithName("ClaimWork")
        .Produces<AssignmentDto>()
        .Produces<ApiError>(StatusCodes.Status401Unauthorized);

        app.MapPost("/api/workers/leases/{leaseId:guid}/renew", async (
            Guid leaseId,
            RenewRequest? request,
            HttpRequest http,
            SettingsStore settings,
            LoggingSettings logging,
            OptimisarrDbContext db,
            IHubContext<JobsHub> hub,
            CancellationToken cancellationToken) =>
        {
            RemoteStage? stage = null;
            if (!string.IsNullOrWhiteSpace(request?.Stage))
            {
                // Names are the contract. An unknown one is refused rather than dropped, so a
                // sidecar built against a newer stage list finds out at once instead of showing a
                // job that never seems to move.
                if (!Enum.TryParse<RemoteStage>(request.Stage, ignoreCase: true, out var parsed)
                    || !Enum.IsDefined(parsed))
                {
                    return ApiErrors.BadRequest("worker.lease.stageInvalid",
                        $"Unknown stage: {request.Stage}. Expected one of {string.Join(", ", Enum.GetNames<RemoteStage>())}.");
                }

                stage = parsed;
            }

            (int JobId, double Progress)? report = null;
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Renew(workerId, now),
                (stored, job, outcome) =>
                {
                    // A renewal changes nothing about who owns the job; it may say where the
                    // worker has got to, which is what the queue and the Workers tab show.
                    if (stage is { } reported)
                    {
                        stored.Stage = reported;
                    }

                    if (request?.EncodedSeconds is { } encoded && encoded >= 0)
                    {
                        stored.EncodedSeconds = encoded;
                        var sample = WorkerSampleSource.FromLease(job, stored, WorkPaths.Resolve(app.Environment));
                        if ((sample?.Probe.DurationSeconds ?? job.MediaFile?.DurationSeconds) is { } duration && duration > 0)
                        {
                            // Held under 100% until the candidate is actually delivered, the same
                            // convention the local encode uses so a bar never sits at "done".
                            job.Progress = Math.Clamp(encoded / duration, 0, 0.99);
                            report = (job.Id, job.Progress);
                        }
                    }
                },
                lease => Results.Ok(new LeaseRenewedDto(lease.Id, lease.ExpiresUtc, logging.Current.Level.Value.ToString())),
                renewing => WorkerEndpoints.RecordLoad(
                    renewing, request?.CpuBusyFraction, request?.GpuBusyFraction));

            if (report is { } progress)
            {
                await hub.Clients.All.SendAsync("jobProgress", new
                {
                    jobId = progress.JobId,
                    progress = progress.Progress,
                    fps = (double?)null,
                    speed = (double?)null,
                    etaSeconds = (double?)null,
                    finishing = false,
                }, cancellationToken);
            }

            return result;
        })
        .WithName("RenewLease")
        .Produces<LeaseRenewedDto>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized);

        // The worker's libvmaf logs, delivered before the candidate. Every number is parsed and
        // pooled here by the same code that reads a local measurement; the worker sends only what
        // ffmpeg wrote. Accepted logs are bound to the hashes the worker declares, and are used
        // only if the candidate it then delivers carries the same hash.
        // One exchange of the per-title quality search: the worker reports what it measured, and
        // is told what to do next. At most four of these happen per job.
        app.MapPost("/api/workers/leases/{leaseId:guid}/quality-probe", async (
            Guid leaseId,
            AdaptiveProbeRequest request,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            IHubContext<JobsHub> hub,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("Optimisarr.Api.Workers.AdaptiveSearch");
            if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused)
            {
                return refused;
            }

            var worker = await WorkerAuth.ResolveAsync(http, db, cancellationToken);
            if (worker is null)
            {
                return WorkerGate.Unauthenticated();
            }

            var lease = await db.JobLeases
                .Include(l => l.Job)
                .ThenInclude(job => job!.MediaFile)
                .ThenInclude(media => media!.Library)
                .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken);
            if (lease is null)
            {
                return ApiErrors.NotFound("worker.lease.notFound", $"No lease with id {leaseId}.");
            }

            if (lease.WorkerId != worker.Id)
            {
                return Results.Json(
                    new ApiError("worker.lease.notHolder", "That lease belongs to another worker."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (lease.ToDomain().StateAt(DateTimeOffset.UtcNow) != LeaseState.Held)
            {
                // The search dies with the lease. Half a search proves nothing on its own, and the
                // evidence is bound to the encoder that produced it, so the next holder starts over.
                return ApiErrors.Conflict("worker.lease.notHeld", "That lease is no longer held.");
            }

            if (lease.AdaptiveAskedQuality is not { } asked)
            {
                return ApiErrors.Conflict("worker.search.notRequested",
                    "This lease was not asked to search for a quality.");
            }

            // The search's own contract, not the one the finished candidate will be verified
            // against: a sample is a clip judged from its own first frame, while the final
            // measurement cuts windows out of a whole file.
            var contract = lease.AdaptiveContractJson is { } contractJson
                ? JsonSerializer.Deserialize<RemoteQualityContract>(contractJson, EvidenceJson)
                : null;
            if (contract is null)
            {
                return ApiErrors.Conflict("worker.search.notRequested",
                    "This lease asked for no quality search, so no measurement can be reported.");
            }

            // Judged and centred exactly as a local search would be. Both facts come from the
            // job's own work rather than being reconstructed here, because an approximate policy
            // would leave out the catastrophic floor and a different baseline would bracket around
            // a different number.
            if (await dispatcher.GetSearchContextAsync(lease.JobId, worker.ToCapabilities(), cancellationToken)
                is not var (policy, baseline, bypassSizePreflight))
            {
                return ApiErrors.Conflict("worker.search.notRequested",
                    "This job can no longer be read, so its search cannot continue.");
            }

            var prior = lease.AdaptiveProbesJson is { } probesJson
                ? JsonSerializer.Deserialize<List<AdaptiveQualityProbe>>(probesJson, EvidenceJson) ?? []
                : [];

            var progress = AdaptiveSearchCoordinator.Advance(
                baseline, prior, asked, 
                new AdaptiveSearchReport(
                    request.Quality, request.EncodedBytes, request.Logs ?? [], request.WindowEncodedBytes),
                contract,
                policy);
            if (progress is null)
            {
                return ApiErrors.BadRequest("worker.search.reportInvalid",
                    "That report measured a quality this lease did not ask for, or its logs carry no usable score.");
            }

            lease.AdaptiveProbesJson = JsonSerializer.Serialize(progress.Probes, EvidenceJson);

            // Worded as the local search words it, because the two are the same search and a
            // reader should not have to know which machine ran it to read the outcome.
            var probe = progress.Probes.Last();
            logger.LogInformation(
                "Job {JobId}: adaptive quality candidate {Quality} {Outcome} the VMAF target on {Worker} with {EncodedBytes} encoded video bytes ({Scores})",
                lease.JobId,
                probe.Quality,
                probe.MeetsTarget ? "met" : "missed",
                worker.Name,
                probe.EncodedBytes,
                AdaptiveProbeReport.Describe(probe, policy));

            // Measured once per search, on this machine's copy of the source, then kept with the
            // search's contract so later candidates reuse it. Not at all when nothing would be
            // judged by it: no size gate, or an operator already chose to encode anyway.
            var sizeForecast = contract.SizeForecast
                ?? (lease.MaxCandidateBytes is null || bypassSizePreflight
                    ? null
                    : await dispatcher.MeasureSizeForecastBasisAsync(
                        lease.JobId, worker.ToCapabilities(), cancellationToken));
            var sizeReview = SizePreflight.Review(
                sizeForecast,
                progress.Probes,
                probe,
                progress.Decision,
                lease.MaxCandidateBytes,
                bypassSizePreflight);
            if (sizeReview.ShouldReject && lease.Job is { Status: JobStatus.Leased } heldJob)
            {
                if (!await SizePredictionFailure.RejectWorkerAsync(db, lease, worker.Id,
                    progress.Decision.SelectedQuality, sizeReview.Reason!,
                    JsonSerializer.Serialize(progress.Probes, EvidenceJson), cancellationToken))
                {
                    return ApiErrors.Conflict("worker.lease.notHeld", "That lease is no longer held.");
                }
                logger.LogInformation(
                    "Job {JobId}: worker quality search rejected the full encode on a size prediction; samples were {Ratio:P1} of the source video over the same scenes, projecting {ProjectedBytes} bytes",
                    heldJob.Id, sizeReview.VideoRatio, sizeReview.ProjectedBytes);
                dispatcher.Wake();
                await hub.Clients.All.SendAsync("jobsChanged", cancellationToken);
                return ApiErrors.Conflict("worker.search.predictedSize", sizeReview.Reason!);
            }

            if (progress.Decision.Complete)
            {
                QueueDispatcher.LogSizeForecast(logger, lease.JobId, sizeReview);
                lease.AdaptiveAskedQuality = null;
                // Recorded on the job, exactly as a local search records it. Without this the
                // server would not know what the worker is encoding at: the value would exist only
                // in the reply the worker acted on, so a recovery retry would start from nothing
                // and the queue would show no chosen quality at all.
                if (lease.Job is { } searched)
                {
                    searched.RecordAdaptiveVideoQuality(progress.Decision.SelectedQuality, searched.VideoEncoder);
                    searched.UpdatedAt = DateTimeOffset.UtcNow;
                }
                await db.SaveChangesAsync(cancellationToken);

                // Rebuilt now the quality exists, for this worker's encoder. The assignment's
                // arguments were fixed before the search and name the library's value.
                var settled = await dispatcher.PrepareRemoteWorkAsync(
                    lease.JobId, worker.ToCapabilities(), cancellationToken,
                    forceStrictVerification: lease.VerificationContractJson is not null, vmafModel: contract.Model);

                lease.VerificationWorkJson = settled.Assignment?.VerificationWorkJson;
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(new AdaptiveProbeDirectionDto(
                    null,
                    progress.Decision.SelectedQuality,
                    progress.Decision.Reason,
                    settled.Assignment?.Arguments));
            }

            // Planned for this worker, so every candidate is measured on the encoder that will do
            // the real encode — which is the whole reason the search travels with the job.
            var next = await dispatcher.PlanAdaptiveStepAsync(
                lease.JobId, progress.Decision.NextQuality!.Value, worker.ToCapabilities(), cancellationToken, contract.Model);
            if (next is null)
            {
                // The search cannot be expressed any further, so it ends where it stands rather
                // than leaving the worker waiting for an instruction that will not come.
                lease.AdaptiveAskedQuality = null;
                if (lease.Job is { } stalled)
                {
                    stalled.RecordAdaptiveVideoQuality(progress.Decision.SelectedQuality, stalled.VideoEncoder);
                    stalled.UpdatedAt = DateTimeOffset.UtcNow;
                }
                await db.SaveChangesAsync(cancellationToken);
                var fallback = await dispatcher.PrepareRemoteWorkAsync(
                    lease.JobId, worker.ToCapabilities(), cancellationToken,
                    forceStrictVerification: lease.VerificationContractJson is not null, vmafModel: contract.Model);
                lease.VerificationWorkJson = fallback.Assignment?.VerificationWorkJson;
                await db.SaveChangesAsync(cancellationToken);
                return Results.Ok(new AdaptiveProbeDirectionDto(
                    null,
                    progress.Decision.SelectedQuality,
                    "No further candidate could be planned; encoding at the selected quality.",
                    fallback.Assignment?.Arguments));
            }

            lease.AdaptiveAskedQuality = next.Quality;
            lease.AdaptiveContractJson = JsonSerializer.Serialize(
                next.Measurement with { SizeForecast = sizeForecast }, EvidenceJson);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Ok(new AdaptiveProbeDirectionDto(
                AdaptiveSearchWire.From(next, policy), null, progress.Decision.Reason));
        })
        .WithName("ReportAdaptiveProbe")
        .Produces<AdaptiveProbeDirectionDto>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/quality", async (
            Guid leaseId,
            QualityEvidenceRequest request,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            JobLogStore logStore,
            CancellationToken cancellationToken) =>
        {
            if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused)
            {
                return refused;
            }

            var worker = await WorkerAuth.ResolveAsync(http, db, cancellationToken);
            if (worker is null)
            {
                return WorkerGate.Unauthenticated();
            }

            var lease = await db.JobLeases
                .Include(l => l.Job)
                .ThenInclude(job => job!.MediaFile)
                .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken);
            if (lease is null)
            {
                return ApiErrors.NotFound("worker.lease.notFound", $"No lease with id {leaseId}.");
            }

            if (lease.WorkerId != worker.Id)
            {
                return Results.Json(
                    new ApiError("worker.lease.notHolder", "That lease belongs to another worker."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var now = DateTimeOffset.UtcNow;
            if (lease.ToDomain().StateAt(now) != LeaseState.Held)
            {
                return ApiErrors.Conflict("worker.lease.notHeld", "That lease is no longer held.");
            }

            var contract = lease.QualityContractJson is { } contractJson
                ? JsonSerializer.Deserialize<RemoteQualityContract>(contractJson, EvidenceJson)
                : null;
            if (contract is null)
            {
                return ApiErrors.Conflict("worker.quality.notRequested",
                    "This lease asked for no quality measurement, so none can be reported.");
            }

            if (request.Logs is null || request.Logs.Count != contract.WindowCount)
            {
                return ApiErrors.BadRequest("worker.quality.windowCount",
                    $"Expected {contract.WindowCount} libvmaf log(s), one per command sent, but received {request.Logs?.Count ?? 0}.");
            }

            var relativePath = lease.Job?.MediaFile?.RelativePath ?? $"job {lease.JobId}";
            if (!string.Equals(lease.Job?.SourceSha256, request.SourceSha256, StringComparison.OrdinalIgnoreCase))
            {
                WorkerProblems.Record(worker,
                    $"Its quality evidence for {WorkerProblems.FileOf(relativePath, lease.JobId)} was measured against a different source and was refused.",
                    now);
                await db.SaveChangesAsync(cancellationToken);
                return ApiErrors.Conflict("worker.quality.sourceMismatch",
                    "That evidence was measured against a different source than this job's.");
            }

            var windows = new List<QualityResult>(contract.WindowCount);
            foreach (var log in request.Logs)
            {
                var parsed = string.IsNullOrWhiteSpace(log) ? null : QualityScoreParser.Parse(log);
                if (parsed is null)
                {
                    return ApiErrors.BadRequest("worker.quality.logInvalid",
                        "A returned log is not a libvmaf JSON log with pooled VMAF metrics.");
                }

                windows.Add(QualityResult.Ok(parsed with { ModelVersion = contract.Model }));
            }

            var pooled = QualityScoreAggregator.Combine(windows, contract.Sampling);
            if (!pooled.Measured || pooled.Scores is null)
            {
                return ApiErrors.BadRequest("worker.quality.logInvalid",
                    pooled.Error ?? "The returned logs produced no usable score.");
            }

            lease.QualityScoresJson = JsonSerializer.Serialize(pooled.Scores, EvidenceJson);
            lease.QualitySourceSha256 = request.SourceSha256;
            lease.QualityCandidateSha256 = request.CandidateSha256;
            await db.SaveChangesAsync(cancellationToken);

            logStore.Append(lease.JobId, new(
                DateTimeOffset.UtcNow, lease.ExecutionAttempt, worker.Name,
                Optimisarr.Core.Logging.JobLogLevel.Info, Optimisarr.Core.Logging.JobLogKind.Result,
                "worker.quality",
                $"{worker.Name} measured VMAF harmonic {pooled.Scores.VmafHarmonicMean:0.0}, min {pooled.Scores.VmafMin:0.0} across {pooled.Scores.FrameCount} frames"));

            return Results.Ok(new QualityEvidenceAcceptedDto(
                lease.Id,
                pooled.Scores.VmafHarmonicMean,
                pooled.Scores.VmafFifthPercentile,
                pooled.Scores.VmafMin,
                pooled.Scores.FrameCount));
        })
        .WithName("ReportQualityEvidence")
        .Produces<QualityEvidenceAcceptedDto>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/size-budget-exceeded", async (
            Guid leaseId,
            SizeBudgetExceededRequest request,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            IHubContext<JobsHub> hub,
            CancellationToken cancellationToken) =>
        {
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Release(workerId, now),
                (stored, job, _) =>
                {
                    var now = DateTimeOffset.UtcNow;
                    stored.SizeBudgetExceededAtBytes = request.ObservedBytes;
                    job.Status = JobStatus.Failed;
                    job.ErrorMessage = $"Size saving: candidate grew to {request.ObservedBytes:n0} bytes, exceeding this attempt's byte budget.";
                    job.FailureCategory = FailureCategory.SizeSaving;
                    job.FinishedAt = now;
                    job.UpdatedAt = now;
                },
                _ => Results.NoContent(),
                validate: stored => stored.MaxCandidateBytes is not { } maximum
                    || request.ObservedBytes <= maximum
                    || stored.Job?.Status != JobStatus.Leased
                        ? Results.BadRequest(new ApiError("worker.sizeBudget.invalid",
                            "This lease has no exceeded candidate-size budget."))
                        : null,
                afterApply: async (context, _, job) =>
                    await QueueDispatcher.ApplyFailureTrackingAsync(context, job, JobStatus.Failed,
                        ImmediateAutoExclusionReason.SizeSaving),
                alreadyHandled: (stored, workerId) =>
                    stored.WorkerId == workerId
                    && stored.State == LeaseState.Released
                    && stored.SizeBudgetExceededAtBytes == request.ObservedBytes
                    && stored.Job?.Status == JobStatus.Failed
                        ? Results.NoContent() : null);
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
            {
                WorkerResultEndpoints.ClearStorageRefusals(leaseId);
                await hub.Clients.All.SendAsync("jobsChanged", cancellationToken);
            }
            return result;
        })
        .WithName("ReportSizeBudgetExceeded")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/size-budget-undershot", async (
            Guid leaseId,
            SizeBudgetUndershotRequest request,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            IHubContext<JobsHub> hub,
            CancellationToken cancellationToken) =>
        {
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Release(workerId, now),
                (stored, job, _) =>
                {
                    var now = DateTimeOffset.UtcNow;
                    stored.SizeBudgetUndershotAtBytes = request.ObservedBytes;
                    job.Status = JobStatus.Failed;
                    job.ErrorMessage = $"Compression ceiling: finished candidate was {request.ObservedBytes:n0} bytes, below the {stored.MinCandidateBytes:n0}-byte floor.";
                    job.FailureCategory = FailureCategory.SizeSaving;
                    job.FinishedAt = now;
                    job.UpdatedAt = now;
                },
                _ => Results.NoContent(),
                validate: stored => stored.MinCandidateBytes is not { } minimum
                    || request.ObservedBytes >= minimum
                    || request.ObservedBytes < 0
                    || stored.Job?.Status != JobStatus.Leased
                        ? Results.BadRequest(new ApiError("worker.sizeBudget.invalid",
                            "This lease has no undershot candidate-size floor."))
                        : null,
                afterApply: async (context, _, job) =>
                    await QueueDispatcher.ApplyFailureTrackingAsync(context, job, JobStatus.Failed,
                        ImmediateAutoExclusionReason.SizeSaving),
                alreadyHandled: (stored, workerId) =>
                    stored.WorkerId == workerId
                    && stored.State == LeaseState.Released
                    && stored.SizeBudgetUndershotAtBytes == request.ObservedBytes
                    && stored.Job?.Status == JobStatus.Failed
                        ? Results.NoContent() : null);
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
            {
                WorkerResultEndpoints.ClearStorageRefusals(leaseId);
                await hub.Clients.All.SendAsync("jobsChanged", cancellationToken);
            }
            return result;
        })
        .WithName("ReportSizeBudgetUndershot")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/capacity-unavailable", async (
            Guid leaseId,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            FileOperationClaims claims,
            IHostEnvironment environment,
            QueueDispatcher dispatcher,
            WorkerUploadOptions uploadOptions,
            CancellationToken cancellationToken) =>
        {
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Release(workerId, now),
                (stored, job, _) =>
                {
                    stored.EndReason = LeaseEndReason.CapacityUnavailable;
                    if (job.Status == JobStatus.Leased) job.Status = JobStatus.Queued;
                },
                _ => Results.NoContent(),
                alreadyHandled: (stored, workerId) => stored.WorkerId == workerId
                    && stored.State == LeaseState.Released && stored.EndReason == LeaseEndReason.CapacityUnavailable
                        ? Results.NoContent() : null);
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
            {
                WorkerResultEndpoints.ClearStorageRefusals(leaseId);
                await WorkerResultEndpoints.TryCleanupReleasedStagingAsync(
                    db, claims, environment, leaseId, cancellationToken,
                    dispatcher.IsWorkDirectoryReserved,
                    uploadOptions.ReleaseCleanupLockTimeout);
            }
            return result;
        })
        .WithName("ReportWorkerCapacityUnavailable")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/interrupted", async (
            Guid leaseId,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Release(workerId, now),
                (stored, job, _) =>
                {
                    stored.EndReason = LeaseEndReason.WorkerInterrupted;
                    if (job.Status == JobStatus.Leased) job.Status = JobStatus.Queued;
                },
                _ => Results.NoContent(),
                alreadyHandled: (stored, workerId) => stored.WorkerId == workerId
                    && stored.State == LeaseState.Released && stored.EndReason == LeaseEndReason.WorkerInterrupted
                        ? Results.NoContent() : null);
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
            {
                WorkerResultEndpoints.ClearStorageRefusals(leaseId);
            }
            return result;
        })
        .WithName("ReportWorkerInterrupted")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/workers/leases/{leaseId:guid}/release", async (
            Guid leaseId,
            HttpRequest http,
            SettingsStore settings,
            OptimisarrDbContext db,
            FileOperationClaims claims,
            IHostEnvironment environment,
            QueueDispatcher dispatcher,
            WorkerUploadOptions uploadOptions,
            CancellationToken cancellationToken) =>
        {
            var result = await MutateLeaseAsync(leaseId, http, settings, db, cancellationToken,
                (lease, workerId, now) => lease.Release(workerId, now),
                (_, _, _) => { },
                _ => Results.NoContent(),
                afterApply: async (db, lease, job) =>
                {
                    // Requeue unfinished work, but preserve cancellation if it won while the
                    // worker was stopping its child process. Release still frees lease capacity.
                    // A late repeat of an earlier release must not take the job back from the
                    // worker that has claimed it since, nor be recorded against its attempt.
                    if (job.Status != JobStatus.Leased
                        || await db.JobLeases.AnyAsync(other => other.JobId == job.Id && other.Id != lease.Id
                            && other.State == LeaseState.Held, cancellationToken))
                    {
                        return;
                    }

                    job.Status = JobStatus.Queued;
                    // Read only now, after the worker has been authenticated and its lease released.
                    // Older workers send no body, or an empty object. A newer one says what went wrong.
                    if (WorkerHandbackFailure.Normalise((await ReadReleaseAsync(http, cancellationToken))?.Failure)
                        is not { } failure)
                    {
                        return;
                    }

                    var workerName = await db.Workers.AsNoTracking().Where(w => w.Id == lease.WorkerId)
                        .Select(w => w.Name).FirstOrDefaultAsync(cancellationToken);
                    WorkerHandback.Record(job, lease, workerName, failure, DateTimeOffset.UtcNow);
                });
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status204NoContent })
            {
                WorkerResultEndpoints.ClearStorageRefusals(leaseId);
                await WorkerResultEndpoints.TryCleanupReleasedStagingAsync(
                    db, claims, environment, leaseId, cancellationToken,
                    dispatcher.IsWorkDirectoryReserved,
                    uploadOptions.ReleaseCleanupLockTimeout);
            }
            return result;
        })
        // A report is a few kilobytes and is cut to 8,000 characters; nothing larger is read.
        .WithMetadata(new RequestSizeLimitAttribute(64 * 1024))
        .WithName("ReleaseLease")
        // Declared like the other worker routes: this is outside admin-token protection, so the
        // document transformer will not add the 401 that an unknown or revoked credential returns.
        .Produces<ApiError>(StatusCodes.Status401Unauthorized);
    }

    private sealed record ReleaseRequest(string? Failure);

    private static async Task<ReleaseRequest?> ReadReleaseAsync(HttpRequest http, CancellationToken cancellationToken)
    {
        if (http.ContentLength is 0 || !http.HasJsonContentType())
        {
            return null;
        }

        // A report the server cannot read, malformed or in an unsupported charset, is a plain release.
        try
        {
            return await http.ReadFromJsonAsync<ReleaseRequest>(cancellationToken);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException
            or NotSupportedException or System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// The shared shape of renew and release: authenticate, load, run the domain state machine, and
    /// persist only if it accepted. Keeping one path means neither operation can skip the ownership
    /// check or forget to re-derive expiry.
    /// </summary>
    private static async Task<IResult> MutateLeaseAsync(
        Guid leaseId,
        HttpRequest http,
        SettingsStore settings,
        OptimisarrDbContext db,
        CancellationToken cancellationToken,
        Func<WorkerLease, int, DateTimeOffset, LeaseResult> operation,
        Action<JobLease, Job, LeaseOutcome> applyToJob,
        Func<WorkerLease, IResult> success,
        // Runs only once the lease operation has succeeded, so a refused or lapsed renewal records
        // nothing about the machine that sent it.
        Action<Worker>? applyToWorker = null,
        Func<JobLease, IResult?>? validate = null,
        Func<OptimisarrDbContext, JobLease, Job, Task>? afterApply = null,
        Func<JobLease, int, IResult?>? alreadyHandled = null)
    {
        if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused)
        {
            return refused;
        }

        var worker = await WorkerAuth.ResolveAsync(http, db, cancellationToken);
        if (worker is null)
        {
            return WorkerGate.Unauthenticated();
        }

        // Serialize lease mutation with cancellation; a late renewal must never restore Held.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var stored = await db.JobLeases
            .Include(lease => lease.Job)
            .ThenInclude(job => job!.MediaFile)
            .FirstOrDefaultAsync(lease => lease.Id == leaseId, cancellationToken);

        if (stored is null)
        {
            return ApiErrors.NotFound("worker.lease.notFound", $"No lease with id {leaseId}.");
        }

        if (alreadyHandled?.Invoke(stored, worker.Id) is { } repeated)
        {
            return repeated;
        }

        var now = DateTimeOffset.UtcNow;
        var result = operation(stored.ToDomain(), worker.Id, now);

        switch (result.Outcome)
        {
            case LeaseOutcome.NotHolder:
                // Deliberately 403 rather than 404: the lease exists, this worker simply does not
                // hold it. Pretending it is missing would make a genuine bug harder to diagnose.
                return Results.Json(
                    new ApiError("worker.lease.notHolder", "That lease belongs to another worker."),
                    statusCode: StatusCodes.Status403Forbidden);

            case LeaseOutcome.Expired:
                return ApiErrors.Conflict("worker.lease.expired",
                    "That lease has expired and the job may have been reassigned.");

            case LeaseOutcome.NotHeld:
                return ApiErrors.Conflict("worker.lease.notHeld", "That lease is no longer held.");
        }

        if (validate?.Invoke(stored) is { } invalid)
        {
            return invalid;
        }

        if (result.Outcome == LeaseOutcome.Renewed && stored.Job?.Status != JobStatus.Leased)
        {
            // Also repair held leases left behind by older servers when their job ended.
            stored.State = LeaseState.Released;
            stored.EndedAt ??= now;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return ApiErrors.Conflict("worker.lease.notHeld", "That job no longer accepts worker results.");
        }

        stored.Apply(result.Lease, now);
        if (stored.Job is not null)
        {
            applyToJob(stored, stored.Job, result.Outcome);
            if (afterApply is not null) await afterApply(db, stored, stored.Job);
        }
        // The authenticated worker, not `stored.Worker`: that navigation is not included by the
        // query above, so reaching through it would have compiled, run, and silently recorded
        // nothing at all.
        applyToWorker?.Invoke(worker);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return success(result.Lease);
    }

    /// <summary>
    /// Returns jobs whose holders went silent. Run whenever a worker asks for work, so recovery
    /// needs no background sweeper — the queue heals on the next thing that would have used it.
    /// </summary>
    private static async Task ReclaimExpiredAsync(
        OptimisarrDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // The state filter runs in the database; the expiry comparison does not. SQLite cannot
        // order or compare a DateTimeOffset, which is the same reason the job date filters evaluate
        // in memory. Held leases are few, so pulling them and filtering here is cheap.
        var held = await db.JobLeases
            .Include(lease => lease.Job)
            .ThenInclude(job => job!.MediaFile)
            .Include(lease => lease.Worker)
            .Where(lease => lease.State == LeaseState.Held)
            .ToListAsync(cancellationToken);

        var lapsed = held.Where(lease => lease.ExpiresAt <= now).ToList();

        if (lapsed.Count == 0)
        {
            return;
        }

        foreach (var lease in lapsed)
        {
            lease.State = LeaseState.Expired;
            lease.EndedAt ??= now;

            // The worker may never learn its lease lapsed — it went quiet, which is the whole
            // reason — so the operator is told instead, on the worker's own card.
            if (lease.Worker is { } holder)
            {
                WorkerProblems.Record(holder, WorkerProblems.WentQuiet(lease.Job?.MediaFile?.RelativePath, lease.JobId), now);
            }

            // Only a job still sitting in Leased is ours to hand back. One that moved on — because
            // an operator cancelled it, say — must not be dragged back onto the queue.
            if (lease.Job is { Status: JobStatus.Leased } job)
            {
                job.Status = JobStatus.Queued;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The refusals that need nothing beyond the loaded rows: video and audio re-encodes are offered,
    /// the library permits remote placement, and the worker must prove an
    /// encoder for the target codec. Mirrors <see cref="QueueDispatcher.PrepareRemoteWorkAsync"/>,
    /// which remains the authority.
    /// </summary>
    private static bool PlausiblyOfferable(
        Job job, WorkerCapabilities capabilities, EncoderMode encoderMode, SuperResolutionRequirement? superResolution)
    {
        var media = job.MediaFile!;
        var library = media.Library;
        if (job.Type != JobType.Normal && media.MediaKind != MediaKind.Video) return false;
        // A worker without the matching proof must never see an upscaling job: at best it would hand
        // back an ordinary source-sized encode.
        if (superResolution is not null
            && (capabilities.ProtocolVersion < WorkerProtocol.SuperResolutionVersion
                || capabilities.SuperResolution?.Supports(superResolution) != true))
        {
            return false;
        }
        if (library is not null
            && (!WorkPlacementPolicy.MayRunOnWorker(library.WorkPlacement)
                || VideoFieldOrder.Deinterlaces(library.DeinterlaceVideo, media.FieldOrder)
                || NoiseReductionFilter.KeepsOnServer(library.NoiseReduction, media.MediaKind)
                || AudioTarget.KeepsOnServer(library.AudioTargetCodec, media.MediaKind)))
        {
            return false;
        }

        // A job whose per-title quality is still unchosen used to be refused here, because the
        // search could only run on the server. It now travels with the job, so this is no longer a
        // reason to keep the work local. Whether a search can actually be expressed as commands
        // needs the source's picture and duration, which this cheap pre-filter does not load —
        // PrepareRemoteWorkAsync decides that, and refuses the job there if it cannot.

        var rules = RulesFor(job);
        if (media.MediaKind == MediaKind.Image)
            return library?.AdaptiveImageQuality == true && capabilities.ProtocolVersion >= WorkerProtocol.PerceptualQualityVersion
                && capabilities.Perceptual?.ImageMetadataSupported == true && capabilities.Perceptual.ImageMetricRevision == ImagePerceptualResultParser.Revision
                && (capabilities.Perceptual.ImageEncoders ?? []).Contains(ImageTarget.Resolve(rules.TargetImageFormat).Encoder, StringComparer.OrdinalIgnoreCase);
        if (media.MediaKind == MediaKind.Audio)
            return capabilities.ProtocolVersion >= 6 && AudioTarget.IsSupportedTarget(rules.TargetAudioCodec) && capabilities.AudioEncoders.Contains(
                AudioTarget.Resolve(rules.TargetAudioCodec).Encoder, StringComparer.OrdinalIgnoreCase);
        return SelectVideoEncoder(job, rules, capabilities, encoderMode, superResolution)?.Succeeded == true;
    }

    private static EncoderSelection? SelectVideoEncoder(Job job, RuleSettings rules, WorkerCapabilities capabilities,
        EncoderMode encoderMode, SuperResolutionRequirement? superResolution) =>
        rules.TargetVideoCodec is not { } targetCodec ? null
        : superResolution is not null
            ? WorkerEncoderCatalogue.SelectForSuperResolution(
                targetCodec, encoderMode, capabilities.VideoEncoders, capabilities.ProtocolVersion)
            : WorkerEncoderCatalogue.Select(
                targetCodec,
                encoderMode,
                capabilities.VideoEncoders,
                capabilities.ProtocolVersion,
                avoidIntelQsv: job.AvoidIntelQsv);

    private static bool NeedsSvtAv1VarianceBoost(
        Job job, WorkerCapabilities capabilities, EncoderMode encoderMode, SuperResolutionRequirement? superResolution)
    {
        if (job.MediaFile is not { MediaKind: MediaKind.Video })
        {
            return false;
        }
        var rules = RulesFor(job);
        var encoder = SelectVideoEncoder(job, rules, capabilities, encoderMode, superResolution)?.EncoderName;
        return EncoderTuningPolicy.Resolve(encoder, rules.EncoderTuning).Contains(EncoderTuningPolicy.SvtAv1VarianceBoost);
    }

    private static RuleSettings RulesFor(Job job) =>
        job.Type == JobType.Calibration && job.RequestedRuleProfile is { } profile
            ? LibraryRuleResolution.ResolveVideoPreset(job.MediaFile!.Library!, profile)
            : LibraryRuleResolution.Resolve(job.MediaFile!.Library);

    private static SuperResolutionRequirement? SuperResolutionNeed(Job job, SuperResolutionOptions server) =>
        job.MediaFile is { Library: { } library } media
            ? QueueDispatcher.SuperResolutionNeed(server, library.SuperResolutionEnabled, library.SuperResolutionEngine,
                library.SuperResolutionModel, library.SuperResolutionScale, media.MediaKind, replaceBound: job.Type == JobType.Normal)
            : null;

    private static async Task<long> ComputeCommittedStagingBytesAsync(
        OptimisarrDbContext db,
        CancellationToken cancellationToken)
    {
        var heldLeases = await db.JobLeases
            .AsNoTracking()
            .Where(lease => lease.State == LeaseState.Held)
            .Select(lease => new
            {
                lease.MaxCandidateBytes,
                // Only an upscaling lease needs its frozen plan read back, for the scale.
                UpscalingWorkJson = lease.Job != null && lease.Job.SuperResolutionApplied ? lease.VerificationWorkJson : null,
                JobSourceBytes = lease.Job != null ? lease.Job.SourceSizeBytes : null,
                MediaSizeBytes = lease.Job != null && lease.Job.MediaFile != null ? lease.Job.MediaFile.SizeBytes : 0L,
                lease.ResultUploadPath,
                lease.ResultUploadSealedBytes
            })
            .ToListAsync(cancellationToken);

        long committed = 0;
        foreach (var lease in heldLeases)
        {
            var sourceBytes = lease.JobSourceBytes is > 0 ? lease.JobSourceBytes.Value : lease.MediaSizeBytes;
            var estimatedTotal = lease.UpscalingWorkJson is { } work && WorkerResultEndpoints.SuperResolutionScale(work) is { } scale
                ? CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(sourceBytes, scale)
                : lease.MaxCandidateBytes ?? sourceBytes;
            if (estimatedTotal <= 0) continue;
            var alreadyStaged = lease.ResultUploadSealedBytes ?? WorkerResultEndpoints.SafeStagedBytes(lease.ResultUploadPath);
            var remaining = Math.Max(0L, estimatedTotal - Math.Max(0L, alreadyStaged));
            committed = committed <= long.MaxValue - remaining ? committed + remaining : long.MaxValue;
        }

        return committed;
    }

    private sealed class ClaimHistory
    {
        private int _lastLibraryId = -1;
        public int? LastLibraryId
        {
            get => Volatile.Read(ref _lastLibraryId) is var id && id >= 0 ? id : null;
            set => Volatile.Write(ref _lastLibraryId, value ?? -1);
        }
        private long _lastExplanationTicks;
        private long _lastUnknownSpaceWarnTicks;

        public bool ShouldExplain(DateTimeOffset now)
        {
            var previous = Interlocked.Read(ref _lastExplanationTicks);
            return now.UtcTicks - previous >= TimeSpan.FromMinutes(5).Ticks
                && Interlocked.CompareExchange(ref _lastExplanationTicks, now.UtcTicks, previous) == previous;
        }

        public void ResetExplanation() => Interlocked.Exchange(ref _lastExplanationTicks, 0);

        public bool ShouldWarnUnknownStagingSpace(DateTimeOffset now)
        {
            var previous = Interlocked.Read(ref _lastUnknownSpaceWarnTicks);
            return now.UtcTicks - previous >= TimeSpan.FromMinutes(5).Ticks
                && Interlocked.CompareExchange(ref _lastUnknownSpaceWarnTicks, now.UtcTicks, previous) == previous;
        }
    }

}
