using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Optimisarr.Api.Deduplication;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Tests;

public sealed partial class WorkerResultUploadTests
{
    private async Task QueueJobWithSourceAsync(
        byte[] sourceBytes,
        bool requireSizeReduction = true,
        bool superResolutionEnabled = false,
        int? superResolutionScale = null)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = new Library
        {
            Name = "BudgetResults",
            Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
            RequireSizeReduction = requireSizeReduction,
            SuperResolutionEnabled = superResolutionEnabled,
            SuperResolutionScale = superResolutionScale,
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        _createdLibraries.Add(library.Id);

        Directory.CreateDirectory(library.Path);
        var sourcePath = Path.Combine(library.Path, "film.mkv");
        await File.WriteAllBytesAsync(sourcePath, sourceBytes);

        var file = new MediaFile
        {
            LibraryId = library.Id,
            Path = sourcePath,
            RelativePath = "film.mkv",
            SizeBytes = sourceBytes.Length,
            DurationSeconds = 60,
            Width = 1920,
            Height = 1080,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();

        db.Jobs.Add(new Job
        {
            MediaFileId = file.Id,
            LibraryId = library.Id,
            Status = JobStatus.Queued,
            Type = JobType.Normal,
            VideoEncoder = "libx265",
        });
        await db.SaveChangesAsync();
    }

    private static HttpRequestMessage StreamingUpload(string leaseId, byte[] body, string sourceHash, string? candidateHash = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/workers/leases/{leaseId}/result")
        {
            Content = new StreamContent(new NonSeekableMemoryStream(body)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Optimisarr-Source-Sha256", sourceHash);
        request.Headers.Add("X-Optimisarr-Candidate-Sha256", candidateHash ?? Sha256(body));
        return request;
    }

    private static HttpRequestMessage StreamingChunk(string leaseId, byte[] body, long offset)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/workers/leases/{leaseId}/result")
        {
            Content = new StreamContent(new NonSeekableMemoryStream(body)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Optimisarr-Offset", offset.ToString());
        return request;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Single_shot_upload_exceeding_budget_fails_job_releases_lease_and_cleans_staging(bool sendContentLength)
    {
        await EnableRemoteWorkers();
        var workerName = sendContentLength ? "Single-shot over budget (length)" : "Single-shot over budget (stream)";
        using var worker = await PairWorker(workerName);
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        var oversized = new byte[maxBytes + 1];
        Array.Fill(oversized, (byte)0x5A);

        using var request = sendContentLength
            ? Upload(leaseId, oversized, sourceHash)
            : StreamingUpload(leaseId, oversized, sourceHash);
        using var response = await worker.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("worker.result.payloadTooLarge", error.GetProperty("code").GetString());
        Assert.Equal(maxBytes, error.GetProperty("details").GetProperty("maxBytes").GetInt64());

        // No candidate promoted and no partial file left behind; source remains byte-for-byte intact.
        Assert.False(File.Exists(final));
        var workDir = Path.GetDirectoryName(final)!;
        if (Directory.Exists(workDir))
        {
            Assert.Empty(Directory.GetFiles(workDir, $"remote-*.{Guid.Parse(leaseId):N}*.partial"));
        }

        int jobId;
        using (var check = _api.Services.CreateScope())
        {
            var db = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.AsNoTracking().Include(l => l.Job).ThenInclude(j => j!.MediaFile)
                .SingleAsync(l => l.Id == Guid.Parse(leaseId));
            jobId = lease.JobId;
            // Over-budget is terminal: lease released and job failed so already-deployed sidecars
            // receive 409 worker.lease.notHeld instead of retrying 413 forever.
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(JobStatus.Failed, lease.Job!.Status);
            Assert.Equal(FailureCategory.SizeSaving, lease.Job.FailureCategory);
            Assert.Contains("upload budget", lease.Job.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(lease.SizeBudgetExceededAtBytes);
            Assert.Null(lease.ResultUploadGeneration);
            Assert.Null(lease.ResultUploadPath);
            Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(lease.Job.MediaFile!.Path));
        }

        // An already-deployed sidecar retrying the same lease receives 409 worker.lease.notHeld and exits.
        using (var staleRetry = await worker.SendAsync(Upload(leaseId, CandidateBytes, sourceHash)))
        {
            Assert.Equal(HttpStatusCode.Conflict, staleRetry.StatusCode);
            Assert.Equal("worker.lease.notHeld",
                (await staleRetry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }

        // The operator sees why the oversized upload was rejected on the worker's card.
        using (var workers = await Admin().GetAsync("/api/workers"))
        {
            var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                .EnumerateArray()
                .Single(w => w.GetProperty("name").GetString() == workerName
                    && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            Assert.Contains("upload budget", card.GetProperty("lastProblem").GetString());
        }

        // Operator retry cleanly requeues the failed job; a healthy worker can claim and complete it
        // (while the offending worker remains in handback cooldown).
        (await Admin().PostAsync($"/api/jobs/{jobId}/retry", null)).EnsureSuccessStatusCode();
        using var retryWorker = await PairWorker(sendContentLength
            ? "Single-shot retry (CL)"
            : "Single-shot retry (chunked)");
        var (freshLeaseId, freshSourceHash) = await ClaimAndFetch(retryWorker);
        var (freshFinal, _) = await DeliveryPathsAsync(freshLeaseId);
        using var accepted = await retryWorker.SendAsync(Upload(freshLeaseId, CandidateBytes, freshSourceHash));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(freshFinal));
    }

    [Fact]
    public async Task Single_shot_over_budget_cleanup_respects_an_active_dedupe_reservation()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Reserved over-budget cleanup");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;
        var oversized = new byte[maxBytes + 1];
        Array.Fill(oversized, (byte)0x6E);
        var actionId = Guid.NewGuid();
        var workDir = Path.GetDirectoryName(final)!;

        // Place a dedupe reservation on the 5th read (the overflowing read past 4 MiB) so
        // terminal 413 handling sees the reservation and preserves the reserved partial file.
        var triggerAt = 4 * WorkerResultEndpoints.UploadBufferBytes;
        using var scope = _api.Services.CreateScope();
        var context = UploadContext(
            scope.ServiceProvider,
            worker,
            leaseId,
            sourceHash,
            resumable: false,
            new AfterPrefixStream(oversized, triggerAt, async () =>
            {
                using var reserveScope = _api.Services.CreateScope();
                await ReserveUpload(reserveScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>(), actionId, final);
            }));

        try
        {
            await UploadEndpoint(resumable: false).RequestDelegate!(context);
            Assert.Equal(413, context.Response.StatusCode);
            Assert.False(File.Exists(final));
            // Cleanup was fenced by the dedupe reservation, so the valid 4 MiB prefix stays intact
            // even while the lease is released and the job is marked failed.
            var retained = Assert.Single(Directory.GetFiles(workDir, Path.GetFileName(final) + ".*.partial"));
            Assert.Equal(triggerAt, new FileInfo(retained).Length);
            using var check = _api.Services.CreateScope();
            var lease = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(JobStatus.Failed, lease.Job!.Status);
        }
        finally
        {
            await ReleaseUploadReservation(actionId);
        }
    }

    [Fact]
    public async Task Direct_fenced_buffer_append_refuses_bytes_past_budget()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Fenced append cap");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        var full = new byte[maxBytes];
        Array.Fill(full, (byte)0x21);
        (await worker.SendAsync(Chunk(leaseId, full, 0))).EnsureSuccessStatusCode();

        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var row = await db.JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
        var upload = new WorkerResultEndpoints.UploadState(row.ResultUploadGeneration!.Value, staging, maxBytes);
        var request = UploadContext(scope.ServiceProvider, worker, leaseId, sourceHash, true, Stream.Null).Request;

        var refusal = await WorkerResultEndpoints.AppendUploadBufferAsync(
            db,
            new(),
            snapshot,
            upload,
            request,
            scope.ServiceProvider.GetRequiredService<SettingsStore>(),
            new byte[] { 0xFF },
            maxBytes,
            default);

        Assert.NotNull(refusal);
        Assert.Equal(413, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(refusal).StatusCode);
        Assert.Equal(maxBytes, new FileInfo(staging).Length);
    }

    [Fact]
    public async Task Single_shot_over_budget_never_writes_past_budget_even_while_streaming()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Streaming single-shot cap");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;
        var workDir = Path.GetDirectoryName(final)!;
        var oversized = new byte[maxBytes + 64 * 1024];
        Array.Fill(oversized, (byte)0x33);

        long observedMaxPartial = 0;
        using var scope = _api.Services.CreateScope();
        var context = UploadContext(
            scope.ServiceProvider,
            worker,
            leaseId,
            sourceHash,
            resumable: false,
            new ObservingStream(oversized, () =>
            {
                if (!Directory.Exists(workDir)) return;
                foreach (var partial in Directory.GetFiles(workDir, Path.GetFileName(final) + ".*.partial"))
                {
                    observedMaxPartial = Math.Max(observedMaxPartial, new FileInfo(partial).Length);
                }
            }));

        await UploadEndpoint(resumable: false).RequestDelegate!(context);

        Assert.Equal(413, context.Response.StatusCode);
        Assert.True(observedMaxPartial <= maxBytes, $"Staged bytes peaked at {observedMaxPartial}, exceeding budget {maxBytes}.");
        Assert.False(File.Exists(final));
        if (Directory.Exists(workDir))
        {
            Assert.Empty(Directory.GetFiles(workDir, Path.GetFileName(final) + ".*.partial"));
        }
    }

    [Fact]
    public async Task Replayed_overlapping_and_sparse_chunks_cannot_grow_staged_bytes_past_budget()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Resumable overlaps");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        var firstHalf = new byte[2 * WorkerResultEndpoints.UploadBufferBytes];
        Array.Fill(firstHalf, (byte)0x11);
        var secondHalf = new byte[2 * WorkerResultEndpoints.UploadBufferBytes];
        Array.Fill(secondHalf, (byte)0x22);

        (await worker.SendAsync(Chunk(leaseId, firstHalf, 0))).EnsureSuccessStatusCode();
        (await worker.SendAsync(Chunk(leaseId, secondHalf, firstHalf.Length))).EnsureSuccessStatusCode();

        var stagedSoFar = firstHalf.Length + secondHalf.Length;
        var remaining = (int)(maxBytes - stagedSoFar);
        Assert.True(remaining > 0);

        // Replayed, overlapping, and sparse-offset chunks return 409 offsetMismatch without writing bytes.
        using (var replay = await worker.SendAsync(Chunk(leaseId, firstHalf[..4096], 0)))
        {
            Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
            Assert.Equal("worker.result.offsetMismatch", (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal(stagedSoFar, new FileInfo(staging).Length);
        }

        using (var overlap = await worker.SendAsync(Chunk(leaseId, new byte[8192], stagedSoFar - 4096)))
        {
            Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
            Assert.Equal(stagedSoFar, new FileInfo(staging).Length);
        }

        using (var sparse = await worker.SendAsync(Chunk(leaseId, new byte[16], maxBytes + 1024)))
        {
            Assert.Equal(HttpStatusCode.Conflict, sparse.StatusCode);
            Assert.Equal(stagedSoFar, new FileInfo(staging).Length);
        }

        // Offset query reports the true prefix; an exact-fit tail completes cleanly at maxBytes.
        using (var offsetResponse = await worker.GetAsync($"/api/workers/leases/{leaseId}/result/offset"))
        {
            Assert.Equal(stagedSoFar, (await offsetResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());
        }

        var exactTail = new byte[remaining];
        Array.Fill(exactTail, (byte)0x55);
        (await worker.SendAsync(Chunk(leaseId, exactTail, stagedSoFar))).EnsureSuccessStatusCode();
        Assert.Equal(maxBytes, new FileInfo(staging).Length);

        var assembled = new byte[maxBytes];
        firstHalf.CopyTo(assembled, 0);
        secondHalf.CopyTo(assembled, firstHalf.Length);
        exactTail.CopyTo(assembled, stagedSoFar);

        using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(assembled)));
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
        Assert.Equal(maxBytes, new FileInfo(final).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resumable_over_budget_chunk_terminates_lease_fails_job_and_removes_staging(bool sendContentLength)
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker(sendContentLength ? "Resumable 413 (length)" : "Resumable 413 (stream)");
        await QueueAJob();
        var (leaseId, _) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        var prefix = new byte[4 * WorkerResultEndpoints.UploadBufferBytes];
        Array.Fill(prefix, (byte)0x19);
        (await worker.SendAsync(Chunk(leaseId, prefix, 0))).EnsureSuccessStatusCode();
        Assert.Equal(prefix.Length, new FileInfo(staging).Length);

        var remaining = (int)(maxBytes - prefix.Length);
        var tooLarge = new byte[remaining + 1];
        Array.Fill(tooLarge, (byte)0x44);

        using var request = sendContentLength
            ? Chunk(leaseId, tooLarge, prefix.Length)
            : StreamingChunk(leaseId, tooLarge, prefix.Length);
        using var rejected = await worker.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
        Assert.Equal("worker.result.payloadTooLarge",
            (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // Staging file is cleaned up and lease/job are terminally ended.
        Assert.False(File.Exists(staging));
        Assert.False(File.Exists(final));
        using (var scope = _api.Services.CreateScope())
        {
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(JobStatus.Failed, lease.Job!.Status);
            Assert.Null(lease.ResultUploadPath);
        }

        // Subsequent retry on the ended lease gets 409 worker.lease.notHeld.
        using var followup = await worker.SendAsync(Chunk(leaseId, new byte[] { 1 }, prefix.Length));
        Assert.Equal(HttpStatusCode.Conflict, followup.StatusCode);
        Assert.Equal("worker.lease.notHeld",
            (await followup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Real_JobTransfer_stops_cleanly_on_over_budget_413_without_looping_or_stranding_staging()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Real JobTransfer 413");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        var tempCandidate = Path.Combine(Path.GetTempPath(), $"optimisarr-oversized-{Guid.NewGuid():N}.mp4");
        try
        {
            // Larger than JobTransfer's 8 MiB chunk size (so multiple chunks would run if uncapped),
            // exceeding the 4 KiB source's ~4 MiB size-saving budget on the very first chunk.
            var oversized = new byte[maxBytes + 64 * 1024];
            Array.Fill(oversized, (byte)0x5C);
            await File.WriteAllBytesAsync(tempCandidate, oversized);

            var credential = worker.DefaultRequestHeaders.Authorization!.Parameter!;
            var pairing = new StoredPairing(worker.BaseAddress!.ToString(), credential, 1);
            var transfer = new JobTransfer(worker, retryPause: TimeSpan.FromMilliseconds(20));

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var error = await Assert.ThrowsAsync<SidecarException>(() =>
                transfer.DeliverAsync(pairing, Guid.Parse(leaseId), tempCandidate, sourceHash, cancellationToken: deadline.Token));

            Assert.False(error.Recoverable);
            Assert.Contains("413", error.Message);
            Assert.False(File.Exists(staging));
            Assert.False(File.Exists(final));

            using var scope = _api.Services.CreateScope();
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(JobStatus.Failed, lease.Job!.Status);
        }
        finally
        {
            if (File.Exists(tempCandidate)) File.Delete(tempCandidate);
        }
    }

    [Fact]
    public async Task Real_JobTransfer_exits_bounded_507_and_capacity_handback_frees_partial_staging()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Real JobTransfer 507");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        var tempCandidate = Path.Combine(Path.GetTempPath(), $"optimisarr-507-{Guid.NewGuid():N}.mp4");

        try
        {
            await File.WriteAllBytesAsync(tempCandidate, CandidateBytes);
            // Stage a valid prefix before free space runs out.
            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..512], 0))).EnsureSuccessStatusCode();
            Assert.Equal(512, new FileInfo(staging).Length);

            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 1;
            var credential = worker.DefaultRequestHeaders.Authorization!.Parameter!;
            var pairing = new StoredPairing(worker.BaseAddress!.ToString(), credential, 1);
            var transfer = new JobTransfer(worker, retryPause: TimeSpan.FromMilliseconds(15), maxInsufficientStorageAttempts: 3);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var error = await Assert.ThrowsAsync<SidecarException>(() =>
                transfer.DeliverAsync(pairing, Guid.Parse(leaseId), tempCandidate, sourceHash, cancellationToken: deadline.Token));

            Assert.False(error.Recoverable);
            Assert.True(error.CapacityBlocked);
            Assert.Contains("507", error.Message);

            // Worker hands the lease back via /capacity-unavailable; server requeues the job and
            // immediately deletes the unsealed partial file so concurrent uploads cannot deadlock.
            using var handback = await worker.PostAsync($"/api/workers/leases/{leaseId}/capacity-unavailable", null);
            Assert.Equal(HttpStatusCode.NoContent, handback.StatusCode);
            Assert.False(File.Exists(staging));
            Assert.False(File.Exists(final));

            using var scope = _api.Services.CreateScope();
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(LeaseEndReason.CapacityUnavailable, lease.EndReason);
            Assert.Equal(JobStatus.Queued, lease.Job!.Status);
            Assert.Null(lease.ResultUploadPath);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
            if (File.Exists(tempCandidate)) File.Delete(tempCandidate);
        }
    }

    [Fact]
    public async Task Completing_an_already_oversized_staging_file_terminates_lease_with_413()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Oversized complete");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        (await worker.SendAsync(Chunk(leaseId, CandidateBytes, 0))).EnsureSuccessStatusCode();
        // Simulate a legacy or externally grown partial file already on disk above budget.
        await using (var file = new FileStream(staging, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            file.SetLength(maxBytes + 1);
        }

        using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, new string('a', 64)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, complete.StatusCode);
        Assert.False(File.Exists(final));
        Assert.False(File.Exists(staging));
    }

    [Fact]
    public async Task Single_shot_retry_credits_its_own_unsealed_partial_against_free_space_reserve()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Retry partial credit");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            // Stage a 2 MiB unsealed partial on this lease first.
            var priorPartial = new byte[2 * 1024 * 1024];
            Array.Fill(priorPartial, (byte)0x31);
            (await worker.SendAsync(Chunk(leaseId, priorPartial, 0))).EnsureSuccessStatusCode();
            Assert.Equal(priorPartial.Length, new FileInfo(staging).Length);

            // Report free space 512 KiB BELOW the reserve: without crediting the lease's own
            // 2 MiB unsealed partial, a 1 MiB single-shot retry would fail with 507; with credit,
            // net free space after replacement is reserve + 512 KiB, so it succeeds.
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 512 * 1024;

            var retryCandidate = new byte[1024 * 1024];
            Array.Fill(retryCandidate, (byte)0x42);

            // First confirm a retry larger than reclaimable - deficit (e.g. 1.75 MiB) is still refused.
            var tooBigRetry = new byte[1792 * 1024];
            Array.Fill(tooBigRetry, (byte)0x43);
            using (var refused = await worker.SendAsync(Upload(leaseId, tooBigRetry, sourceHash)))
            {
                Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
                Assert.Equal(priorPartial.Length, new FileInfo(staging).Length);
            }

            // Once StartUploadAsync deletes the old 2 MiB partial, simulated free space reflects the reclaim.
            uploadOptions.AvailableFreeSpace = _ =>
                File.Exists(staging)
                    ? SettingsStore.DefaultMinFreeDiskBytes - 512 * 1024
                    : SettingsStore.DefaultMinFreeDiskBytes + 1536 * 1024;

            using var accepted = await worker.SendAsync(Upload(leaseId, retryCandidate, sourceHash));
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            Assert.Equal(retryCandidate, await File.ReadAllBytesAsync(final));
            Assert.False(File.Exists(staging));
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Staging_volume_below_free_space_reserve_refuses_uploads_and_resumes_when_space_returns()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Low space");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            // Default MinFreeDiskBytes is 10 GiB; report only 1 GiB free -> single-shot refused with 507.
            uploadOptions.AvailableFreeSpace = _ => 1L * 1024 * 1024 * 1024;
            using (var singleRefused = await worker.SendAsync(Upload(leaseId, CandidateBytes, sourceHash)))
            {
                Assert.Equal(HttpStatusCode.InsufficientStorage, singleRefused.StatusCode);
                var error = await singleRefused.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("worker.result.insufficientStorage", error.GetProperty("code").GetString());
                Assert.False(File.Exists(final));
                var workDir = Path.GetDirectoryName(final)!;
                if (Directory.Exists(workDir))
                {
                    Assert.Empty(Directory.GetFiles(workDir, $"remote-*.{Guid.Parse(leaseId):N}*.partial"));
                }
            }

            // A 507 upload refusal records a clear operator-visible problem on the worker's card.
            using (var workers = await Admin().GetAsync("/api/workers"))
            {
                var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                    .EnumerateArray()
                    .Single(w => w.GetProperty("name").GetString() == "Low space"
                        && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
                Assert.Contains("staging storage", card.GetProperty("lastProblem").GetString(), StringComparison.OrdinalIgnoreCase);
            }

            // Allow chunk 1 when space is above reserve, then drop space just below reserve + chunk 2.
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 1024 * 1024;
            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..512], 0))).EnsureSuccessStatusCode();
            Assert.Equal(512, new FileInfo(staging).Length);

            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 256;
            using (var chunkRefused = await worker.SendAsync(Chunk(leaseId, CandidateBytes[512..], 512)))
            {
                Assert.Equal(HttpStatusCode.InsufficientStorage, chunkRefused.StatusCode);
                // Already-staged valid prefix is preserved for safe resume.
                Assert.Equal(512, new FileInfo(staging).Length);
            }

            // Space recovers: worker queries offset and finishes cleanly.
            uploadOptions.AvailableFreeSpace = originalProbe;
            using (var offset = await worker.GetAsync($"/api/workers/leases/{leaseId}/result/offset"))
            {
                Assert.Equal(512, (await offset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());
            }

            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[512..], 512))).EnsureSuccessStatusCode();
            using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(CandidateBytes)));
            Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
            Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Slow_but_steady_stream_exceeding_idle_timeout_duration_succeeds()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Slow steady stream");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalTimeout = uploadOptions.IdleReadTimeout;
        var payload = new byte[256 * 1024];
        Array.Fill(payload, (byte)0x63);

        try
        {
            // The idle timeout is two seconds, while the transfer takes about 2.4 in eight steps of 300 ms.
            // Because each ReadAsync resets the idle timer, slow-but-steady progress must succeed. A busy
            // build machine can hold up any one step, so each has well over a second to spare.
            uploadOptions.IdleReadTimeout = TimeSpan.FromSeconds(2);
            using var scope = _api.Services.CreateScope();
            var context = UploadContext(
                scope.ServiceProvider,
                worker,
                leaseId,
                sourceHash,
                resumable: false,
                new PacedStream(payload, sliceBytes: 32 * 1024, delay: TimeSpan.FromMilliseconds(300)));
            context.Request.Headers["X-Optimisarr-Candidate-Sha256"] = Sha256(payload);

            await UploadEndpoint(resumable: false).RequestDelegate!(context);
            Assert.Equal(202, context.Response.StatusCode);
            Assert.Equal(payload, await File.ReadAllBytesAsync(final));
        }
        finally
        {
            uploadOptions.IdleReadTimeout = originalTimeout;
        }
    }

    [Fact]
    public async Task Resumable_stall_after_partial_buffer_flushes_received_bytes_before_returning_408()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Partial stall flush");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalTimeout = uploadOptions.IdleReadTimeout;
        var payload = new byte[16 * 1024];
        Array.Fill(payload, (byte)0x71);

        try
        {
            uploadOptions.IdleReadTimeout = TimeSpan.FromMilliseconds(150);
            using (var scope = _api.Services.CreateScope())
            {
                // Delivers 8 KiB (well under the 1 MiB buffer) and then stalls forever.
                var context = UploadContext(
                    scope.ServiceProvider,
                    worker,
                    leaseId,
                    sourceHash,
                    resumable: true,
                    new StallAfterPrefixStream(payload, prefixBytes: 8 * 1024));

                await UploadEndpoint(resumable: true).RequestDelegate!(context);
                Assert.Equal(408, context.Response.StatusCode);
                context.Response.Body.Position = 0;
                var error = await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body);
                Assert.Equal("worker.result.uploadTimeout", error.GetProperty("code").GetString());
                Assert.Contains("no data received", error.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
                Assert.Equal("idleTimeout", error.GetProperty("details").GetProperty("reason").GetString());
                Assert.Equal(8 * 1024, error.GetProperty("details").GetProperty("bytes").GetInt64());
            }

            uploadOptions.IdleReadTimeout = originalTimeout;
            Assert.Equal(8 * 1024, new FileInfo(staging).Length);

            using var offset = await worker.GetAsync($"/api/workers/leases/{leaseId}/result/offset");
            Assert.Equal(8 * 1024, (await offset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());

            (await worker.SendAsync(Chunk(leaseId, payload[(8 * 1024)..], 8 * 1024))).EnsureSuccessStatusCode();
            using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(payload)));
            Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
            Assert.Equal(payload, await File.ReadAllBytesAsync(final));
        }
        finally
        {
            uploadOptions.IdleReadTimeout = originalTimeout;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stalled_upload_stream_hits_idle_read_timeout_with_safe_cleanup_and_resume(bool resumable)
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker(resumable ? "Idle timeout resumable" : "Idle timeout single");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalTimeout = uploadOptions.IdleReadTimeout;
        var payload = new byte[WorkerResultEndpoints.UploadBufferBytes + 64];
        Array.Fill(payload, (byte)0x77);

        try
        {
            uploadOptions.IdleReadTimeout = TimeSpan.FromMilliseconds(150);
            using (var scope = _api.Services.CreateScope())
            {
                var context = UploadContext(
                    scope.ServiceProvider,
                    worker,
                    leaseId,
                    sourceHash,
                    resumable,
                    new StallAfterPrefixStream(payload, WorkerResultEndpoints.UploadBufferBytes));

                await UploadEndpoint(resumable).RequestDelegate!(context);
                Assert.Equal(408, context.Response.StatusCode);
                context.Response.Body.Position = 0;
                var error = await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body);
                Assert.Equal("worker.result.uploadTimeout", error.GetProperty("code").GetString());
            }

            uploadOptions.IdleReadTimeout = originalTimeout;

            if (resumable)
            {
                // Resumable keeps its committed 1 MiB prefix and finishes cleanly on retry.
                Assert.Equal(WorkerResultEndpoints.UploadBufferBytes, new FileInfo(staging).Length);
                using var offset = await worker.GetAsync($"/api/workers/leases/{leaseId}/result/offset");
                Assert.Equal(WorkerResultEndpoints.UploadBufferBytes,
                    (await offset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());
                (await worker.SendAsync(Chunk(leaseId, payload[WorkerResultEndpoints.UploadBufferBytes..], WorkerResultEndpoints.UploadBufferBytes)))
                    .EnsureSuccessStatusCode();
                using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(payload)));
                Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
                Assert.Equal(payload, await File.ReadAllBytesAsync(final));
            }
            else
            {
                // Single-shot removes its incomplete partial file so a fresh retry succeeds cleanly.
                var workDir = Path.GetDirectoryName(final)!;
                if (Directory.Exists(workDir))
                {
                    Assert.Empty(Directory.GetFiles(workDir, Path.GetFileName(final) + ".*.partial"));
                }
                using var retry = await worker.SendAsync(Upload(leaseId, CandidateBytes, sourceHash));
                Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
                Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));
            }
        }
        finally
        {
            uploadOptions.IdleReadTimeout = originalTimeout;
        }
    }

    [Fact]
    public async Task Real_Kestrel_early_body_stall_returns_structured_408_uploadTimeout_json()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimisarr-kestrel-408-{Guid.NewGuid():N}");
        var workDir = Path.Combine(tempRoot, "work");
        var libDir = Path.Combine(tempRoot, "library");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(libDir);
        var dbPath = Path.Combine(tempRoot, "kestrel.db");
        var sourcePath = Path.Combine(libDir, "clip.mkv");
        await File.WriteAllBytesAsync(sourcePath, SourceBytes);

        var previousWorkDir = Environment.GetEnvironmentVariable("OPTIMISARR_WORK_DIR");
        Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", workDir);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0);
            // Short grace period (Kestrel requires > 1s) so MinRequestBodyDataRate fires well before IdleReadTimeout.
            kestrel.Limits.MinRequestBodyDataRate = new MinDataRate(240, TimeSpan.FromMilliseconds(1100));
        });
        builder.Services.AddSignalR();
        builder.Services.AddDbContext<OptimisarrDbContext>(options => options.UseSqlite($"Data Source={dbPath};Pooling=False"));
        builder.Services.AddSingleton(new RemoteWorkersFeature(true));
        builder.Services.AddSingleton(new WorkerUploadOptions
        {
            IdleReadTimeout = TimeSpan.FromSeconds(60),
            AvailableFreeSpace = static _ => 1L << 40
        });
        builder.Services.AddScoped<SettingsStore>();
        builder.Services.AddSingleton<FileOperationClaims>();

        await using var app = builder.Build();
        app.MapWorkerResultEndpoints();

        const string credential = "kestrel-test-worker-credential";
        Guid leaseId;
        var sourceHash = Sha256(SourceBytes);

        try
        {
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                await db.Database.MigrateAsync();
                db.AppSettings.Add(new AppSetting { Key = SettingKeys.RemoteWorkersEnabled, Value = "True" });
                var library = new Library { Name = "Kestrel", Path = libDir };
                db.Libraries.Add(library);
                var worker = new Worker { Name = "KestrelWorker", CredentialFingerprint = WorkerCredential.Fingerprint(credential) };
                db.Workers.Add(worker);
                await db.SaveChangesAsync();

                var media = new MediaFile { LibraryId = library.Id, Path = sourcePath, RelativePath = "clip.mkv", SizeBytes = SourceBytes.Length };
                db.MediaFiles.Add(media);
                await db.SaveChangesAsync();

                var job = new Job { MediaFileId = media.Id, LibraryId = library.Id, Status = JobStatus.Leased, SourceSha256 = sourceHash, VideoEncoder = "libx265" };
                db.Jobs.Add(job);
                await db.SaveChangesAsync();

                var lease = new JobLease
                {
                    Id = Guid.NewGuid(),
                    JobId = job.Id,
                    WorkerId = worker.Id,
                    AcquiredAt = DateTimeOffset.UtcNow,
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                    State = LeaseState.Held,
                    OutputExtension = "mp4",
                    MaxCandidateBytes = SourceBytes.Length - 1,
                };
                db.JobLeases.Add(lease);
                await db.SaveChangesAsync();
                leaseId = lease.Id;
            }

            await app.StartAsync();
            var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

            using var tcp = new TcpClient();
            await tcp.ConnectAsync(address.Host, address.Port);
            await using var stream = tcp.GetStream();
            var headers =
                $"POST /api/workers/leases/{leaseId}/result HTTP/1.1\r\n" +
                $"Host: {address.Host}:{address.Port}\r\n" +
                $"Authorization: Bearer {credential}\r\n" +
                $"Content-Type: application/octet-stream\r\n" +
                $"X-Optimisarr-Source-Sha256: {sourceHash}\r\n" +
                $"X-Optimisarr-Candidate-Sha256: {Sha256(CandidateBytes)}\r\n" +
                $"Content-Length: 4096\r\n" +
                "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
            await stream.FlushAsync();

            // Send no body bytes; Kestrel's MinRequestBodyDataRate aborts the read with BadHttpRequestException(408),
            // which must be mapped to our structured JSON worker.result.uploadTimeout response.
            using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var rawResponse = await reader.ReadToEndAsync(readTimeout.Token);

            Assert.StartsWith("HTTP/1.1 408", rawResponse, StringComparison.Ordinal);
            var bodySplit = rawResponse.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            Assert.True(bodySplit > 0);
            var responseHeaders = rawResponse[..bodySplit];
            Assert.Contains("application/json", responseHeaders, StringComparison.OrdinalIgnoreCase);
            var rawBody = rawResponse[(bodySplit + 4)..];
            var jsonBody = responseHeaders.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase)
                ? DecodeChunkedBody(rawBody)
                : rawBody.Trim();
            Assert.False(string.IsNullOrEmpty(jsonBody), "Kestrel 408 must return a structured JSON ApiError body, not an empty response.");
            using var parsed = JsonDocument.Parse(jsonBody);
            Assert.Equal("worker.result.uploadTimeout", parsed.RootElement.GetProperty("code").GetString());
            var message = parsed.RootElement.GetProperty("error").GetString()!;
            Assert.Contains("transfer rate", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("idle read timeout", message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("minRequestBodyDataRate", parsed.RootElement.GetProperty("details").GetProperty("reason").GetString());
            Assert.Empty(Directory.GetFiles(workDir, "*.partial", SearchOption.AllDirectories));
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", previousWorkDir);
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static string DecodeChunkedBody(string chunked)
    {
        var output = new StringBuilder();
        var index = 0;
        while (index < chunked.Length)
        {
            var lineEnd = chunked.IndexOf("\r\n", index, StringComparison.Ordinal);
            if (lineEnd < 0) break;
            var sizeText = chunked[index..lineEnd].Split(';')[0].Trim();
            var chunkLength = Convert.ToInt32(sizeText, 16);
            index = lineEnd + 2;
            if (chunkLength == 0) break;
            output.Append(chunked.AsSpan(index, chunkLength));
            index += chunkLength + 2;
        }

        return output.ToString().Trim();
    }

    [Fact]
    public async Task Valid_large_size_saving_candidate_above_minimum_headroom_succeeds()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Large valid");
        var largeSource = new byte[6 * 1024 * 1024];
        Array.Fill(largeSource, (byte)0x1A);
        await QueueJobWithSourceAsync(largeSource, requireSizeReduction: true);

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);

        // 5 MiB candidate exceeds the 4 MiB minimum headroom, proving budget scales with source size.
        var largeCandidate = new byte[5 * 1024 * 1024];
        Array.Fill(largeCandidate, (byte)0x2B);

        using var response = await worker.SendAsync(Upload(leaseId, largeCandidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(largeCandidate.Length, new FileInfo(final).Length);
    }

    [Fact]
    public async Task High_expansion_compatibility_output_with_size_gate_disabled_succeeds_well_past_4x()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Compatibility gate off");
        var compactAv1Source = new byte[1024 * 1024];
        Array.Fill(compactAv1Source, (byte)0x2A);
        await QueueJobWithSourceAsync(compactAv1Source, requireSizeReduction: false);

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        Assert.Equal(CandidateUploadBudgetMode.Unconstrained, snapshot.Budget!.Mode);

        // 6 MiB candidate is 6x the 1 MiB source — simulating an AV1 -> H.264 CRF 20 compatibility
        // output that previously failed a 4x source-size multiplier.
        var expandedCandidate = new byte[6 * 1024 * 1024];
        Array.Fill(expandedCandidate, (byte)0x4C);

        using var response = await worker.SendAsync(Upload(leaseId, expandedCandidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(expandedCandidate.Length, new FileInfo(final).Length);
    }

    [Fact]
    public void Direct_staging_free_space_probe_reads_target_volume_without_enumerating_all_mounts()
    {
        var nested = Path.Combine(Path.GetTempPath(), $"optimisarr-direct-space-{Guid.NewGuid():N}", "child");
        var free = WorkPaths.TryGetAvailableFreeSpaceDirect(nested);
        Assert.NotNull(free);
        Assert.True(free!.Value > 0);
    }

    [Fact]
    public async Task Claim_returns_204_and_records_worker_problem_when_staging_free_space_is_below_reserve()
    {
        await EnableRemoteWorkers();
        const string workerName = "Claim low space";
        using var worker = await PairWorker(workerName);
        await QueueSizedJobAsync(20L * 1024 * 1024, "big-20m.mkv");
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            // Free space is reserve + 10 MiB: above reserve, but not enough for the 20 MiB queued file.
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 10L * 1024 * 1024;
            using (var blocked = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
            }

            using (var check = _api.Services.CreateScope())
            {
                var db = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var job = await db.Jobs.AsNoTracking().OrderByDescending(j => j.Id).FirstAsync();
                Assert.Equal(JobStatus.Queued, job.Status);
                Assert.False(await db.JobLeases.AnyAsync(l => l.JobId == job.Id));
            }

            // Operator sees the real required file size (never "1 B") on the worker's card.
            DateTimeOffset firstProblemAt;
            using (var workers = await Admin().GetAsync("/api/workers"))
            {
                var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                    .EnumerateArray()
                    .Single(w => w.GetProperty("name").GetString() == workerName
                        && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
                var problem = card.GetProperty("lastProblem").GetString()!;
                Assert.Contains("staging storage", problem, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("20 MiB", problem, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("1 B", problem, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("reserve", problem, StringComparison.OrdinalIgnoreCase);
                firstProblemAt = card.GetProperty("lastProblemAt").GetDateTimeOffset();
            }

            // Age LastProblemAt past the 1-hour refresh cadence while low space persists; the next
            // blocked poll must refresh LastProblemAt so the UI does not grey out an active shortage.
            var agedAt = DateTimeOffset.UtcNow.AddHours(-2);
            using (var ageScope = _api.Services.CreateScope())
            {
                var db = ageScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var storedWorker = await db.Workers.SingleAsync(w => w.Name == workerName && w.RevokedAt == null);
                storedWorker.LastProblemAt = agedAt;
                await db.SaveChangesAsync();
            }

            using (var stillBlocked = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.NoContent, stillBlocked.StatusCode);
            }

            using (var workers = await Admin().GetAsync("/api/workers"))
            {
                var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                    .EnumerateArray()
                    .Single(w => w.GetProperty("name").GetString() == workerName
                        && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
                var refreshedAt = card.GetProperty("lastProblemAt").GetDateTimeOffset();
                Assert.True(refreshedAt > agedAt.AddMinutes(30), $"Expected LastProblemAt to refresh past {agedAt}, got {refreshedAt}.");
                Assert.True(refreshedAt >= firstProblemAt);
            }

            // Once space recovers, claiming succeeds (200) and clears the stale staging-storage problem.
            uploadOptions.AvailableFreeSpace = originalProbe;
            using (var recovered = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            }

            using (var workers = await Admin().GetAsync("/api/workers"))
            {
                var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                    .EnumerateArray()
                    .Single(w => w.GetProperty("name").GetString() == workerName
                        && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
                Assert.Equal(JsonValueKind.Null, card.GetProperty("lastProblem").ValueKind);
                Assert.Equal(JsonValueKind.Null, card.GetProperty("lastProblemAt").ValueKind);
            }

            // Unknown / unreadable free space stays fail-open and still allows claiming.
            await QueueSizedJobAsync(4096, "unknown-space.mkv");
            uploadOptions.AvailableFreeSpace = _ => null;
            using var workerUnknown = await PairWorker("Claim unknown space");
            using var allowed = await workerUnknown.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Claim_still_enforces_staging_headroom_when_min_free_disk_bytes_is_zero()
    {
        await EnableRemoteWorkers();
        const string workerName = "Claim zero reserve";
        using var worker = await PairWorker(workerName);
        await QueueSizedJobAsync(10L * 1024 * 1024, "zero-reserve-10m.mkv");
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        string? previousMinFree = null;

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var existing = await db.AppSettings.FindAsync(SettingKeys.MinFreeDiskBytes);
            previousMinFree = existing?.Value;
            if (existing is null)
            {
                db.AppSettings.Add(new AppSetting { Key = SettingKeys.MinFreeDiskBytes, Value = "0" });
            }
            else
            {
                existing.Value = "0";
            }
            await db.SaveChangesAsync();
        }

        try
        {
            uploadOptions.AvailableFreeSpace = _ => 0;
            using var blocked = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);

            using var workers = await Admin().GetAsync("/api/workers");
            var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                .EnumerateArray()
                .Single(w => w.GetProperty("name").GetString() == workerName
                    && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            var problem = card.GetProperty("lastProblem").GetString()!;
            Assert.Contains("0 B free", problem, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("10 MiB", problem, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("reserve", problem, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var setting = await db.AppSettings.FindAsync(SettingKeys.MinFreeDiskBytes);
            if (previousMinFree is null)
            {
                if (setting is not null) db.AppSettings.Remove(setting);
            }
            else if (setting is not null)
            {
                setting.Value = previousMinFree;
            }
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Claim_subtracts_held_lease_commitments_and_skips_oversized_jobs_for_smaller_ones()
    {
        await EnableRemoteWorkers();
        using var holder = await PairWorker("Committed holder");
        using var secondWorker = await PairWorker("Committed peer");
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            // Lease a 20 MiB job on holder so 20 MiB of staging headroom is committed while held.
            var heldJobId = await QueueSizedJobAsync(20L * 1024 * 1024, "held-20m.mkv");
            using (var firstClaim = await holder.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.OK, firstClaim.StatusCode);
                Assert.Equal(heldJobId, (await firstClaim.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt32());
            }

            // Free space is reserve + 25 MiB; subtracting the 20 MiB held lease leaves 5 MiB available.
            // A 10 MiB queued job does not fit -> 204.
            var tenMiBJobId = await QueueSizedJobAsync(10L * 1024 * 1024, "queued-10m.mkv");
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 25L * 1024 * 1024;
            using (var blockedTen = await secondWorker.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.NoContent, blockedTen.StatusCode);
            }

            // Queue a 4 MiB job alongside the 10 MiB job: claim must skip the 10 MiB job and lease
            // the 4 MiB job (which fits inside the remaining 5 MiB headroom).
            var fourMiBJobId = await QueueSizedJobAsync(4L * 1024 * 1024, "queued-4m.mkv");
            using (var claimedFour = await secondWorker.PostAsJsonAsync("/api/workers/claim", new { }))
            {
                Assert.Equal(HttpStatusCode.OK, claimedFour.StatusCode);
                var assignment = await claimedFour.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(fourMiBJobId, assignment.GetProperty("jobId").GetInt32());
            }

            // The 10 MiB job remains cleanly queued.
            using var scope = _api.Services.CreateScope();
            var tenJob = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .Jobs.AsNoTracking().SingleAsync(j => j.Id == tenMiBJobId);
            Assert.Equal(JobStatus.Queued, tenJob.Status);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Claim_prechecks_staging_headroom_before_probing_queued_files_and_preserves_older_videotoolbox_problem()
    {
        await EnableRemoteWorkers();
        const string workerName = "Precheck low staging";
        using var pairedWorker = await PairWorker(workerName);
        var workerCredential = pairedWorker.DefaultRequestHeaders.Authorization!;

        // Queue 20 Normal video jobs backed by 20 MiB files. Under 0 B free staging space,
        // the pre-check must skip every job before source-timeline preflight or preparation
        // ffprobe ever runs.
        for (var i = 0; i < 20; i++)
        {
            await QueueSizedJobAsync(20L * 1024 * 1024, $"precheck-{i:D2}.mkv", kind: MediaKind.Video);
        }

        var countingProbe = new CountingMediaProbe(_api.Services.GetRequiredService<IMediaProbeService>());
        var countingPreflight = new CountingTimelinePreflight(_api.Services.GetRequiredService<ISourceTimelinePreflight>());

        await using var countedHost = _api.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IMediaProbeService>();
            services.AddSingleton<IMediaProbeService>(countingProbe);
            services.RemoveAll<ISourceTimelinePreflight>();
            services.AddSingleton<ISourceTimelinePreflight>(countingPreflight);
            services.RemoveAll<WorkerUploadOptions>();
            services.AddSingleton(new WorkerUploadOptions { AvailableFreeSpace = static _ => 0 });
        }));

        using var worker = countedHost.CreateClient();
        worker.DefaultRequestHeaders.Authorization = workerCredential;
        using var admin = countedHost.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);

        using (var blocked = await worker.PostAsJsonAsync("/api/workers/claim", new { }))
        {
            Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);
        }

        Assert.Equal(0, countingPreflight.Calls);
        Assert.Equal(0, countingProbe.Calls);

        using (var workers = await admin.GetAsync("/api/workers"))
        {
            var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                .EnumerateArray()
                .Single(w => w.GetProperty("name").GetString() == workerName
                    && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            var problem = card.GetProperty("lastProblem").GetString()!;
            Assert.Contains("staging storage", problem, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("20 MiB", problem, StringComparison.OrdinalIgnoreCase);
        }

        // A pre-protocol-15 VideoToolbox worker records OlderVideoToolbox on its first poll and
        // preserves it on later polls even when ClaimHistory.ShouldExplain is true again.
        for (var preExisting = 0; preExisting < 2; preExisting++)
        {
            var oldMacName = preExisting == 0 ? "Older macOS precheck new" : "Older macOS precheck existing";
            using var pairedOldMac = await PairWorker(oldMacName);
            var oldMacCredential = pairedOldMac.DefaultRequestHeaders.Authorization!;
            using (var scope = countedHost.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var row = await db.Workers.SingleAsync(w => w.Name == oldMacName && w.RevokedAt == null);
                row.ProtocolVersion = Optimisarr.Core.Workers.WorkerProtocol.KeyframeIntervalVersion - 1;
                row.VideoEncoders = "hevc_videotoolbox,libx265";
                row.LastProblem = preExisting == 0 ? null : WorkerProblems.OlderVideoToolbox;
                row.LastProblemAt = preExisting == 0 ? null : DateTimeOffset.UtcNow.AddHours(-2);
                await db.SaveChangesAsync();
            }

            using var oldMac = countedHost.CreateClient();
            oldMac.DefaultRequestHeaders.Authorization = oldMacCredential;

            using var blockedOldMac = await oldMac.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, blockedOldMac.StatusCode);

            using var workers = await admin.GetAsync("/api/workers");
            var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                .EnumerateArray()
                .Single(w => w.GetProperty("name").GetString() == oldMacName
                    && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            Assert.Equal(WorkerProblems.OlderVideoToolbox, card.GetProperty("lastProblem").GetString());
        }

        Assert.Equal(0, countingPreflight.Calls);
        Assert.Equal(0, countingProbe.Calls);
    }

    private sealed class CountingMediaProbe(IMediaProbeService inner) : IMediaProbeService
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return inner.ProbeAsync(path, cancellationToken);
        }
    }

    private sealed class CountingTimelinePreflight(ISourceTimelinePreflight inner) : ISourceTimelinePreflight
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public Task<SourceTimelineVerdict> CheckAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return inner.CheckAsync(path, cancellationToken);
        }
    }

    [Fact]
    public async Task Claim_commit_gate_reprobes_staging_free_space_to_prevent_double_booking()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Reprobe commit gate");
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            await QueueSizedJobAsync(10L * 1024 * 1024, "reprobe-10m.mkv");
            var probeCalls = 0;
            // First probe (poll start) sees ample headroom; second probe (inside claimCommitGate,
            // after an in-flight upload consumed disk space while this claim prepared) sees only
            // 5 MiB above the reserve and must refuse instead of double-booking.
            uploadOptions.AvailableFreeSpace = _ =>
            {
                var call = Interlocked.Increment(ref probeCalls);
                return call == 1
                    ? SettingsStore.DefaultMinFreeDiskBytes + 15L * 1024 * 1024
                    : SettingsStore.DefaultMinFreeDiskBytes + 5L * 1024 * 1024;
            };

            using var response = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.True(probeCalls >= 2, $"Expected commit gate to re-probe staging free space, got {probeCalls} probe(s).");
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Claim_skips_queued_job_exceeding_staging_headroom_and_leases_smaller_fitting_job()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Skip oversized for smaller");
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            var bigJobId = await QueueSizedJobAsync(20L * 1024 * 1024, "skip-20m.mkv");
            var smallJobId = await QueueSizedJobAsync(5L * 1024 * 1024, "fit-5m.mkv");

            // Free space is reserve + 10 MiB: skips the 20 MiB job and leases the 5 MiB job.
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + 10L * 1024 * 1024;
            using var claimed = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
            var assignment = await claimed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(smallJobId, assignment.GetProperty("jobId").GetInt32());

            using var scope = _api.Services.CreateScope();
            var bigJob = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .Jobs.AsNoTracking().SingleAsync(j => j.Id == bigJobId);
            Assert.Equal(JobStatus.Queued, bigJob.Status);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    private async Task<int> QueueSizedJobAsync(long sizeBytes, string fileName, bool requireSizeReduction = true, MediaKind kind = MediaKind.Video)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var library = new Library
        {
            Name = "ClaimSpaceBudget",
            Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
            RequireSizeReduction = requireSizeReduction,
        };
        db.Libraries.Add(library);
        await db.SaveChangesAsync();
        _createdLibraries.Add(library.Id);

        Directory.CreateDirectory(library.Path);
        var sourcePath = Path.Combine(library.Path, fileName);
        await using (var fs = new FileStream(sourcePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.SetLength(sizeBytes);
        }

        var file = new MediaFile
        {
            LibraryId = library.Id,
            Path = sourcePath,
            RelativePath = fileName,
            MediaKind = kind,
            SizeBytes = sizeBytes,
            DurationSeconds = 60,
            Width = 1920,
            Height = 1080,
        };
        db.MediaFiles.Add(file);
        await db.SaveChangesAsync();

        var job = new Job
        {
            MediaFileId = file.Id,
            LibraryId = library.Id,
            Status = JobStatus.Queued,
            Type = JobType.Normal,
            VideoEncoder = "libx265",
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    [Fact]
    public async Task Oversized_single_shot_post_cannot_destroy_a_sealed_completion_and_returns_409_uploadChanged()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Sealed post protection");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        var maxBytes = snapshot.Budget!.MaxBytes;

        // Stage a valid candidate and seal it (modeling a completion retry after seal).
        (await worker.SendAsync(Chunk(leaseId, CandidateBytes, 0))).EnsureSuccessStatusCode();
        using (var sealScope = _api.Services.CreateScope())
        {
            var sealContext = UploadContext(sealScope.ServiceProvider, worker, leaseId, sourceHash, resumable: false, Stream.Null);
            var sealedResult = await WorkerResultEndpoints.SealUploadAsync(
                sealScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>(),
                sealScope.ServiceProvider.GetRequiredService<FileOperationClaims>(),
                snapshot,
                sealContext.Request,
                sealScope.ServiceProvider.GetRequiredService<SettingsStore>(),
                expected: null,
                bytes: CandidateBytes.Length,
                CancellationToken.None);
            Assert.Null(sealedResult.Refusal);
            Assert.NotNull(sealedResult.Upload);
        }

        var oversized = new byte[maxBytes + 1];
        Array.Fill(oversized, (byte)0x5D);

        // 1) Oversized single-shot POST WITH Content-Length > budget must return 409 uploadChanged.
        using (var declaredPost = Upload(leaseId, oversized, sourceHash))
        using (var declaredResp = await worker.SendAsync(declaredPost))
        {
            Assert.Equal(HttpStatusCode.Conflict, declaredResp.StatusCode);
            var err = await declaredResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("worker.result.uploadChanged", err.GetProperty("code").GetString());
        }

        // 2) Oversized single-shot POST WITHOUT Content-Length (chunked) must also return 409 uploadChanged.
        using (var chunkedPost = new HttpRequestMessage(HttpMethod.Post, $"/api/workers/leases/{leaseId}/result")
        {
            Content = new StreamContent(new NonSeekableMemoryStream(oversized))
        })
        {
            chunkedPost.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            chunkedPost.Headers.Add("X-Optimisarr-Source-Sha256", sourceHash);
            chunkedPost.Headers.Add("X-Optimisarr-Candidate-Sha256", Sha256(oversized));
            using var chunkedResp = await worker.SendAsync(chunkedPost);
            Assert.Equal(HttpStatusCode.Conflict, chunkedResp.StatusCode);
            var err = await chunkedResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("worker.result.uploadChanged", err.GetProperty("code").GetString());
        }

        // Lease stays Held, job stays Leased, and the sealed file remains intact on disk.
        using (var check = _api.Services.CreateScope())
        {
            var lease = await check.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Held, lease.State);
            Assert.Equal(JobStatus.Leased, lease.Job!.Status);
            Assert.Equal(CandidateBytes.Length, lease.ResultUploadSealedBytes);
        }
        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(staging));

        // Retrying the valid completion still succeeds cleanly (202 Accepted).
        using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(CandidateBytes)));
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));
    }

    [Fact]
    public async Task Server_caps_consecutive_507_retries_for_legacy_sidecars_and_requeues_job_with_409_exit()
    {
        await EnableRemoteWorkers();
        const string workerName = "Legacy 507 cap";
        using var worker = await PairWorker(workerName);
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        var tempCandidate = Path.Combine(Path.GetTempPath(), $"optimisarr-legacy-507-{Guid.NewGuid():N}.mp4");

        try
        {
            await File.WriteAllBytesAsync(tempCandidate, CandidateBytes);
            // Stage a valid prefix before staging space runs low.
            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..512], 0))).EnsureSuccessStatusCode();
            Assert.Equal(512, new FileInfo(staging).Length);

            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 1;
            var credential = worker.DefaultRequestHeaders.Authorization!.Parameter!;
            var pairing = new StoredPairing(worker.BaseAddress!.ToString(), credential, 1);
            // Simulate a pre-patch 0.2.32 sidecar that retries HTTP 507 indefinitely.
            var legacyTransfer = new JobTransfer(
                worker,
                retryPause: TimeSpan.FromMilliseconds(10),
                maxInsufficientStorageAttempts: int.MaxValue);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var error = await Assert.ThrowsAsync<SidecarException>(() =>
                legacyTransfer.DeliverAsync(pairing, Guid.Parse(leaseId), tempCandidate, sourceHash, cancellationToken: deadline.Token));

            // Server releases the lease on its 5th 507, so the very next attempt receives 409 and exits.
            Assert.False(error.Recoverable);
            Assert.False(error.CapacityBlocked);
            Assert.Contains("409", error.Message);
            Assert.False(File.Exists(staging));
            Assert.False(File.Exists(final));

            using (var scope = _api.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var lease = await db.JobLeases.AsNoTracking()
                    .Include(l => l.Job).ThenInclude(j => j!.MediaFile)
                    .SingleAsync(l => l.Id == Guid.Parse(leaseId));
                Assert.Equal(LeaseState.Released, lease.State);
                Assert.Equal(LeaseEndReason.CapacityUnavailable, lease.EndReason);
                Assert.Equal(JobStatus.Queued, lease.Job!.Status);
                Assert.Equal(0, lease.Job.MediaFile!.FailureCount);
                Assert.Null(lease.ResultUploadPath);
            }

            using var workers = await Admin().GetAsync("/api/workers");
            var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
                .EnumerateArray()
                .Single(w => w.GetProperty("name").GetString() == workerName
                    && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            Assert.Contains("staging storage", card.GetProperty("lastProblem").GetString(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
            if (File.Exists(tempCandidate)) File.Delete(tempCandidate);
        }
    }

    [Fact]
    public async Task Release_returns_204_promptly_when_stalled_patch_holds_lease_upload_lock()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Release behind stalled patch");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalLockTimeout = uploadOptions.ReleaseCleanupLockTimeout;
        var patchEnteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var patchCts = new CancellationTokenSource();

        try
        {
            // Stage an initial 512-byte partial on disk before starting the stalled continuation PATCH.
            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..512], 0))).EnsureSuccessStatusCode();
            Assert.True(File.Exists(staging));

            uploadOptions.ReleaseCleanupLockTimeout = TimeSpan.FromMilliseconds(200);

            var stalledPatch = Task.Run(async () =>
            {
                using var scope = _api.Services.CreateScope();
                var context = UploadContext(
                    scope.ServiceProvider,
                    worker,
                    leaseId,
                    sourceHash,
                    resumable: true,
                    new BlockingStream(patchEnteredRead, releasePatch.Task),
                    offset: 512);
                context.RequestAborted = patchCts.Token;
                try
                {
                    await UploadEndpoint(resumable: true).RequestDelegate!(context);
                }
                catch (OperationCanceledException)
                {
                    // Expected when the test releases the stalled patch in finally.
                }
            });

            await patchEnteredRead.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var releaseResponse = await worker.PostAsync($"/api/workers/leases/{leaseId}/release", null);
            sw.Stop();

            Assert.Equal(HttpStatusCode.NoContent, releaseResponse.StatusCode);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5),
                $"/release waited {sw.Elapsed.TotalSeconds:0.##}s behind a stalled PATCH instead of respecting the bounded cleanup lock wait.");

            // Once the stalled PATCH exits, its finally handler cleans up the unsealed partial while
            // still holding LeaseUploadLock so nothing is left orphaned on disk.
            releasePatch.TrySetResult();
            patchCts.Cancel();
            await stalledPatch.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(File.Exists(staging), "Exiting PATCH must clean up the released lease's unsealed partial file.");
            using var checkScope = _api.Services.CreateScope();
            var lease = await checkScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Null(lease.ResultUploadPath);
        }
        finally
        {
            uploadOptions.ReleaseCleanupLockTimeout = originalLockTimeout;
            releasePatch.TrySetResult();
            patchCts.Cancel();
        }
    }

    [Fact]
    public async Task Released_staging_cleanup_preserves_reserved_empty_work_directory()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Reserved work dir cleanup");
        await QueueAJob();
        var (leaseId, _) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        var stagingDir = Path.GetDirectoryName(staging)!;

        (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..256], 0))).EnsureSuccessStatusCode();
        Assert.True(File.Exists(staging));

        // Release lease directly in DB so we can invoke TryCleanupReleasedStagingAsync with a
        // reserved directory predicate and verify the empty directory is not pruned.
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.SingleAsync(l => l.Id == Guid.Parse(leaseId));
            lease.State = LeaseState.Released;
            lease.EndedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            var normalizedReserved = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDir));
            await WorkerResultEndpoints.TryCleanupReleasedStagingAsync(
                db,
                scope.ServiceProvider.GetRequiredService<FileOperationClaims>(),
                scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>(),
                Guid.Parse(leaseId),
                CancellationToken.None,
                isDirectoryReserved: dir => string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
                    normalizedReserved,
                    OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase));
        }

        Assert.False(File.Exists(staging));
        Assert.True(Directory.Exists(stagingDir), "Cleanup must not prune an empty work directory that is reserved by another active encode.");
    }

    [Fact]
    public async Task Single_shot_streaming_upload_hitting_507_midstream_releases_lease_after_five_refusals()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Single-shot midstream 507");
        var source = new byte[4 * 1024 * 1024];
        Array.Fill(source, (byte)0x14);
        await QueueJobWithSourceAsync(source, requireSizeReduction: true);
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var workDir = Path.GetDirectoryName(final)!;
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        var candidate = new byte[2 * 1024 * 1024];
        Array.Fill(candidate, (byte)0x25);
        var midstreamProbes = 0;

        try
        {
            // Simulate a staging disk with room for chunk 1 (1 MiB) above the reserve, but not
            // chunk 2 once chunk 1's bytes are sitting on disk.
            uploadOptions.AvailableFreeSpace = _ =>
            {
                var stagedOnDisk = Directory.Exists(workDir)
                    ? Directory.GetFiles(workDir, "*.partial").Sum(path => new FileInfo(path).Length)
                    : 0L;
                if (stagedOnDisk >= 1024 * 1024)
                {
                    Interlocked.Increment(ref midstreamProbes);
                }
                return SettingsStore.DefaultMinFreeDiskBytes + (1536L * 1024) - stagedOnDisk;
            };

            for (var attempt = 1; attempt <= 5; attempt++)
            {
                using var request = StreamingUpload(leaseId, candidate, sourceHash);
                request.Headers.TransferEncodingChunked = true;
                using var refused = await worker.SendAsync(request);
                Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
            }

            Assert.Equal(5, midstreamProbes);

            // Attempt 6 must observe the released lease rather than looping forever on 507.
            using var afterCapRequest = StreamingUpload(leaseId, candidate, sourceHash);
            afterCapRequest.Headers.TransferEncodingChunked = true;
            using var afterCap = await worker.SendAsync(afterCapRequest);
            Assert.Equal(HttpStatusCode.Conflict, afterCap.StatusCode);
            var error = await afterCap.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("worker.lease.notHeld", error.GetProperty("code").GetString());

            using var scope = _api.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.AsNoTracking()
                .Include(l => l.Job)
                .SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(LeaseEndReason.CapacityUnavailable, lease.EndReason);
            Assert.Equal(JobStatus.Queued, lease.Job!.Status);
            Assert.Null(lease.ResultUploadPath);
            if (Directory.Exists(workDir))
            {
                Assert.Empty(Directory.GetFiles(workDir, "*.partial"));
            }
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Resumable_chunk_write_still_clears_consecutive_507_refusal_counter()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Resumable 507 reset");
        await QueueAJob();
        var (leaseId, _) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;

        try
        {
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 1;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                using var refused = await worker.SendAsync(Chunk(leaseId, CandidateBytes[..256], 0));
                Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
            }

            // Durable resumable progress clears the consecutive refusal counter.
            uploadOptions.AvailableFreeSpace = originalProbe;
            (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..256], 0))).EnsureSuccessStatusCode();
            Assert.Equal(256, new FileInfo(staging).Length);

            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 1;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                using var refused = await worker.SendAsync(Chunk(leaseId, CandidateBytes[256..512], 256));
                Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
            }

            using var scope = _api.Services.CreateScope();
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Held, lease.State);
            Assert.Equal(JobStatus.Leased, lease.Job!.Status);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Requeuing_a_lease_after_consecutive_507_refusals_updates_job_UpdatedAt()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("507 requeue UpdatedAt");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var staleUpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-15);
        using (var seedScope = _api.Services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            lease.Job!.UpdatedAt = staleUpdatedAt;
            await db.SaveChangesAsync();
        }

        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        var before = DateTimeOffset.UtcNow;

        try
        {
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes - 1;
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                using var refused = await worker.SendAsync(Upload(leaseId, CandidateBytes, sourceHash));
                Assert.Equal(HttpStatusCode.InsufficientStorage, refused.StatusCode);
            }

            using var scope = _api.Services.CreateScope();
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, lease.State);
            Assert.Equal(LeaseEndReason.CapacityUnavailable, lease.EndReason);
            Assert.Equal(JobStatus.Queued, lease.Job!.Status);
            Assert.True(
                lease.Job.UpdatedAt >= before,
                $"Expected requeued job UpdatedAt ({lease.Job.UpdatedAt:O}) to be updated to at least {before:O} (was {staleUpdatedAt:O}).");
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    [Fact]
    public async Task Interrupted_handback_cleans_up_unsealed_partial_staging_and_requeues_job()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Interrupted cleanup");
        await QueueAJob();
        var (leaseId, _) = await ClaimAndFetch(worker);
        var (final, staging) = await DeliveryPathsAsync(leaseId);

        (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..512], 0))).EnsureSuccessStatusCode();
        Assert.True(File.Exists(staging));
        Assert.Equal(512, new FileInfo(staging).Length);

        using var handback = await worker.PostAsync($"/api/workers/leases/{leaseId}/interrupted", null);
        Assert.Equal(HttpStatusCode.NoContent, handback.StatusCode);
        Assert.False(File.Exists(staging));
        Assert.False(File.Exists(final));

        using var scope = _api.Services.CreateScope();
        var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
            .JobLeases.AsNoTracking().Include(l => l.Job).SingleAsync(l => l.Id == Guid.Parse(leaseId));
        Assert.Equal(LeaseState.Released, lease.State);
        Assert.Equal(LeaseEndReason.WorkerInterrupted, lease.EndReason);
        Assert.Equal(JobStatus.Queued, lease.Job!.Status);
        Assert.Null(lease.ResultUploadPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Interrupted_handback_never_removes_sealed_or_reserved_staging(bool sealedUpload)
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker(sealedUpload ? "Interrupted sealed" : "Interrupted reserved");
        await QueueAJob();
        var (leaseId, _) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        var stagedBytes = sealedUpload ? CandidateBytes : CandidateBytes[..512];

        (await worker.SendAsync(Chunk(leaseId, stagedBytes, 0))).EnsureSuccessStatusCode();
        Assert.True(File.Exists(staging));

        IDisposable? reservation = null;
        try
        {
            if (sealedUpload)
            {
                using var sealScope = _api.Services.CreateScope();
                var db = sealScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
                var lease = await db.JobLeases.SingleAsync(l => l.Id == Guid.Parse(leaseId));
                lease.ResultUploadSealedBytes = stagedBytes.Length;
                await db.SaveChangesAsync();
            }
            else
            {
                var claims = _api.Services.GetRequiredService<FileOperationClaims>();
                reservation = claims.TryAcquire(FileOperationClaims.Keys(int.MaxValue, staging));
                Assert.NotNull(reservation);
            }

            using var handback = await worker.PostAsync($"/api/workers/leases/{leaseId}/interrupted", null);
            Assert.Equal(HttpStatusCode.NoContent, handback.StatusCode);
            Assert.True(File.Exists(staging));
            Assert.Equal(stagedBytes, await File.ReadAllBytesAsync(staging));

            using var checkScope = _api.Services.CreateScope();
            var checkedLease = await checkScope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Released, checkedLease.State);
            Assert.Equal(LeaseEndReason.WorkerInterrupted, checkedLease.EndReason);
            Assert.Equal(staging, checkedLease.ResultUploadPath);
            if (sealedUpload)
            {
                Assert.Equal(stagedBytes.Length, checkedLease.ResultUploadSealedBytes);
            }
        }
        finally
        {
            reservation?.Dispose();
        }
    }

    private async Task<HttpClient> PairMultiMediaWorker(string name)
    {
        var admin = Admin();
        var pin = (await (await admin.PostAsync("/api/workers/pairing-code", null))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        var paired = await _api.CreateClient().PostAsJsonAsync("/api/workers/pair", new
        {
            code = pin,
            name,
            operatingSystem = "linux",
            architecture = "x64",
            protocolMinimum = 1,
            protocolMaximum = Optimisarr.Core.Workers.WorkerProtocol.Current,
            videoEncoders = new[] { "libx265" },
            audioEncoders = new[] { "libopus", "aac" },
            hardwareDecoders = Array.Empty<string>(),
            vmaf = "Cpu",
            freeScratchBytes = 500L * 1024 * 1024 * 1024,
            maxConcurrency = 1,
        });
        paired.EnsureSuccessStatusCode();
        var body = await paired.Content.ReadFromJsonAsync<JsonElement>();
        var workerId = body.GetProperty("workerId").GetInt32();
        var credential = body.GetProperty("credential").GetString()!;

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var workerRow = await db.Workers.SingleAsync(w => w.Id == workerId);
            workerRow.PerceptualCapabilitiesJson = JsonSerializer.Serialize(
                new WorkerPerceptualCapabilities(
                    ["libwebp"],
                    ImageMetadataSupported: true,
                    ImageMetricRevision: ImagePerceptualResultParser.Revision,
                    AvailableMemoryBytes: 8L * 1024 * 1024 * 1024,
                    ScratchUsesMemory: false),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await db.SaveChangesAsync();
        }

        var client = _api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return client;
    }

    [Theory]
    [InlineData(MediaType.Other)]
    [InlineData(MediaType.Music)]
    public async Task Remote_audio_job_ignores_video_saving_percentages_for_claim_budget_and_upload(MediaType mediaType)
    {
        await EnableRemoteWorkers();
        using var worker = await PairMultiMediaWorker($"Audio saving budget {mediaType}");
        var source = new byte[12 * 1024 * 1024];
        Array.Fill(source, (byte)0x31);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library
            {
                Name = $"AudioSaving-{mediaType}",
                Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
                MediaType = mediaType,
                RequireSizeReduction = true,
                MinimumSizeSavingPercent = 50,
                MaximumSizeSavingPercent = 65,
                AudioTargetCodec = "opus",
                WorkPlacement = WorkPlacement.WorkerOnly,
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            _createdLibraries.Add(library.Id);

            Directory.CreateDirectory(library.Path);
            var sourcePath = Path.Combine(library.Path, "track.flac");
            await File.WriteAllBytesAsync(sourcePath, source);

            var media = new MediaFile
            {
                LibraryId = library.Id,
                Path = sourcePath,
                RelativePath = "track.flac",
                MediaKind = MediaKind.Audio,
                AudioCodecs = "flac",
                AudioTrackCount = 1,
                MaxAudioChannels = 2,
                DurationSeconds = 180,
                SizeBytes = source.Length,
                Status = MediaFileStatus.Probed,
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();

            db.Jobs.Add(new Job
            {
                MediaFileId = media.Id,
                LibraryId = library.Id,
                Status = JobStatus.Queued,
                Type = JobType.Normal,
            });
            await db.SaveChangesAsync();
        }

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);

        using (var scope = _api.Services.CreateScope())
        {
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(source.Length - 1, lease.MaxCandidateBytes);
            Assert.Null(lease.MinCandidateBytes);
        }

        // 11 MiB is strictly smaller than the 12 MiB source (passes VerificationEvaluator.SizeReduced),
        // but exceeds 50% saving (6 MiB) + 4 MiB headroom (10 MiB) if the video rule leaks into audio.
        var candidate = new byte[11 * 1024 * 1024];
        Array.Fill(candidate, (byte)0x42);

        using var response = await worker.SendAsync(Upload(leaseId, candidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(candidate.Length, new FileInfo(final).Length);
    }

    [Theory]
    [InlineData(MediaType.Other)]
    [InlineData(MediaType.Photo)]
    public async Task Remote_image_job_ignores_video_saving_percentages_for_claim_budget_and_upload(MediaType mediaType)
    {
        await EnableRemoteWorkers();
        using var worker = await PairMultiMediaWorker($"Image saving budget {mediaType}");
        var source = new byte[12 * 1024 * 1024];
        Array.Fill(source, (byte)0x51);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library
            {
                Name = $"ImageSaving-{mediaType}",
                Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
                MediaType = mediaType,
                RequireSizeReduction = true,
                MinimumSizeSavingPercent = 50,
                MaximumSizeSavingPercent = 65,
                TargetImageFormat = "webp",
                ImageQuality = 80,
                AdaptiveImageQuality = true,
                ImagePerceptualGateEnabled = true,
                MinimumImagePerceptualScore = 85,
                ImageQualityGateEnabled = false,
                WorkPlacement = WorkPlacement.WorkerOnly,
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            _createdLibraries.Add(library.Id);

            Directory.CreateDirectory(library.Path);
            var sourcePath = Path.Combine(library.Path, "photo.png");
            await File.WriteAllBytesAsync(sourcePath, source);

            var media = new MediaFile
            {
                LibraryId = library.Id,
                Path = sourcePath,
                RelativePath = "photo.png",
                MediaKind = MediaKind.Image,
                VideoCodec = "png",
                Width = 32,
                Height = 32,
                PixelFormat = "rgb24",
                FrameCount = 1,
                SizeBytes = source.Length,
                Status = MediaFileStatus.Probed,
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();

            db.Jobs.Add(new Job
            {
                MediaFileId = media.Id,
                LibraryId = library.Id,
                Status = JobStatus.Queued,
                Type = JobType.Normal,
            });
            await db.SaveChangesAsync();
        }

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);

        using (var scope = _api.Services.CreateScope())
        {
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(source.Length - 1, lease.MaxCandidateBytes);
            Assert.Null(lease.MinCandidateBytes);
        }

        // Settle the real remote image perceptual search before delivering the final candidate.
        var toolHash = new string('c', 64);
        var sampleHash = new string('b', 64);
        for (var step = 0; step < 8; step++)
        {
            RemotePerceptualSearchState state;
            using (var scope = _api.Services.CreateScope())
            {
                var json = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                    .JobLeases.Where(l => l.Id == Guid.Parse(leaseId))
                    .Select(l => l.PerceptualSearchStateJson).SingleAsync();
                state = JsonSerializer.Deserialize<RemotePerceptualSearchState>(json!, PerceptualWorkerWork.Json)!;
            }

            if (state.CanEncode)
            {
                break;
            }

            var value = state.AskedValue!.Value;
            RemoteImagePerceptualEvidence ImageEvidence(string hash, double score) => RemoteImagePerceptualEvidence.From(
                new(new(32, 32, false, 0, score, [score]), null, sourceHash, hash, toolHash, 1, MeasurementLocation: "Worker"));
            var report = new RemotePerceptualProbeReport(
                state.Contract.Id,
                "libwebp",
                value,
                sourceHash,
                new(Image: ImageEvidence(sourceHash, 100), ImageMetadata: ImageMetadataResult.Ok(new(false, false))),
                [new(0, value * 10 + 1000, sourceHash, sampleHash, Image: ImageEvidence(sampleHash, value >= 60 ? 90 : 80))],
                EncoderSha256: toolHash);
            using var probe = await worker.PostAsJsonAsync($"/api/workers/leases/{leaseId}/perceptual-probe", report);
            probe.EnsureSuccessStatusCode();
        }

        var candidate = new byte[11 * 1024 * 1024];
        Array.Fill(candidate, (byte)0x62);

        using var response = await worker.SendAsync(Upload(leaseId, candidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(candidate.Length, new FileInfo(final).Length);
    }

    [Theory]
    [InlineData(MediaType.Other)]
    [InlineData(MediaType.Film)]
    public async Task Video_reencode_keeps_minimum_and_maximum_size_saving_budget_unchanged(MediaType mediaType)
    {
        await EnableRemoteWorkers();
        using var worker = await PairMultiMediaWorker($"Video saving budget {mediaType}");
        var source = new byte[12 * 1024 * 1024];
        Array.Fill(source, (byte)0x71);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library
            {
                Name = $"VideoSaving-{mediaType}",
                Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
                MediaType = mediaType,
                MinFileSizeBytes = 1024,
                SkipEfficientSources = false,
                RequireSizeReduction = true,
                MinimumSizeSavingPercent = 50,
                MaximumSizeSavingPercent = 65,
                WorkPlacement = WorkPlacement.WorkerOnly,
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            _createdLibraries.Add(library.Id);

            Directory.CreateDirectory(library.Path);
            var sourcePath = Path.Combine(library.Path, "clip.mkv");
            await File.WriteAllBytesAsync(sourcePath, source);

            var media = new MediaFile
            {
                LibraryId = library.Id,
                Path = sourcePath,
                RelativePath = "clip.mkv",
                MediaKind = MediaKind.Video,
                VideoCodec = "h264",
                Width = 1920,
                Height = 1080,
                DurationSeconds = 60,
                SizeBytes = source.Length,
                Status = MediaFileStatus.Probed,
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();

            db.Jobs.Add(new Job
            {
                MediaFileId = media.Id,
                LibraryId = library.Id,
                Status = JobStatus.Queued,
                Type = JobType.Normal,
                VideoEncoder = "libx265",
            });
            await db.SaveChangesAsync();
        }

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);

        using (var scope = _api.Services.CreateScope())
        {
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>()
                .JobLeases.AsNoTracking().SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(SizeBudget.MaxCandidateBytes(source.Length, true, false, 50), lease.MaxCandidateBytes);
            Assert.Equal(SizeBudget.MinCandidateBytes(source.Length, true, false, 65), lease.MinCandidateBytes);
        }

        // For a video re-encode, 11 MiB exceeds 50% saving (6 MiB) + 4 MiB headroom (10 MiB) -> 413.
        var overBudget = new byte[11 * 1024 * 1024];
        Array.Fill(overBudget, (byte)0x82);

        using var response = await worker.SendAsync(Upload(leaseId, overBudget, sourceHash));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Claim_staging_headroom_for_audio_in_mixed_library_does_not_underestimate_using_video_saving_percent()
    {
        await EnableRemoteWorkers();
        using var worker = await PairMultiMediaWorker("Mixed audio staging check");
        var source = new byte[20 * 1024 * 1024];
        Array.Fill(source, (byte)0x91);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var library = new Library
            {
                Name = "MixedAudioHeadroom",
                Path = Path.Combine(_api.LibraryDirectory, Guid.NewGuid().ToString("N")),
                MediaType = MediaType.Other,
                RequireSizeReduction = true,
                MinimumSizeSavingPercent = 50,
                AudioTargetCodec = "opus",
                WorkPlacement = WorkPlacement.WorkerOnly,
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync();
            _createdLibraries.Add(library.Id);

            Directory.CreateDirectory(library.Path);
            var sourcePath = Path.Combine(library.Path, "album.flac");
            await File.WriteAllBytesAsync(sourcePath, source);

            var media = new MediaFile
            {
                LibraryId = library.Id,
                Path = sourcePath,
                RelativePath = "album.flac",
                MediaKind = MediaKind.Audio,
                AudioCodecs = "flac",
                AudioTrackCount = 1,
                MaxAudioChannels = 2,
                DurationSeconds = 300,
                SizeBytes = source.Length,
                Status = MediaFileStatus.Probed,
            };
            db.MediaFiles.Add(media);
            await db.SaveChangesAsync();

            db.Jobs.Add(new Job
            {
                MediaFileId = media.Id,
                LibraryId = library.Id,
                Status = JobStatus.Queued,
                Type = JobType.Normal,
            });
            await db.SaveChangesAsync();
        }

        var uploadOptions = _api.Services.GetRequiredService<WorkerUploadOptions>();
        var originalProbe = uploadOptions.AvailableFreeSpace;
        try
        {
            // 15 MiB above reserve is enough for 50% of 20 MiB (10 MiB), but not for a valid
            // audio output up to 20 MiB - 1. Claim must defer rather than claim with tight space.
            uploadOptions.AvailableFreeSpace = _ => SettingsStore.DefaultMinFreeDiskBytes + (15L * 1024 * 1024);
            using var claim = await worker.PostAsJsonAsync("/api/workers/claim", new { });
            Assert.Equal(HttpStatusCode.NoContent, claim.StatusCode);
        }
        finally
        {
            uploadOptions.AvailableFreeSpace = originalProbe;
        }
    }

    private sealed class BlockingStream(TaskCompletionSource entered, Task release) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            entered.TrySetResult();
            await release.WaitAsync(cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonSeekableMemoryStream(byte[] bytes) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var available = Math.Min(buffer.Length, bytes.Length - _position);
            if (available <= 0) return 0;
            bytes.AsSpan(_position, available).CopyTo(buffer);
            _position += available;
            return available;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class ObservingStream(byte[] bytes, Action onRead) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            onRead();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class StallAfterPrefixStream(byte[] bytes, int prefixBytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= prefixBytes)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            var remainingPrefix = (int)Math.Min(buffer.Length, prefixBytes - Position);
            return await base.ReadAsync(buffer[..remainingPrefix], cancellationToken);
        }
    }

    private sealed class PacedStream(byte[] bytes, int sliceBytes, TimeSpan delay) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= Length) return 0;
            await Task.Delay(delay, cancellationToken);
            var take = (int)Math.Min(Math.Min(buffer.Length, sliceBytes), Length - Position);
            return await base.ReadAsync(buffer[..take], cancellationToken);
        }
    }
}
