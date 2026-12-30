using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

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
    public async Task Single_shot_upload_exceeding_budget_is_rejected_cleaned_up_and_remains_retryable(bool sendContentLength)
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

        // No candidate promoted and no partial file left behind; source and lease remain intact.
        Assert.False(File.Exists(final));
        var workDir = Path.GetDirectoryName(final)!;
        if (Directory.Exists(workDir))
        {
            Assert.Empty(Directory.GetFiles(workDir, $"remote-*.{Guid.Parse(leaseId):N}*.partial"));
        }

        using (var check = _api.Services.CreateScope())
        {
            var db = check.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.AsNoTracking().Include(l => l.Job).ThenInclude(j => j!.MediaFile)
                .SingleAsync(l => l.Id == Guid.Parse(leaseId));
            Assert.Equal(LeaseState.Held, lease.State);
            Assert.Equal(JobStatus.Leased, lease.Job!.Status);
            Assert.Null(lease.ResultUploadGeneration);
            Assert.Null(lease.ResultUploadPath);
            Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(lease.Job.MediaFile!.Path));
        }

        // Safe retry semantics: a valid smaller upload on the same held lease still succeeds.
        using var retry = await worker.SendAsync(Upload(leaseId, CandidateBytes, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));

        // The operator sees why the oversized upload was rejected on the worker's card.
        using var workers = await Admin().GetAsync("/api/workers");
        var card = (await workers.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray()
            .Single(w => w.GetProperty("name").GetString() == workerName
                && w.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
        Assert.Contains("upload budget", card.GetProperty("lastProblem").GetString());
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
        // 413 triggers CleanupInterruptedUploadAsync while the reservation is held.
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
            // Cleanup was fenced by the dedupe reservation, so the valid 4 MiB prefix stays intact.
            var retained = Assert.Single(Directory.GetFiles(workDir, Path.GetFileName(final) + ".*.partial"));
            Assert.Equal(triggerAt, new FileInfo(retained).Length);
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
    public async Task Resumable_chunks_and_overlaps_cannot_grow_staged_bytes_past_budget()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Resumable budget");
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

        // Over-limit append with Content-Length is rejected before writing.
        var tooLarge = new byte[remaining + 1];
        Array.Fill(tooLarge, (byte)0x44);
        using (var rejected = await worker.SendAsync(Chunk(leaseId, tooLarge, stagedSoFar)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
            var error = await rejected.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("worker.result.payloadTooLarge", error.GetProperty("code").GetString());
            Assert.Equal(stagedSoFar, new FileInfo(staging).Length);
        }

        // Over-limit append without Content-Length (chunked stream) also cannot grow staged bytes past budget.
        using (var streamRejected = await worker.SendAsync(StreamingChunk(leaseId, tooLarge, stagedSoFar)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streamRejected.StatusCode);
            Assert.Equal(stagedSoFar, new FileInfo(staging).Length);
        }

        // Replayed, overlapping, and sparse-offset chunks cannot grow staged bytes either.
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

        // Offset query still reports the true prefix; an exact-fit final chunk succeeds.
        using (var offsetResponse = await worker.GetAsync($"/api/workers/leases/{leaseId}/result/offset"))
        {
            Assert.Equal(stagedSoFar, (await offsetResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bytes").GetInt64());
        }

        var exactTail = new byte[remaining];
        Array.Fill(exactTail, (byte)0x55);
        (await worker.SendAsync(Chunk(leaseId, exactTail, stagedSoFar))).EnsureSuccessStatusCode();
        Assert.Equal(maxBytes, new FileInfo(staging).Length);

        // One single extra byte beyond the exact budget is rejected and does not modify staging.
        using (var oneByteOver = await worker.SendAsync(Chunk(leaseId, new byte[] { 0x66 }, maxBytes)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oneByteOver.StatusCode);
            Assert.Equal(maxBytes, new FileInfo(staging).Length);
        }

        var assembled = new byte[maxBytes];
        firstHalf.CopyTo(assembled, 0);
        secondHalf.CopyTo(assembled, firstHalf.Length);
        exactTail.CopyTo(assembled, stagedSoFar);

        using var complete = await worker.SendAsync(Complete(leaseId, sourceHash, Sha256(assembled)));
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
        Assert.Equal(maxBytes, new FileInfo(final).Length);
    }

    [Fact]
    public async Task Completing_an_already_oversized_staging_file_is_refused()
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stalled_upload_stream_hits_idle_read_timeout_with_safe_cleanup_and_resume(bool resumable)
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Idle timeout");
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
    public async Task Intentionally_expanding_output_with_size_gate_disabled_succeeds_above_size_saving_cap()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Size-gate off");
        await QueueJobWithSourceAsync(SourceBytes, requireSizeReduction: false);

        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var snapshot = await Snapshot(leaseId);
        Assert.Equal(CandidateUploadBudgetMode.Expanding, snapshot.Budget!.Mode);

        // 5 MiB exceeds the 4 MiB + 4095 size-saving budget for a 4 KiB source, but is well
        // within the bounded expanding ceiling when RequireSizeReduction is off.
        var expandedCandidate = new byte[5 * 1024 * 1024];
        Array.Fill(expandedCandidate, (byte)0x4C);

        using var response = await worker.SendAsync(Upload(leaseId, expandedCandidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(expandedCandidate.Length, new FileInfo(final).Length);
    }

    [Fact]
    public async Task Intentionally_expanding_super_resolution_output_succeeds_above_size_saving_cap()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Super-res expand");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);

        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
            var lease = await db.JobLeases.Include(l => l.Job).ThenInclude(j => j!.MediaFile)
                .ThenInclude(f => f!.Library)
                .SingleAsync(l => l.Id == Guid.Parse(leaseId));
            lease.Job!.SuperResolutionApplied = true;
            lease.Job.MediaFile!.Library!.SuperResolutionScale = 2;
            await db.SaveChangesAsync();
        }

        var snapshot = await Snapshot(leaseId);
        Assert.Equal(CandidateUploadBudgetMode.SuperResolution, snapshot.Budget!.Mode);

        var upscaledCandidate = new byte[5 * 1024 * 1024];
        Array.Fill(upscaledCandidate, (byte)0x5D);

        using var response = await worker.SendAsync(Upload(leaseId, upscaledCandidate, sourceHash));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(upscaledCandidate.Length, new FileInfo(final).Length);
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
}
