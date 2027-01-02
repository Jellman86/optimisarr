using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Workers;
using Optimisarr.Api.Library;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Queue;

/// <summary>A single job row shaped for the queue UI.</summary>
public sealed record JobDto(
    int Id,
    int MediaFileId,
    int? LibraryId,
    string? RelativePath,
    string Status,
    int Priority,
    double Progress,
    string? ErrorMessage,
    string? EnqueueReason,
    string? FailureCategory,
    string? FfmpegArguments,
    string? VideoEncoder,
    int? RequestedVideoQuality,
    int? EffectiveVideoQuality,
    string? VideoQualityMode,
    int QualityRetryCount,
    string? SuperResolutionRun,
    long? SourceSizeBytes,
    long? OutputSizeBytes,
    bool? VerificationPassed,
    string? VerificationReportJson,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    bool Clearable,
    int ExecutionAttempt,
    string? RetryReason,
    string? AttemptHistoryJson,
    /// <summary>The remote worker holding, or having delivered, this job; null for local work.</summary>
    string? WorkerName = null,
    /// <summary>Where that worker last said it was: Claimed, FetchingSource, Encoding, Delivering. Null unless leased.</summary>
    string? RemoteStage = null,
    /// <summary>A queued job its library's placement keeps off this server until a worker takes it.</summary>
    bool WaitingForWorker = false,
    /// <summary>The current worker assignment supplied a strict verification contract.</summary>
    bool SidecarVerification = false,
    /// <summary>Safe replacement is currently moving this job's verified output into place.</summary>
    bool Finalizing = false,
    /// <summary>Completed search probes while final verification has not produced its own report.</summary>
    string? PerceptualSearchJson = null,
    /// <summary>The audio filter chain the job's command applied, or null when it applied none.</summary>
    string? AppliedAudioFilter = null,
    /// <summary>A temporary local memory/workspace hold; an eligible worker may still claim it.</summary>
    bool WaitingForResources = false,
    /// <summary>Per-soundtrack bitrate search evidence while final verification has not produced its own report.</summary>
    string? SoundtrackSearchJson = null,
    /// <summary>Video, Audio, Image or Unknown, so the original and the output can be compared in the right viewer.</summary>
    string? MediaKind = null,
    /// <summary>When a person accepted this output although its picture-quality score missed the target.</summary>
    DateTimeOffset? AcceptedBelowTargetAt = null,
    /// <summary>For a failed job: whether a person may accept it below target, and the scores that fell short.</summary>
    BelowTargetDto? BelowTarget = null,
    /// <summary>True on single-job detail when a completed save-elsewhere output still exists in its target folder and can be compared against the original.</summary>
    bool SavedElsewhereOutput = false,
    /// <summary>With <see cref="WaitingForWorker"/>: an upscale whose engine, model and scale no available worker has proved.</summary>
    bool WaitingForUpscaler = false);

/// <summary>
/// Whether a failed job's output may be accepted below its picture-quality target. Dry-run is not
/// applied here: the page already locks Replace while it is on, and the server refuses either way.
/// </summary>
public sealed record BelowTargetDto(bool Eligible, string Refusal, IReadOnlyList<BelowTargetShortfallDto> Shortfalls);

public sealed record BelowTargetShortfallDto(string Target, double Score, double Minimum);

public static class JobQueries
{
    private static readonly JsonSerializerOptions VerificationJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Lists jobs ordered highest priority first, then oldest enqueued first, optionally narrowed to
    /// a single <paramref name="status"/>. Thin wrapper over <see cref="QueryAsync"/> for the queue
    /// feed, which wants every matching job (no paging).
    /// </summary>
    public static async Task<IReadOnlyList<JobDto>> ListAsync(
        OptimisarrDbContext db,
        CancellationToken cancellationToken,
        JobStatus? status = null) =>
        (await QueryAsync(db, new JobQuery { Status = status }, cancellationToken)).Items;

    /// <summary>The statuses whose large text fields a light list leaves out.</summary>
    private static readonly JobStatus[] LightStatuses = [JobStatus.Queued, JobStatus.Completed, JobStatus.Cancelled];

    /// <summary>
    /// The statuses a job passes through while work on it is outstanding.
    ///
    /// <see cref="JobStatus.Queued"/> is excluded on purpose: a queued job is waiting for a slot,
    /// not in progress, and on a real library there are thousands of them. Terminal states
    /// (<see cref="JobStatus.Completed"/>, <see cref="JobStatus.Failed"/>,
    /// <see cref="JobStatus.Cancelled"/>) and <see cref="JobStatus.ReadyToReplace"/> — which is
    /// finished work awaiting a decision, not work underway — are excluded for the same reason.
    /// </summary>
    private static readonly JobStatus[] InProgressStatuses =
    [
        JobStatus.Probing,
        JobStatus.Transcoding,
        JobStatus.Verifying,
        JobStatus.Leased,
        JobStatus.AwaitingVerification
    ];

    /// <summary>
    /// Filtered, optionally paged job query for the queue feed and diagnostics. SQL-translatable
    /// filters, date ranges, ordering and paging run in the database. Indexed computed UTC tick
    /// columns preserve exact offset-aware ordering without hydrating report/attempt histories. <see cref="JobQueryResult.Total"/> is the match count
    /// before paging, so a caller can show "page N of M".
    /// </summary>
    public static async Task<JobQueryResult> QueryAsync(
        OptimisarrDbContext db,
        JobQuery filter,
        CancellationToken cancellationToken,
        WorkerAvailability? availability = null,
        TimeProvider? clock = null)
    {
        var query = db.Jobs
            .AsNoTracking()
            // Previews are throwaway settings comparisons, surfaced in their own UI, not the queue.
            .Where(job => job.Type == JobType.Normal);

        if (filter.Live)
        {
            query = query.Where(job => InProgressStatuses.Contains(job.Status));
        }

        if (filter.Status is { } status)
        {
            query = query.Where(job => job.Status == status);
        }
        if (filter.LibraryId is { } libraryId)
        {
            query = query.Where(job => job.LibraryId == libraryId);
        }
        if (filter.Category is { } category)
        {
            query = query.Where(job => job.FailureCategory == category);
        }
        if (filter.Id is { } id)
        {
            query = query.Where(job => job.Id == id);
        }

        if (filter.Since is { } since)
            query = query.Where(job => EF.Property<long>(job, "QueueEffectiveUtcTicks") >= since.UtcTicks);
        if (filter.Until is { } until)
            query = query.Where(job => EF.Property<long>(job, "QueueEffectiveUtcTicks") <= until.UtcTicks);
        var total = await query.CountAsync(cancellationToken);
        query = query.OrderByDescending(job => job.Priority)
            .ThenBy(job => EF.Property<long>(job, "QueueEnqueuedUtcTicks"))
            .ThenBy(job => job.Id);
        if (filter.PageSize > 0)
            query = query.Skip((int)Math.Min(Math.Max((long)filter.Page - 1, 0) * filter.PageSize, int.MaxValue))
                .Take(filter.PageSize);

        var light = filter.Light;
        var jobs = await query
            .Select(job => new JobDto(
                job.Id,
                job.MediaFileId,
                job.LibraryId,
                job.MediaFile != null ? job.MediaFile.RelativePath : null,
                job.Status.ToString(),
                job.Priority,
                job.Progress,
                job.ErrorMessage,
                job.EnqueueReason,
                job.FailureCategory != null ? job.FailureCategory.ToString() : null,
                light && LightStatuses.Contains(job.Status) ? null : job.FfmpegArguments,
                job.VideoEncoder,
                job.RequestedVideoQuality,
                job.EffectiveVideoQuality,
                job.VideoQualityMode,
                job.QualityRetryCount,
                job.SuperResolutionRun,
                job.SourceSizeBytes,
                job.OutputSizeBytes,
                job.VerificationPassed,
                light && LightStatuses.Contains(job.Status) ? null : job.VerificationReportJson,
                job.VerifiedAt,
                job.EnqueuedAt,
                job.StartedAt,
                job.FinishedAt,
                false,
                job.ExecutionAttempt,
                job.RetryReason,
                light && LightStatuses.Contains(job.Status) ? null : job.AttemptHistoryJson,
                // The remote-worker facts are filled in below, once the leases are read.
                null,
                null,
                false,
                false,
                false,
                job.VerificationReportJson == null && !(light && LightStatuses.Contains(job.Status)) ? job.PerceptualSearchJson : null,
                job.AppliedAudioFilter,
                false,
                job.VerificationReportJson == null && !(light && LightStatuses.Contains(job.Status)) ? job.SoundtrackSearchJson : null,
                job.MediaFile != null ? job.MediaFile.MediaKind.ToString() : null,
                job.AcceptedBelowTargetAt,
                null,
                false,
                false))
            .ToListAsync(cancellationToken);

        var pageIds = jobs.Select(job => job.Id).ToArray();
        var liveRollbackJobIds = (await db.Replacements.AsNoTracking()
            .Where(replacement => pageIds.Contains(replacement.JobId) && JobClearing.LiveReplacementStatuses.Contains(replacement.Status))
            .Select(replacement => replacement.JobId).ToListAsync(cancellationToken)).ToHashSet();
        var remote = await RemoteFactsAsync(db, jobs, cancellationToken);
        var waiting = await WaitingForWorkerAsync(db, jobs, availability, clock ?? TimeProvider.System, cancellationToken);
        var belowTarget = await BelowTargetAsync(db, jobs, cancellationToken);
        var savedElsewhere = filter.Id is not null
            ? await SavedElsewhereOutputsAsync(db, jobs, cancellationToken)
            : [];

        var ordered = jobs
            .Select(job => job with
            {
                Clearable = JobClearing.IsClearable(
                    new Job { Id = job.Id, Status = Enum.Parse<JobStatus>(job.Status) },
                    liveRollbackJobIds),
                WorkerName = remote.GetValueOrDefault(job.Id).WorkerName,
                RemoteStage = remote.GetValueOrDefault(job.Id).Stage,
                WaitingForWorker = waiting.ContainsKey(job.Id),
                WaitingForUpscaler = waiting.GetValueOrDefault(job.Id),
                SidecarVerification = remote.GetValueOrDefault(job.Id).SidecarVerification,
                BelowTarget = belowTarget.GetValueOrDefault(job.Id),
                SavedElsewhereOutput = savedElsewhere.Contains(job.Id),
            })
            .ToList();

        return new JobQueryResult(ordered, total);
    }

    private static async Task<HashSet<int>> SavedElsewhereOutputsAsync(
        OptimisarrDbContext db, IReadOnlyList<JobDto> jobs, CancellationToken cancellationToken)
    {
        var completedIds = jobs
            .Where(job => job.Status == nameof(JobStatus.Completed) && job.VerificationPassed == true)
            .Select(job => job.Id).ToArray();
        if (completedIds.Length == 0) return [];
        var candidates = await db.Jobs.AsNoTracking()
            .Where(job => completedIds.Contains(job.Id)
                && job.WorkOutputPath != null
                && job.MediaFile != null
                && job.MediaFile.Library != null
                && job.MediaFile.Library.MoveOnComplete
                && job.MediaFile.Library.TargetFolder != null)
            .Select(job => new { job.Id, OutputPath = job.WorkOutputPath!, TargetFolder = job.MediaFile!.Library!.TargetFolder! })
            .ToListAsync(cancellationToken);
        return candidates
            .Where(item => LibraryPathSafety.IsSafeFile(item.OutputPath, item.TargetFolder))
            .Select(item => item.Id)
            .ToHashSet();
    }

    /// <summary>
    /// The accept-below-target decision for each failed job on the page whose only failed check is
    /// picture quality. Other jobs carry none, so the page offers nothing it would then refuse.
    /// </summary>
    private static async Task<Dictionary<int, BelowTargetDto>> BelowTargetAsync(
        OptimisarrDbContext db, IReadOnlyList<JobDto> jobs, CancellationToken cancellationToken)
    {
        var failedIds = jobs.Where(job => job.Status == nameof(JobStatus.Failed) && job.VerificationReportJson != null)
            .Select(job => job.Id).ToList();
        if (failedIds.Count == 0) return [];
        // Only the fields the rule reads: this runs on every queue poll, and a failed job's log can be large.
        var failed = await db.Jobs.AsNoTracking()
            .Where(job => failedIds.Contains(job.Id) && job.MediaFile != null)
            .Select(job => new
            {
                Job = new Job
                {
                    Id = job.Id, Type = job.Type, Status = job.Status, SuperResolutionApplied = job.SuperResolutionApplied,
                    VerifiedSourceSha256 = job.VerifiedSourceSha256, VerifiedOutputSha256 = job.VerifiedOutputSha256,
                    WorkOutputPath = job.WorkOutputPath, VerificationReportJson = job.VerificationReportJson,
                },
                job.MediaFile!.MediaKind,
                SavesElsewhere = job.MediaFile.Library != null && job.MediaFile.Library.MoveOnComplete,
            })
            .ToListAsync(cancellationToken);
        var decisions = new Dictionary<int, BelowTargetDto>();
        foreach (var (job, kind, savesElsewhere) in failed.Select(row => (row.Job, row.MediaKind, row.SavesElsewhere)))
        {
            var decision = BelowTargetEligibility.Decide(job, kind, savesElsewhere, dryRun: false);
            if (decision.Shortfalls.Count == 0) continue;
            decisions[job.Id] = new BelowTargetDto(decision.Eligible, decision.Refusal.ToString(),
                [.. decision.Shortfalls.Select(s => new BelowTargetShortfallDto(s.Target.ToString(), s.Score, s.Minimum))]);
        }
        return decisions;
    }

    /// <summary>
    /// Which worker a remote job is on, or came back from, and where it said it was. Only the
    /// statuses a lease can put a job in are looked up, so a large local-only queue costs nothing
    /// here. The latest lease wins: a job reclaimed from a vanished worker and taken by another
    /// names the one that actually holds it.
    /// </summary>
    private static async Task<Dictionary<int, (string? WorkerName, string? Stage, bool SidecarVerification)>> RemoteFactsAsync(
        OptimisarrDbContext db,
        IReadOnlyList<JobDto> jobs,
        CancellationToken cancellationToken)
    {
        var remoteIds = jobs
            .Where(job => job.Status is nameof(JobStatus.Leased) or nameof(JobStatus.AwaitingVerification)
                or nameof(JobStatus.Verifying) or nameof(JobStatus.ReadyToReplace) or nameof(JobStatus.Completed)
                or nameof(JobStatus.Failed))
            .Select(job => job.Id)
            .ToList();
        if (remoteIds.Count == 0)
        {
            return [];
        }

        var leases = await db.JobLeases
            .AsNoTracking()
            .Where(lease => remoteIds.Contains(lease.JobId)
                && (lease.State == LeaseState.Held || lease.State == LeaseState.Completed))
            .Select(lease => new
            {
                lease.JobId,
                lease.AcquiredAt,
                lease.State,
                lease.Stage,
                SidecarVerification = lease.VerificationContractJson != null,
                WorkerName = lease.Worker != null ? lease.Worker.Name : null,
            })
            .ToListAsync(cancellationToken);

        var startedAt = jobs.ToDictionary(job => job.Id, job => job.StartedAt);
        return leases
            // A completed lease belongs to the current attempt only if it was acquired when
            // that attempt began. Otherwise a later local retry would be labelled with an older
            // worker even though its encoder and verification are this server's.
            .Where(lease => startedAt[lease.JobId] is not { } start
                || lease.AcquiredAt >= start.AddSeconds(-1))
            .GroupBy(lease => lease.JobId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var latest = group.OrderByDescending(lease => lease.AcquiredAt).First();
                    // A stage only means something while the lease is held; a delivered job is
                    // back in this server's hands and its row says so through its status.
                    var stage = latest.State == LeaseState.Held ? latest.Stage?.ToString() ?? "Claimed" : null;
                    return (latest.WorkerName, stage, latest.SidecarVerification);
                });
    }

    /// <summary>
    /// The queued jobs this server is holding back for a worker, judged by the same rule the
    /// dispatcher applies, so a row never says "waiting for a worker" for a job the dispatcher
    /// would start or whose library window is closed. Each value is true when it is an upscale
    /// that no available worker has proved it can do.
    /// </summary>
    private static async Task<Dictionary<int, bool>> WaitingForWorkerAsync(
        OptimisarrDbContext db,
        IReadOnlyList<JobDto> jobs,
        WorkerAvailability? availability,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (availability is not { RemoteWorkersOn: true })
        {
            return [];
        }

        var queued = jobs.Where(job => job.Status == nameof(JobStatus.Queued) && job.LibraryId is not null).ToList();
        if (queued.Count == 0)
        {
            return [];
        }

        var libraries = await db.Libraries
            .AsNoTracking()
            .Select(library => new { library.Id, library.WorkPlacement, library.SuperResolutionEnabled, library.SuperResolutionEngine,
                library.SuperResolutionModel, library.SuperResolutionScale, library.DeinterlaceVideo, library.NoiseReduction, library.AudioTargetCodec,
                library.AutoEnqueueEnabled, library.AutoEnqueueWindowStart, library.AutoEnqueueWindowEnd })
            .ToDictionaryAsync(library => library.Id, library => library, cancellationToken);
        var ids = queued.Select(job => job.Id).ToList();
        var facts = await db.Jobs
            .AsNoTracking()
            .Where(job => ids.Contains(job.Id))
            .Select(job => new
            {
                job.Id,
                job.Type,
                Kind = job.MediaFile != null ? job.MediaFile.MediaKind : MediaKind.Unknown,
                FieldOrder = job.MediaFile != null ? job.MediaFile.FieldOrder : null,
            })
            .ToDictionaryAsync(job => job.Id, job => job, cancellationToken);
        var superResolution = await new SettingsStore(db).GetSuperResolutionOptionsAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var nowLocal = LibraryWindows.LocalTimeNow(clock);
        var waiting = new Dictionary<int, bool>();
        foreach (var job in queued)
        {
            if (!libraries.TryGetValue(job.LibraryId!.Value, out var library) || !facts.TryGetValue(job.Id, out var fact))
            {
                continue;
            }

            if (!LibraryWindows.IsJobOpen(
                fact.Type,
                library.AutoEnqueueEnabled,
                library.AutoEnqueueWindowStart,
                library.AutoEnqueueWindowEnd,
                nowLocal))
            {
                continue;
            }

            var need = QueueDispatcher.SuperResolutionNeed(superResolution, library.SuperResolutionEnabled,
                library.SuperResolutionEngine, library.SuperResolutionModel, library.SuperResolutionScale,
                fact.Kind, replaceBound: fact.Type == JobType.Normal);
            var couldTake = availability.CouldTake(need);
            var placement = QueueDispatcher.EffectivePlacement(library.WorkPlacement,
                VideoFieldOrder.Deinterlaces(library.DeinterlaceVideo, fact.FieldOrder)
                || NoiseReductionFilter.KeepsOnServer(library.NoiseReduction, fact.Kind)
                || AudioTarget.KeepsOnServer(library.AudioTargetCodec, fact.Kind));
            if (!WorkPlacementPolicy.MayRunLocally(placement, availability.RemoteWorkersOn, couldTake, job.EnqueuedAt, now))
            {
                waiting[job.Id] = need is not null && !couldTake;
            }
        }

        return waiting;
    }

    private const int FailureSamplesPerCategory = 5;

    /// <summary>
    /// Groups failed jobs by their classified <see cref="FailureCategory"/> with a count and a few
    /// recent samples each, so the diagnostics view can answer "why are jobs failing?" from the API
    /// without re-parsing every error message. Largest group first. Optionally narrowed to one
    /// library.
    /// </summary>
    public static async Task<IReadOnlyList<FailureGroupDto>> SummariseFailuresAsync(
        OptimisarrDbContext db,
        CancellationToken cancellationToken,
        int? libraryId = null)
    {
        var query = db.Jobs
            .AsNoTracking()
            .Where(job => job.Status == JobStatus.Failed);

        if (libraryId is { } id)
        {
            query = query.Where(job => job.LibraryId == id
                || job.MediaFile != null && job.MediaFile.LibraryId == id);
        }

        var failures = await query
            .Select(job => new
            {
                job.Id,
                job.MediaFileId,
                RelativePath = job.MediaFile != null ? job.MediaFile.RelativePath : null,
                job.Type,
                job.ErrorMessage,
                job.FailureCategory,
                job.VerificationReportJson,
                job.FinishedAt
            })
            .ToListAsync(cancellationToken);

        return failures
            // Prefer the category stored when the job failed; fall back to classifying the message for
            // rows that failed before the category was persisted.
            .GroupBy(job => job.FailureCategory ?? FailureClassifier.Classify(job.ErrorMessage))
            .Select(group => new FailureGroupDto(
                group.Key.ToString(),
                FailureClassifier.Describe(group.Key),
                group.Count(),
                group
                    .OrderByDescending(job => job.FinishedAt)
                    .Take(FailureSamplesPerCategory)
                    .Select(job => new FailureSampleDto(
                        job.Id,
                        job.MediaFileId,
                        job.RelativePath,
                        job.Type.ToString(),
                        job.ErrorMessage,
                        ParseFailedVerificationChecks(job.VerificationReportJson)))
                    .ToList()))
            .OrderByDescending(group => group.Count)
            .ToList();
    }

    private static IReadOnlyList<FailureVerificationCheckDto> ParseFailedVerificationChecks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var report = JsonSerializer.Deserialize<VerificationReport>(json, VerificationJsonOptions);
            if (report is null || !report.HasValidStructure()) return [];
            return report.Checks
                .Where(check => check.Outcome == CheckOutcome.Failed)
                .Select(check => new FailureVerificationCheckDto(
                    check.Name,
                    check.Outcome.ToString(),
                    check.Detail))
                .ToList();
        }
        catch (JsonException)
        {
            // Old or partially-written diagnostic JSON must not break the failure summary.
            return [];
        }
    }
}

/// <summary>One failed job shown as evidence under its category in the failure summary.</summary>
public sealed record FailureSampleDto(
    int JobId,
    int MediaFileId,
    string? RelativePath,
    string JobType,
    string? ErrorMessage,
    IReadOnlyList<FailureVerificationCheckDto> VerificationChecks);

/// <summary>A failed verification gate exposed as structured diagnostic evidence.</summary>
public sealed record FailureVerificationCheckDto(string Name, string Outcome, string Detail);

/// <summary>A classified group of failed jobs: a category, its description, a count, and samples.</summary>
public sealed record FailureGroupDto(
    string Category,
    string Description,
    int Count,
    IReadOnlyList<FailureSampleDto> Samples);

/// <summary>
/// Filters and paging for <see cref="JobQueries.QueryAsync"/>. All filters are optional; the date
/// range is matched against a job's finished time (or its enqueued time if it hasn't finished).
/// <see cref="PageSize"/> of 0 disables paging and returns every match.
/// </summary>
public sealed record JobQuery
{
    public JobStatus? Status { get; init; }

    /// <summary>
    /// Restrict to jobs with work outstanding — see <c>JobQueries.InProgressStatuses</c>. Combines
    /// with the other filters rather than replacing them.
    /// </summary>
    public bool Live { get; init; }

    public int? LibraryId { get; init; }
    public FailureCategory? Category { get; init; }
    public DateTimeOffset? Since { get; init; }
    public DateTimeOffset? Until { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; }

    /// <summary>Just this job, for the details of one row.</summary>
    public int? Id { get; init; }

    /// <summary>
    /// Leave out the large text fields (verification report, FFmpeg arguments, attempt history,
    /// search evidence) of waiting, finished and cancelled jobs. The queue lists thousands of those and
    /// shows none of these fields in a row; a row's details read them from <c>GET /api/jobs/{id}</c>.
    /// </summary>
    public bool Light { get; init; }
}

/// <summary>A page of jobs plus the total number of matches before paging.</summary>
public sealed record JobQueryResult(IReadOnlyList<JobDto> Items, int Total);
