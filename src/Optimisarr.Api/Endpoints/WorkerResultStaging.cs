using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Scheduling;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

internal static partial class WorkerResultEndpoints
{
    internal const int UploadBufferBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions WorkJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private enum ChunkReadStatus { Ok, IdleTimedOut, RateTimedOut, PayloadTooLarge }

    private sealed record StorageRefusalState(int Count, DateTimeOffset LastSeenUtc);

    private static readonly ConcurrentDictionary<Guid, StorageRefusalState> StorageRefusals = new();
    private static readonly TimeSpan StorageRefusalStaleWindow = TimeSpan.FromHours(1);

    internal sealed record UploadSnapshot(Guid LeaseId, int JobId, int MediaFileId, int Attempt,
        int LeaseAttempt, int WorkerId, string? SourceHash, string SourcePath, string? WorkOutputPath,
        string? Extension, string StagingPath, string FinalPath, CandidateUploadBudget? Budget = null)
    {
        public static UploadSnapshot Capture(IHostEnvironment environment, Job job, JobLease lease) =>
            new(lease.Id, job.Id, job.MediaFileId, job.ExecutionAttempt, lease.ExecutionAttempt, lease.WorkerId,
                job.SourceSha256, job.MediaFile!.Path, job.WorkOutputPath, lease.OutputExtension,
                StagingPathFor(environment, job, lease), FinalPathFor(environment, job, lease),
                ResolveBudget(job, lease));

        public string Binding => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Contract = 1, LeaseId, JobId, MediaFileId, Attempt, LeaseAttempt, WorkerId, SourceHash, SourcePath, WorkOutputPath, Extension, StagingPath, FinalPath }))).ToLowerInvariant();

        public bool Matches(Job job, JobLease lease) => job.Id == JobId && job.MediaFileId == MediaFileId
            && job.ExecutionAttempt == Attempt && lease.ExecutionAttempt == LeaseAttempt && lease.WorkerId == WorkerId
            && job.SourceSha256 == SourceHash && job.MediaFile!.Path == SourcePath
            && job.WorkOutputPath == WorkOutputPath && lease.OutputExtension == Extension
            && (Budget is null || ResolveBudget(job, lease)?.MaxBytes == Budget.MaxBytes);

        public bool Owns(string path) => path == StagingPath || (path.StartsWith(FinalPath + ".", StringComparison.Ordinal)
            && path.EndsWith(".partial", StringComparison.Ordinal) && path.Length == FinalPath.Length + 41
            && Guid.TryParseExact(path[(FinalPath.Length + 1)..^8], "N", out _));
    }

    internal sealed record UploadState(Guid Generation, string Path, long Bytes);
    internal sealed record UploadStarted(
        IResult? Refusal,
        UploadState? Upload,
        bool BudgetExceeded = false,
        long StagedBytes = 0,
        long? AttemptedBytes = null,
        StagingSpaceDecision? SpaceRefusal = null);
    private sealed record UploadStreamed(
        IResult? Refusal,
        long Bytes,
        string? Hash,
        bool CleanupSingleShot = false,
        bool BudgetExceeded = false,
        long? AttemptedBytes = null,
        StagingSpaceDecision? SpaceRefusal = null);

    internal static CandidateUploadBudget? ResolveBudget(Job job, JobLease lease) =>
        CandidateUploadBudget.Compute(BuildUploadContract(job, lease));

    /// <summary>The scale a lease's frozen work upscales by, or null for ordinary work.</summary>
    internal static int? SuperResolutionScale(string verificationWorkJson)
    {
        try
        {
            return JsonSerializer.Deserialize<QueueDispatcher.JobWork?>(verificationWorkJson, WorkJsonOptions)?.SuperResolution?.Options.Scale;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CandidateUploadContract BuildUploadContract(Job job, JobLease lease)
    {
        var fallbackSourceBytes = ResolveFallbackSourceBytes(job);
        if (!string.IsNullOrWhiteSpace(lease.VerificationWorkJson))
        {
            try
            {
                var work = JsonSerializer.Deserialize<QueueDispatcher.JobWork?>(
                    lease.VerificationWorkJson, WorkJsonOptions);
                if (work is { } frozen)
                {
                    var sourceBytes = frozen.Original.SizeBytes > 0
                        ? frozen.Original.SizeBytes
                        : fallbackSourceBytes;
                    var isRemux = (frozen.Spec.Kind == MediaKind.Video && frozen.Spec.VideoCodec is null)
                        || (frozen.Spec.Kind == MediaKind.Audio
                            && frozen.Spec.AudioTrimOnly?.Method == AudioTrimOnlyMethod.StreamCopy);
                    return new CandidateUploadContract(
                        SourceBytes: sourceBytes,
                        FrozenMaxCandidateBytes: lease.MaxCandidateBytes,
                        RequireSizeReduction: frozen.VerificationPolicy.RequireSizeReduction,
                        IsDisposable: frozen.IsDisposable,
                        Kind: frozen.Spec.Kind,
                        IsRemux: isRemux,
                        MinimumSizeSavingPercent: frozen.VerificationPolicy.MinimumSizeSavingPercent,
                        DurationSeconds: frozen.DurationSeconds ?? frozen.Original.DurationSeconds ?? job.MediaFile?.DurationSeconds,
                        Width: frozen.SourcePicture?.Width ?? job.MediaFile?.Width,
                        Height: frozen.SourcePicture?.Height ?? job.MediaFile?.Height,
                        FrameRate: frozen.VideoFrameRate ?? DeriveFallbackFrameRate(job.MediaFile),
                        SuperResolutionScale: frozen.SuperResolution?.Options.Scale);
                }
            }
            catch (JsonException)
            {
                // Fall back to persisted lease/job/library columns when a legacy snapshot cannot parse.
            }
        }

        var library = job.MediaFile?.Library;
        var kind = job.MediaFile?.MediaKind ?? MediaKind.Video;
        var isDisposable = job.Type is JobType.Preview or JobType.Calibration;
        var requireReduction = lease.MaxCandidateBytes is not null || (library?.RequireSizeReduction ?? true);
        var isRemuxFallback = kind == MediaKind.Video && string.IsNullOrWhiteSpace(job.VideoEncoder);

        return new CandidateUploadContract(
            SourceBytes: fallbackSourceBytes,
            FrozenMaxCandidateBytes: lease.MaxCandidateBytes,
            RequireSizeReduction: requireReduction,
            IsDisposable: isDisposable,
            Kind: kind,
            IsRemux: isRemuxFallback,
            MinimumSizeSavingPercent: library?.MinimumSizeSavingPercent,
            DurationSeconds: job.MediaFile?.DurationSeconds,
            Width: job.MediaFile?.Width,
            Height: job.MediaFile?.Height,
            FrameRate: DeriveFallbackFrameRate(job.MediaFile));
    }

    private static double? DeriveFallbackFrameRate(MediaFile? media)
    {
        if (media is { FrameCount: > 0, DurationSeconds: > 0 }
            && double.IsFinite(media.DurationSeconds.Value))
        {
            var fps = media.FrameCount.Value / media.DurationSeconds.Value;
            if (double.IsFinite(fps) && fps > 0)
            {
                return fps;
            }
        }

        return null;
    }

    private static long ResolveFallbackSourceBytes(Job job)
    {
        if (job.SourceSizeBytes is > 0) return job.SourceSizeBytes.Value;
        if (job.MediaFile?.SizeBytes is > 0) return job.MediaFile.SizeBytes;
        var path = job.MediaFile?.Path;
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Leave zero so CandidateUploadBudget fails closed when source size is unreadable.
            }
        }

        return 0;
    }

    private static IResult UploadChanged() => ApiErrors.Conflict("worker.result.uploadChanged",
        "This upload changed or is sealed for completion. Query its offset or retry completion before sending more bytes.");

    private static IResult OffsetMismatch(long expected, long actual) => Results.Json(
        new ApiError("worker.result.offsetMismatch",
            $"The staged upload holds {actual} bytes, not {expected}; resume from {actual}.", new { bytes = actual }),
        statusCode: StatusCodes.Status409Conflict);

    private static IResult BudgetUnavailable() => ApiErrors.Conflict("worker.result.budgetUnavailable",
        "This lease has no valid source size or upload budget, so its candidate cannot be ingested safely.");

    private static IResult PayloadTooLarge(long maxBytes, long stagedBytes, long? attemptedBytes = null) => Results.Json(
        new ApiError(
            "worker.result.payloadTooLarge",
            $"The candidate upload exceeds this lease's {maxBytes:n0}-byte budget.",
            Details: attemptedBytes is { } attempted
                ? new { maxBytes, bytes = stagedBytes, attemptedBytes = attempted }
                : new { maxBytes, bytes = stagedBytes }),
        statusCode: StatusCodes.Status413PayloadTooLarge);

    private static IResult InsufficientStorage(StagingSpaceDecision space) => Results.Json(
        new ApiError(
            "worker.result.insufficientStorage",
            space.Reason ?? "Staging storage lacks the required free-space reserve for this upload.",
            Details: new
            {
                availableBytes = space.AvailableBytes,
                reserveBytes = space.ReserveBytes,
                incomingBytes = space.IncomingBytes
            }),
        statusCode: StatusCodes.Status507InsufficientStorage);

    private static IResult UploadTimeout(TimeSpan timeout, long stagedBytes, bool rateLimited = false) =>
        rateLimited
            ? Results.Json(
                new ApiError(
                    "worker.result.uploadTimeout",
                    "Upload timed out because request transfer rate dropped below the server minimum.",
                    Details: new { bytes = stagedBytes, reason = "minRequestBodyDataRate" }),
                statusCode: StatusCodes.Status408RequestTimeout)
            : Results.Json(
                new ApiError(
                    "worker.result.uploadTimeout",
                    $"Upload timed out after waiting {timeout.TotalSeconds:0.#} seconds with no data received.",
                    Details: new { bytes = stagedBytes, idleTimeoutSeconds = timeout.TotalSeconds, reason = "idleTimeout" }),
                statusCode: StatusCodes.Status408RequestTimeout);

    internal static void ClearStorageRefusals(Guid leaseId) =>
        StorageRefusals.TryRemove(leaseId, out _);

    private static int RecordStorageRefusal(Guid leaseId, DateTimeOffset now)
    {
        if (StorageRefusals.Count > 256)
        {
            var cutoff = now - StorageRefusalStaleWindow;
            foreach (var pair in StorageRefusals)
            {
                if (pair.Value.LastSeenUtc < cutoff)
                {
                    StorageRefusals.TryRemove(pair.Key, out _);
                }
            }
        }

        return StorageRefusals.AddOrUpdate(
            leaseId,
            _ => new StorageRefusalState(1, now),
            (_, existing) => new StorageRefusalState(existing.Count + 1, now)).Count;
    }

    private static string BudgetExceededProblem(UploadSnapshot snapshot, long maxBytes) =>
        $"Its candidate for {WorkerProblems.FileOf(snapshot.SourcePath, snapshot.JobId)} exceeded this lease's {maxBytes:n0}-byte upload budget and was refused.";

    private static long ReclaimableSingleShotBytes(UploadSnapshot snapshot, JobLease lease) =>
        lease.ResultUploadSealedBytes is null
        && lease.ResultUploadPath is { } previous
        && snapshot.Owns(previous)
            ? StagedBytes(previous)
            : 0;

    private static long? ProbeStagingFreeSpace(
        WorkerUploadOptions options,
        string stagingPath,
        Guid leaseId,
        ILogger? logger,
        ref bool loggedUnknownSpace)
    {
        var probeTarget = Path.GetDirectoryName(stagingPath) ?? stagingPath;
        var available = options.AvailableFreeSpace(probeTarget);
        if (available is null && !loggedUnknownSpace)
        {
            loggedUnknownSpace = true;
            logger?.LogWarning(
                "Staging free space for '{StagingDirectory}' could not be read; skipping free-space reserve check for lease {LeaseId}.",
                probeTarget,
                leaseId);
        }

        return available;
    }

    private static TimeSpan ResolveEffectiveIdleTimeout(WorkerUploadOptions options, CandidateUploadBudget budget)
    {
        if (options.IdleReadTimeout <= TimeSpan.Zero)
        {
            return budget.IdleReadTimeout;
        }

        return options.IdleReadTimeout > CandidateUploadBudget.MaxIdleReadTimeout
            ? CandidateUploadBudget.MaxIdleReadTimeout
            : options.IdleReadTimeout;
    }

    private static void ClearUpload(JobLease lease)
    {
        lease.ResultUploadGeneration = null;
        lease.ResultUploadBinding = null;
        lease.ResultUploadPath = null;
        lease.ResultUploadSealedBytes = null;
    }

    // The network, free-space probe, and full hash are deliberately outside this fence. Closing the
    // file inside the callback keeps buffered writes from escaping the SQLite writer and claims.
    private static async Task<IResult?> WithUploadWriteAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, HttpRequest? http, SettingsStore? settings, string? path,
        Func<JobLease, long, Task<IResult?>> mutate, CancellationToken token)
    {
        await using var write = await db.Database.BeginTransactionAsync(token);
        db.ChangeTracker.Clear();
        var persisted = await db.JobLeases.AsNoTracking().Where(l => l.Id == snapshot.LeaseId)
            .Select(l => new { l.ResultUploadPath, Source = l.Job!.MediaFile!.Path, l.Job.WorkOutputPath })
            .SingleOrDefaultAsync(token);
        using var held = await FileMutationGuard.TryAcquireAsync(db, claims, snapshot.MediaFileId,
            new[] { path, snapshot.StagingPath, snapshot.FinalPath, snapshot.SourcePath, snapshot.WorkOutputPath,
                persisted?.ResultUploadPath, persisted?.Source, persisted?.WorkOutputPath }.OfType<string>().ToArray(), token);
        if (held is null) return ApiErrors.Conflict("dedupe.reserved",
            "This file is reserved by another operation. Resolve or finish that operation before delivering it.");
        JobLease lease;
        long minFreeDiskBytes = 0;
        if (http is not null)
        {
            var current = await ResolveHeldLeaseAsync(snapshot.LeaseId, http, settings!, db, token, recordSeen: false);
            if (current.Refusal is { } refusal) return refusal;
            if (!snapshot.Matches(current.Job!, current.Lease!))
                return ApiErrors.Conflict("worker.result.attemptEnded", "This assignment changed during delivery; the candidate was not accepted.");
            lease = current.Lease!;
            minFreeDiskBytes = current.MinFreeDiskBytes;
        }
        else
        {
            var current = await db.JobLeases.SingleOrDefaultAsync(l => l.Id == snapshot.LeaseId, token);
            if (current is null) return UploadChanged();
            lease = current;
        }
        var result = await mutate(lease, minFreeDiskBytes);
        if (result is not null) return result;
        await db.SaveChangesAsync(token);
        await write.CommitAsync(token);
        return null;
    }

    internal static async Task<UploadStarted> StartUploadAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, HttpRequest http, SettingsStore settings, bool singleShot, long offset,
        CancellationToken token, WorkerUploadOptions? uploadOptions = null, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Extension)) return new(ApiErrors.Conflict("worker.result.contractMissing",
            "That lease records no output container, so its candidate cannot be named safely."), null);
        if (string.IsNullOrWhiteSpace(snapshot.SourceHash)) return new(ApiErrors.Conflict("worker.result.evidenceMissing",
            "Fetch this assignment's source before uploading its candidate."), null);
        var options = uploadOptions ?? WorkerUploadOptions.Default;
        var path = singleShot ? snapshot.FinalPath + $".{Guid.NewGuid():N}.partial" : snapshot.StagingPath;
        var loggedUnknownSpace = false;
        // Probe the staging filesystem outside the SQLite write transaction so a slow volume
        // statvfs call cannot stall unrelated control-plane writers.
        var availableBytes = ProbeStagingFreeSpace(options, path, snapshot.LeaseId, logger, ref loggedUnknownSpace);

        UploadState? upload = null;
        var budgetExceeded = false;
        long failedStaged = 0;
        long? failedAttempted = null;
        StagingSpaceDecision? spaceRefusal = null;

        var refusal = await WithUploadWriteAsync(db, claims, snapshot, http, settings, path, async (lease, minFreeDiskBytes) =>
        {
            if (lease.ResultUploadSealedBytes is not null) return UploadChanged();
            if (lease.ResultUploadPath is { } previous && !snapshot.Owns(previous)) return UploadChanged();
            var budget = snapshot.Budget ?? ResolveBudget(lease.Job!, lease);
            if (budget is null) return BudgetUnavailable();
            var declaredLength = http.ContentLength is > 0 ? http.ContentLength.Value : 0;

            if (!singleShot && lease.ResultUploadGeneration is { } generation)
            {
                if (lease.ResultUploadBinding != snapshot.Binding) return UploadChanged();
                if (lease.ResultUploadPath is not { } existing || !File.Exists(existing)) return UploadChanged();
                var bytes = StagedBytes(existing);
                if (bytes != offset) return OffsetMismatch(offset, bytes);
                if (bytes > budget.MaxBytes)
                {
                    budgetExceeded = true;
                    failedStaged = bytes;
                    return PayloadTooLarge(budget.MaxBytes, bytes);
                }
                if (declaredLength > 0 && !CandidateUploadBudget.CanAppend(bytes, declaredLength, budget.MaxBytes))
                {
                    var attempted = bytes <= long.MaxValue - declaredLength ? bytes + declaredLength : long.MaxValue;
                    budgetExceeded = true;
                    failedStaged = bytes;
                    failedAttempted = attempted;
                    return PayloadTooLarge(budget.MaxBytes, bytes, attempted);
                }
                var existingSpace = CandidateUploadBudget.CheckFreeSpace(availableBytes, minFreeDiskBytes, declaredLength);
                if (!existingSpace.Allowed)
                {
                    spaceRefusal = existingSpace;
                    return InsufficientStorage(existingSpace);
                }
                upload = new(generation, existing, bytes);
                return null;
            }
            var staged = singleShot ? 0 : StagedBytes(path);
            if (staged != offset) return OffsetMismatch(offset, staged);
            if (staged > budget.MaxBytes)
            {
                budgetExceeded = true;
                failedStaged = staged;
                return PayloadTooLarge(budget.MaxBytes, staged);
            }
            if (declaredLength > 0 && !CandidateUploadBudget.CanAppend(staged, declaredLength, budget.MaxBytes))
            {
                var attempted = staged <= long.MaxValue - declaredLength ? staged + declaredLength : long.MaxValue;
                budgetExceeded = true;
                failedStaged = staged;
                failedAttempted = attempted;
                return PayloadTooLarge(budget.MaxBytes, staged, attempted);
            }
            // A single-shot retry deletes this lease's own earlier unsealed partial file before
            // writing the new one, so credit those reclaimable bytes against the free-space check.
            var reclaimable = singleShot ? ReclaimableSingleShotBytes(snapshot, lease) : 0;
            var space = CandidateUploadBudget.CheckFreeSpace(availableBytes, minFreeDiskBytes, declaredLength, reclaimable);
            if (!space.Allowed)
            {
                spaceRefusal = space;
                return InsufficientStorage(space);
            }

            if (singleShot && lease.ResultUploadPath is { } old && File.Exists(old)) File.Delete(old);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Legacy resumable staging is adopted without truncation. New single-shot names must
            // never overwrite a prior candidate, including after a retry or filesystem collision.
            await using (var file = new FileStream(path, singleShot ? FileMode.CreateNew : FileMode.OpenOrCreate,
                FileAccess.Write, FileShare.None, 1, useAsync: true)) { }
            lease.ResultUploadGeneration = Guid.NewGuid();
            lease.ResultUploadBinding = snapshot.Binding;
            lease.ResultUploadPath = path;
            lease.ResultUploadSealedBytes = null;
            upload = new(lease.ResultUploadGeneration.Value, path, staged);
            return null;
        }, token);
        return new(refusal, upload, budgetExceeded, failedStaged, failedAttempted, spaceRefusal);
    }

    internal static async Task<IResult?> AppendUploadBufferAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, UploadState upload, HttpRequest http, SettingsStore settings,
        ReadOnlyMemory<byte> buffer, long offset, CancellationToken token, WorkerUploadOptions? uploadOptions = null,
        ILogger? logger = null)
    {
        var loggedUnknownSpace = false;
        var availableBytes = ProbeStagingFreeSpace(uploadOptions ?? WorkerUploadOptions.Default, upload.Path, snapshot.LeaseId, logger, ref loggedUnknownSpace);
        var (refusal, _) = await AppendUploadBufferCoreAsync(db, claims, snapshot, upload, http, settings, buffer, offset, token, availableBytes, singleShot: false);
        return refusal;
    }

    private static async Task<(IResult? Refusal, StagingSpaceDecision? SpaceRefusal)> AppendUploadBufferCoreAsync(
        OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, UploadState upload, HttpRequest http, SettingsStore settings,
        ReadOnlyMemory<byte> buffer, long offset, CancellationToken token, long? availableBytes,
        bool singleShot)
    {
        StagingSpaceDecision? spaceRefusal = null;
        var refusal = await WithUploadWriteAsync(db, claims, snapshot, http, settings, upload.Path, async (lease, minFreeDiskBytes) =>
        {
            if (lease.ResultUploadGeneration != upload.Generation || lease.ResultUploadPath != upload.Path
                || lease.ResultUploadBinding != snapshot.Binding || lease.ResultUploadSealedBytes is not null) return UploadChanged();
            if (buffer.Length > UploadBufferBytes) throw new ArgumentOutOfRangeException(nameof(buffer));
            if (!File.Exists(upload.Path)) return UploadChanged();
            var budget = snapshot.Budget ?? ResolveBudget(lease.Job!, lease);
            if (budget is null) return BudgetUnavailable();
            await using var file = new FileStream(upload.Path, FileMode.Open, FileAccess.Write, FileShare.None, 1, useAsync: true);
            if (file.Length != offset) return OffsetMismatch(offset, file.Length);
            if (!CandidateUploadBudget.CanAppend(file.Length, buffer.Length, budget.MaxBytes))
            {
                var attempted = file.Length <= long.MaxValue - buffer.Length ? file.Length + buffer.Length : long.MaxValue;
                return PayloadTooLarge(budget.MaxBytes, file.Length, attempted);
            }
            var space = CandidateUploadBudget.CheckFreeSpace(availableBytes, minFreeDiskBytes, buffer.Length);
            if (!space.Allowed)
            {
                spaceRefusal = space;
                return InsufficientStorage(space);
            }
            file.Position = offset;
            await file.WriteAsync(buffer, token);
            await file.FlushAsync(token);
            return null;
        }, token);
        // Only resumable uploads keep staged bytes across retries; a single-shot transfer that
        // hits 507 on a later chunk discards its partial file, so clearing here would reset the
        // consecutive-refusal cap on every attempt. Accepted single-shot uploads clear in AcceptAsync.
        if (refusal is null && !singleShot)
        {
            ClearStorageRefusals(snapshot.LeaseId);
        }

        return (refusal, spaceRefusal);
    }

    private static async Task<UploadStreamed> StreamUploadAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, UploadState upload, HttpRequest http, SettingsStore settings,
        bool singleShot, WorkerUploadOptions uploadOptions, ILogger? logger, CancellationToken token)
    {
        if (snapshot.Budget is not { } budget)
        {
            return new(BudgetUnavailable(), upload.Bytes, null);
        }

        var idleTimeout = ResolveEffectiveIdleTimeout(uploadOptions, budget);
        var buffer = new byte[UploadBufferBytes];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var offset = upload.Bytes;
        var loggedUnknownSpace = false;

        while (true)
        {
            if (offset > budget.MaxBytes)
            {
                return new(
                    PayloadTooLarge(budget.MaxBytes, offset),
                    offset,
                    null,
                    CleanupSingleShot: true,
                    BudgetExceeded: true,
                    AttemptedBytes: offset);
            }

            var remaining = budget.MaxBytes - offset;
            // Read at most min(buffer.Length, remaining + 1) so an over-budget stream is rejected
            // on the very first byte past the ceiling without buffering up to 1 MiB first.
            var readLimit = remaining >= buffer.Length
                ? buffer.Length
                : (int)Math.Min(buffer.Length, remaining + 1);
            var (read, readStatus) = await ReadBoundedChunkAsync(
                http.Body, buffer.AsMemory(0, readLimit), idleTimeout, token);

            if (readStatus == ChunkReadStatus.PayloadTooLarge)
            {
                var attempted = offset <= long.MaxValue - Math.Max(1, read) ? offset + Math.Max(1, read) : long.MaxValue;
                return new(
                    PayloadTooLarge(budget.MaxBytes, offset, attempted),
                    offset,
                    null,
                    CleanupSingleShot: true,
                    BudgetExceeded: true,
                    AttemptedBytes: attempted);
            }

            if (readStatus is ChunkReadStatus.IdleTimedOut or ChunkReadStatus.RateTimedOut)
            {
                var rateLimited = readStatus == ChunkReadStatus.RateTimedOut;
                if (read > 0)
                {
                    if (!CandidateUploadBudget.CanAppend(offset, read, budget.MaxBytes))
                    {
                        var attempted = offset <= long.MaxValue - read ? offset + read : long.MaxValue;
                        return new(
                            PayloadTooLarge(budget.MaxBytes, offset, attempted),
                            offset,
                            null,
                            CleanupSingleShot: true,
                            BudgetExceeded: true,
                            AttemptedBytes: attempted);
                    }

                    // Preserve any partial bytes that arrived before the stall on resumable uploads
                    // so the worker can resume from the true received offset rather than re-sending.
                    if (!singleShot)
                    {
                        using var flushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        var flushToken = token.IsCancellationRequested ? flushTimeout.Token : token;
                        // Probe staging free space outside the SQLite write transaction.
                        var flushAvailable = ProbeStagingFreeSpace(uploadOptions, upload.Path, snapshot.LeaseId, logger, ref loggedUnknownSpace);
                        var (flushRefusal, flushSpaceRefusal) = await AppendUploadBufferCoreAsync(db, claims, snapshot, upload, http, settings,
                            buffer.AsMemory(0, read), offset, flushToken, flushAvailable, singleShot: false);
                        if (flushRefusal is not null)
                        {
                            var flushStatus = (flushRefusal as IStatusCodeHttpResult)?.StatusCode;
                            return new(
                                flushRefusal,
                                offset,
                                null,
                                BudgetExceeded: flushStatus == StatusCodes.Status413PayloadTooLarge,
                                AttemptedBytes: offset <= long.MaxValue - read ? offset + read : long.MaxValue,
                                SpaceRefusal: flushSpaceRefusal);
                        }
                        offset += read;
                    }
                }

                return new(UploadTimeout(idleTimeout, offset, rateLimited), offset, null, CleanupSingleShot: true);
            }

            if (read == 0)
            {
                break;
            }

            if (!CandidateUploadBudget.CanAppend(offset, read, budget.MaxBytes))
            {
                var attempted = offset <= long.MaxValue - read ? offset + read : long.MaxValue;
                return new(
                    PayloadTooLarge(budget.MaxBytes, offset, attempted),
                    offset,
                    null,
                    CleanupSingleShot: true,
                    BudgetExceeded: true,
                    AttemptedBytes: attempted);
            }

            // Probe the staging filesystem outside the SQLite write transaction so a slow mount
            // statvfs call cannot stall unrelated control-plane writers.
            var chunkAvailable = ProbeStagingFreeSpace(uploadOptions, upload.Path, snapshot.LeaseId, logger, ref loggedUnknownSpace);
            var (refusal, spaceRefusal) = await AppendUploadBufferCoreAsync(db, claims, snapshot, upload, http, settings,
                buffer.AsMemory(0, read), offset, token, chunkAvailable, singleShot);
            if (refusal is not null)
            {
                var status = (refusal as IStatusCodeHttpResult)?.StatusCode;
                var cleanupSingleShot = status is StatusCodes.Status413PayloadTooLarge
                    or StatusCodes.Status507InsufficientStorage
                    or StatusCodes.Status408RequestTimeout;
                var exceeded = status == StatusCodes.Status413PayloadTooLarge;
                var attempted = exceeded
                    ? (offset <= long.MaxValue - read ? offset + read : long.MaxValue)
                    : (long?)null;
                return new(
                    refusal,
                    offset,
                    null,
                    CleanupSingleShot: cleanupSingleShot,
                    BudgetExceeded: exceeded,
                    AttemptedBytes: attempted,
                    SpaceRefusal: spaceRefusal);
            }

            hash.AppendData(buffer.AsSpan(0, read));
            offset += read;
            // SQLite busy retries can otherwise let a fast local sender repeatedly reacquire the
            // writer. The measured 1 ms gap gives control-plane writers a turn outside all claims.
            await Task.Delay(1, token);
        }

        return new(null, offset, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static async Task<(int BytesRead, ChunkReadStatus Status)> ReadBoundedChunkAsync(
        Stream body,
        Memory<byte> destination,
        TimeSpan idleTimeout,
        CancellationToken requestToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        var total = 0;
        try
        {
            while (total < destination.Length)
            {
                // Reset the idle window before every read so a slow-but-steady stream that keeps
                // making progress never times out; only true inactivity triggers 408.
                idle.CancelAfter(idleTimeout);
                var read = await body.ReadAsync(destination[total..], idle.Token);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return (total, ChunkReadStatus.Ok);
        }
        catch (OperationCanceledException) when (!requestToken.IsCancellationRequested && idle.IsCancellationRequested)
        {
            return (total, ChunkReadStatus.IdleTimedOut);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status408RequestTimeout)
        {
            // Kestrel's MinRequestBodyDataRate aborts stalled reads with a 408 BadHttpRequestException;
            // map it to our structured uploadTimeout response with accurate transfer-rate messaging.
            return (total, ChunkReadStatus.RateTimedOut);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (total, ChunkReadStatus.PayloadTooLarge);
        }
    }

    internal static async Task<UploadStarted> SealUploadAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, HttpRequest http, SettingsStore settings, UploadState? expected, long? bytes, CancellationToken token)
    {
        UploadState? upload = null;
        var budgetExceeded = false;
        long failedStaged = 0;
        var refusal = await WithUploadWriteAsync(db, claims, snapshot, http, settings, expected?.Path, (lease, _) =>
        {
            var path = lease.ResultUploadPath ?? snapshot.StagingPath;
            if (!snapshot.Owns(path)) return Task.FromResult<IResult?>(UploadChanged());
            if (lease.ResultUploadGeneration is not null && lease.ResultUploadBinding != snapshot.Binding)
                return Task.FromResult<IResult?>(UploadChanged());
            if (expected is not null && (lease.ResultUploadGeneration != expected.Generation || path != expected.Path))
                return Task.FromResult<IResult?>(UploadChanged());
            var budget = snapshot.Budget ?? ResolveBudget(lease.Job!, lease);
            if (budget is null) return Task.FromResult<IResult?>(BudgetUnavailable());
            var staged = File.Exists(path) ? StagedBytes(path)
                : lease.ResultUploadSealedBytes is not null && File.Exists(snapshot.FinalPath) ? StagedBytes(snapshot.FinalPath) : -1;
            if (staged < 0) return Task.FromResult<IResult?>(ApiErrors.Conflict("worker.result.nothingStaged",
                "No chunks have been uploaded for this lease, so there is nothing to complete."));
            if (bytes is not null && staged != bytes || lease.ResultUploadSealedBytes is { } sealedBytes && sealedBytes != staged)
                return Task.FromResult<IResult?>(UploadChanged());
            if (staged > budget.MaxBytes)
            {
                budgetExceeded = true;
                failedStaged = staged;
                return Task.FromResult<IResult?>(PayloadTooLarge(budget.MaxBytes, staged));
            }
            lease.ResultUploadGeneration ??= Guid.NewGuid();
            lease.ResultUploadBinding = snapshot.Binding;
            lease.ResultUploadPath = path;
            lease.ResultUploadSealedBytes = staged;
            upload = new(lease.ResultUploadGeneration.Value, path, staged);
            return Task.FromResult<IResult?>(null);
        }, token);
        return new(refusal, upload, budgetExceeded, failedStaged);
    }

    /// <summary>
    /// Makes an over-budget upload terminal in one fenced SQLite transaction: releases the lease,
    /// marks the job failed with a clear reason, cleans up unsealed/unreserved staging without
    /// violating D3b5 dedupe reservations, and broadcasts <c>jobsChanged</c>. Already-deployed
    /// sidecars that retry HTTP 413 will receive <c>409 worker.lease.notHeld</c> and stop cleanly.
    /// A lease with an already-sealed completion (<c>ResultUploadSealedBytes != null</c>) is never
    /// touched and returns <c>409 worker.result.uploadChanged</c> instead.
    /// </summary>
    private static async Task<IResult> TerminateOverBudgetLeaseAsync(
        OptimisarrDbContext db,
        FileOperationClaims claims,
        IHostEnvironment environment,
        UploadSnapshot snapshot,
        HttpRequest http,
        SettingsStore settings,
        IHubContext<JobsHub> hub,
        long maxBytes,
        long stagedBytes,
        long? attemptedBytes,
        CancellationToken cancellationToken,
        Func<string, bool>? isDirectoryReserved = null)
    {
        var notified = false;
        string? prunedPath = null;
        var siblingActive = false;
        using var commitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = cancellationToken.IsCancellationRequested ? commitTimeout.Token : cancellationToken;

        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            db.ChangeTracker.Clear();
            var persisted = await db.JobLeases.AsNoTracking().Where(l => l.Id == snapshot.LeaseId)
                .Select(l => new { l.ResultUploadPath, Source = l.Job!.MediaFile!.Path, l.Job.WorkOutputPath })
                .SingleOrDefaultAsync(token);
            using var held = await FileMutationGuard.TryAcquireAsync(db, claims, snapshot.MediaFileId,
                new[] { snapshot.StagingPath, snapshot.FinalPath, snapshot.SourcePath, snapshot.WorkOutputPath,
                    persisted?.ResultUploadPath, persisted?.Source, persisted?.WorkOutputPath }.OfType<string>().ToArray(), token);

            var current = await ResolveHeldLeaseAsync(snapshot.LeaseId, http, settings, db, token, recordSeen: false);
            if (current.Refusal is null
                && current.Lease is { } currentLease
                && current.Job is { } currentJob
                && current.Worker is { } currentWorker)
            {
                if (currentLease.ResultUploadSealedBytes is not null)
                {
                    // Protect an existing D3b5 sealed completion from being torn down by a late
                    // or stray oversized POST/PATCH request.
                    return UploadChanged();
                }

                var now = DateTimeOffset.UtcNow;
                var release = currentLease.ToDomain().Release(currentWorker.Id, now);
                if (release.Outcome == LeaseOutcome.Released)
                {
                    currentLease.Apply(release.Lease, now);
                    var observed = attemptedBytes ?? stagedBytes;
                    var isSizeSaving = currentLease.MaxCandidateBytes is not null;
                    if (isSizeSaving)
                    {
                        currentLease.SizeBudgetExceededAtBytes = observed;
                        currentJob.FailureCategory = FailureCategory.SizeSaving;
                    }

                    currentJob.Status = JobStatus.Failed;
                    currentJob.ErrorMessage =
                        $"Upload rejected: candidate reached {observed:n0} bytes, exceeding this lease's {maxBytes:n0}-byte upload budget.";
                    currentJob.FinishedAt = now;
                    currentJob.UpdatedAt = now;
                    WorkerProblems.Record(currentWorker, BudgetExceededProblem(snapshot, maxBytes), now);
                    // Track the failure under the standard retry threshold rather than immediate
                    // auto-exclusion: a rogue or buggy worker exceeding the HTTP upload budget must
                    // not permanently exclude a healthy media file from operator retry.
                    await QueueDispatcher.ApplyFailureTrackingAsync(
                        db,
                        currentJob,
                        JobStatus.Failed,
                        ImmediateAutoExclusionReason.None);

                    // Clean up the lease's unsealed partial file only while holding FileMutationGuard,
                    // so active D3b5 dedupe reservations and completion seals are never weakened.
                    if (held is not null
                        && currentLease.ResultUploadSealedBytes is null
                        && currentLease.ResultUploadPath is { } uploadPath
                        && snapshot.Owns(uploadPath)
                        && (!File.Exists(uploadPath) || TryDelete(uploadPath)))
                    {
                        ClearUpload(currentLease);
                        prunedPath = uploadPath;
                    }

                    if (prunedPath is not null)
                    {
                        siblingActive = await HasActiveSiblingWorkAsync(db, currentJob.Id, currentJob.MediaFileId, token);
                    }

                    await db.SaveChangesAsync(token);
                    await transaction.CommitAsync(token);
                    ClearStorageRefusals(snapshot.LeaseId);
                    notified = true;
                }
            }
        }

        if (prunedPath is not null && !siblingActive)
        {
            WorkPaths.PruneEmptyAncestors(WorkPaths.Resolve(environment), prunedPath, isDirectoryReserved);
        }

        if (notified)
        {
            await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
        }

        return PayloadTooLarge(maxBytes, stagedBytes, attemptedBytes);
    }

    /// <summary>
    /// Handles an HTTP 507 staging-space refusal: records the problem on the worker for operator
    /// visibility, and bounds consecutive 507 retries per unsealed lease on the server side so
    /// already-deployed sidecars that retry 507 indefinitely cannot hold a lease and partial
    /// staging forever. Once the cap is reached, the lease is released back to <c>Queued</c> via
    /// <see cref="LeaseEndReason.CapacityUnavailable"/> and unreserved staging is cleaned while
    /// still returning 507 (updated sidecars get idempotent 204 on <c>/capacity-unavailable</c>;
    /// older sidecars immediately receive <c>409 worker.lease.notHeld</c> on their next retry).
    /// Sealed completions are never disturbed.
    /// </summary>
    private static async Task<IResult> HandleInsufficientStorageAsync(
        OptimisarrDbContext db,
        FileOperationClaims claims,
        IHostEnvironment environment,
        UploadSnapshot snapshot,
        HttpRequest http,
        SettingsStore settings,
        IHubContext<JobsHub> hub,
        WorkerUploadOptions uploadOptions,
        StagingSpaceDecision space,
        CancellationToken cancellationToken,
        Func<string, bool>? isDirectoryReserved = null)
    {
        var now = DateTimeOffset.UtcNow;
        var attempts = RecordStorageRefusal(snapshot.LeaseId, now);
        var maxAttempts = Math.Max(1, uploadOptions.MaxConsecutiveInsufficientStorageRefusals);
        var releaseLease = attempts >= maxAttempts;

        var notified = false;
        string? prunedPath = null;
        var siblingActive = false;
        using var commitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = cancellationToken.IsCancellationRequested ? commitTimeout.Token : cancellationToken;

        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            db.ChangeTracker.Clear();
            var persisted = await db.JobLeases.AsNoTracking().Where(l => l.Id == snapshot.LeaseId)
                .Select(l => new { l.ResultUploadPath, Source = l.Job!.MediaFile!.Path, l.Job.WorkOutputPath })
                .SingleOrDefaultAsync(token);
            using var held = await FileMutationGuard.TryAcquireAsync(db, claims, snapshot.MediaFileId,
                new[] { snapshot.StagingPath, snapshot.FinalPath, snapshot.SourcePath, snapshot.WorkOutputPath,
                    persisted?.ResultUploadPath, persisted?.Source, persisted?.WorkOutputPath }.OfType<string>().ToArray(), token);

            var current = await ResolveHeldLeaseAsync(snapshot.LeaseId, http, settings, db, token, recordSeen: false);
            if (current.Refusal is null
                && current.Lease is { } currentLease
                && current.Job is { } currentJob
                && current.Worker is { } currentWorker)
            {
                if (currentLease.ResultUploadSealedBytes is not null)
                {
                    ClearStorageRefusals(snapshot.LeaseId);
                    return UploadChanged();
                }

                var problem = WorkerProblems.StagingStorageUploadRefused(
                    currentJob.MediaFile?.RelativePath ?? snapshot.SourcePath, snapshot.JobId, space.Reason);
                WorkerProblems.Record(currentWorker, problem, now);

                if (releaseLease)
                {
                    var release = currentLease.ToDomain().Release(currentWorker.Id, now);
                    if (release.Outcome == LeaseOutcome.Released)
                    {
                        currentLease.Apply(release.Lease, now);
                        currentLease.EndReason = LeaseEndReason.CapacityUnavailable;
                        if (currentJob.Status == JobStatus.Leased)
                        {
                            currentJob.Status = JobStatus.Queued;
                            currentJob.UpdatedAt = now;
                        }

                        if (held is not null
                            && currentLease.ResultUploadSealedBytes is null
                            && currentLease.ResultUploadPath is { } uploadPath
                            && snapshot.Owns(uploadPath)
                            && (!File.Exists(uploadPath) || TryDelete(uploadPath)))
                        {
                            ClearUpload(currentLease);
                            prunedPath = uploadPath;
                        }

                        if (prunedPath is not null)
                        {
                            siblingActive = await HasActiveSiblingWorkAsync(db, currentJob.Id, currentJob.MediaFileId, token);
                        }

                        await db.SaveChangesAsync(token);
                        await transaction.CommitAsync(token);
                        ClearStorageRefusals(snapshot.LeaseId);
                        notified = true;
                    }
                }
                else
                {
                    await db.SaveChangesAsync(token);
                    await transaction.CommitAsync(token);
                }
            }
        }

        if (prunedPath is not null && !siblingActive)
        {
            WorkPaths.PruneEmptyAncestors(WorkPaths.Resolve(environment), prunedPath, isDirectoryReserved);
        }

        if (notified)
        {
            await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
        }

        return InsufficientStorage(space);
    }

    /// <summary>
    /// Removes an unsealed staging partial file after a lease is released (for example after a
    /// worker hands back a lease via <c>/capacity-unavailable</c> on HTTP 507), freeing disk space
    /// immediately while preserving active D3b5 dedupe reservations, completion seals, and
    /// reserved sibling work directories. Uses a bounded wait on <see cref="LeaseUploadLock"/> so
    /// release/handback cannot hang behind a stalled chunk upload.
    /// </summary>
    internal static async Task TryCleanupReleasedStagingAsync(
        OptimisarrDbContext db,
        FileOperationClaims claims,
        IHostEnvironment environment,
        Guid leaseId,
        CancellationToken cancellationToken,
        Func<string, bool>? isDirectoryReserved = null,
        TimeSpan? lockTimeout = null)
    {
        var lockWait = lockTimeout is { } configured && configured > TimeSpan.Zero
            ? configured
            : TimeSpan.FromSeconds(2);
        using var lockTimeoutCts = cancellationToken.IsCancellationRequested
            ? new CancellationTokenSource(lockWait)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!cancellationToken.IsCancellationRequested)
        {
            lockTimeoutCts.CancelAfter(lockWait);
        }

        try
        {
            using var uploadLock = await LeaseUploadLock.AcquireAsync(leaseId, lockTimeoutCts.Token);
            await TryCleanupReleasedStagingLockedAsync(db, claims, environment, leaseId, isDirectoryReserved, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException or DbUpdateException or OperationCanceledException or ObjectDisposedException)
        {
            // Release itself already succeeded; StartupWorkRecovery handles any remaining orphan.
        }
    }

    /// <summary>
    /// Cleans up an unsealed, unreserved partial file for an already-released lease while the
    /// caller already holds <see cref="LeaseUploadLock"/>. Used both by
    /// <see cref="TryCleanupReleasedStagingAsync"/> and by in-flight upload handlers on exit when
    /// <c>/release</c> timed out waiting for the upload lock so no partial is left orphaned.
    /// </summary>
    internal static async Task TryCleanupReleasedStagingLockedAsync(
        OptimisarrDbContext db,
        FileOperationClaims claims,
        IHostEnvironment environment,
        Guid leaseId,
        Func<string, bool>? isDirectoryReserved = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var dbTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var dbToken = cancellationToken.IsCancellationRequested || cancellationToken == CancellationToken.None
                ? dbTimeout.Token
                : cancellationToken;

            // Fast read-only precheck so normal happy-path PATCH exits never open a SQLite write
            // transaction unless the lease was actually released with an unsealed partial file.
            var candidate = await db.JobLeases.AsNoTracking()
                .Where(l => l.Id == leaseId)
                .Select(l => new { l.State, l.ResultUploadSealedBytes, l.ResultUploadPath })
                .SingleOrDefaultAsync(dbToken);
            if (candidate is null
                || candidate.State != LeaseState.Released
                || candidate.ResultUploadSealedBytes is not null
                || candidate.ResultUploadPath is null)
            {
                return;
            }

            string? prunedPath = null;
            var siblingActive = false;
            await using (var write = await db.Database.BeginTransactionAsync(dbToken))
            {
                db.ChangeTracker.Clear();
                var lease = await db.JobLeases
                    .Include(l => l.Job)
                    .ThenInclude(job => job!.MediaFile)
                    .SingleOrDefaultAsync(l => l.Id == leaseId, dbToken);
                if (lease?.Job?.MediaFile is null
                    || lease.State != LeaseState.Released
                    || lease.ResultUploadSealedBytes is not null
                    || lease.ResultUploadPath is not { } uploadPath)
                {
                    return;
                }

                var snapshot = UploadSnapshot.Capture(environment, lease.Job, lease);
                if (!snapshot.Owns(uploadPath))
                {
                    return;
                }

                using var held = await FileMutationGuard.TryAcquireAsync(db, claims, lease.Job.MediaFileId,
                    new[] { uploadPath, snapshot.StagingPath, snapshot.FinalPath, snapshot.SourcePath, snapshot.WorkOutputPath }
                        .OfType<string>().ToArray(), dbToken);
                if (held is null)
                {
                    return;
                }

                if (!File.Exists(uploadPath) || TryDelete(uploadPath))
                {
                    ClearUpload(lease);
                    prunedPath = uploadPath;
                    siblingActive = await HasActiveSiblingWorkAsync(db, lease.JobId, lease.Job.MediaFileId, dbToken);
                    await db.SaveChangesAsync(dbToken);
                    await write.CommitAsync(dbToken);
                }
            }

            if (prunedPath is not null && !siblingActive)
            {
                WorkPaths.PruneEmptyAncestors(WorkPaths.Resolve(environment), prunedPath, isDirectoryReserved);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException or DbUpdateException or OperationCanceledException or ObjectDisposedException)
        {
            // Release itself already succeeded; StartupWorkRecovery handles any remaining orphan.
        }
    }

    internal static long SafeStagedBytes(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static Task<bool> HasActiveSiblingWorkAsync(
        OptimisarrDbContext db,
        int jobId,
        int mediaFileId,
        CancellationToken cancellationToken) =>
        db.Jobs.AsNoTracking().AnyAsync(
            other => other.Id != jobId
                && other.MediaFileId == mediaFileId
                && (other.Status == JobStatus.Probing
                    || other.Status == JobStatus.Transcoding
                    || other.Status == JobStatus.Verifying
                    || other.Status == JobStatus.Leased
                    || other.Status == JobStatus.AwaitingVerification),
            cancellationToken);

    private static async Task CleanupInterruptedUploadAsync(OptimisarrDbContext db, FileOperationClaims claims,
        UploadSnapshot snapshot, UploadState upload)
    {
        // A disconnected request has an already-cancelled token. Cleanup gets a separate bounded
        // attempt; failure preserves bytes and ownership for a later offset query/retry.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await WithUploadWriteAsync(db, claims, snapshot, null, null, upload.Path, (lease, _) =>
            {
                if (lease.ResultUploadGeneration != upload.Generation || lease.ResultUploadPath != upload.Path
                    || lease.ResultUploadSealedBytes is not null) return Task.FromResult<IResult?>(UploadChanged());
                File.Delete(upload.Path);
                ClearUpload(lease);
                return Task.FromResult<IResult?>(null);
            }, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbException or DbUpdateException or OperationCanceledException)
        {
            // The original transfer failure remains authoritative; retained staging is resumable.
        }
    }
}
