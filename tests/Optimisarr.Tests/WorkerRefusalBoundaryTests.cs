using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Optimisarr.Api.Deduplication;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Workers;
using Optimisarr.Data;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Tests;

/// <summary>
/// The Windows and Linux worker's own code against this server's own routes. What a refusal means to a
/// worker depends on the code the server sends with it, and a fake of either side cannot show that the two agree.
/// </summary>
public sealed partial class WorkerResultUploadTests
{
    /// <summary>Sees each request of a worker, and can lose the server's answer to it.</summary>
    private sealed class WorkerConnection : DelegatingHandler
    {
        public readonly List<string> Calls = [];
        public Action<string>? Arriving;
        public Func<string, bool>? LoseAnswer;

        public int Count(string call) => Calls.Count(made => made.EndsWith(call, StringComparison.Ordinal));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            lock (Calls) Calls.Add(call);
            Arriving?.Invoke(call);
            var response = await base.SendAsync(request, cancellationToken);
            return LoseAnswer?.Invoke(call) == true ? throw new HttpRequestException("The connection was reset.") : response;
        }
    }

    private async Task DeliverThroughAsync(HttpClient worker, WorkerConnection connection, string leaseId, string sourceHash, TimeSpan? retryLimit = null)
    {
        var candidate = Path.Combine(Path.GetTempPath(), $"optimisarr-refusal-{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(candidate, CandidateBytes);
        try
        {
            using var http = _api.CreateDefaultClient(connection);
            var pairing = new StoredPairing(http.BaseAddress!.ToString(), worker.DefaultRequestHeaders.Authorization!.Parameter!, 1);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await new JobTransfer(http, TimeSpan.FromMilliseconds(20), retryLimit: retryLimit)
                .DeliverAsync(pairing, Guid.Parse(leaseId), candidate, sourceHash, cancellationToken: deadline.Token);
        }
        finally { File.Delete(candidate); }
    }

    [Theory]
    [InlineData("/result")]
    [InlineData("/result/complete")]
    public async Task A_worker_waits_for_another_operation_to_let_go_of_its_file_and_then_delivers(string heldAt)
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Waits for a reserved file");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var claims = _api.Services.GetRequiredService<FileOperationClaims>();
        IDisposable? held = null;
        var connection = new WorkerConnection();
        connection.Arriving = call =>
        {
            if (!call.EndsWith(heldAt, StringComparison.Ordinal)) return;
            if (connection.Count(heldAt) == 1) held = claims.TryAcquire(FileOperationClaims.Keys(int.MaxValue, final));
            else if (connection.Count(heldAt) == 4) held!.Dispose();
        };

        try { await DeliverThroughAsync(worker, connection, leaseId, sourceHash); }
        finally { held?.Dispose(); }

        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));
        Assert.Equal(4, connection.Count(heldAt));
        Assert.Equal(1, connection.Count("/result/offset"));
    }

    [Fact]
    public async Task A_worker_stops_sending_to_a_server_that_has_lost_the_part_it_held()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Lost staging");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (_, staging) = await DeliveryPathsAsync(leaseId);
        (await worker.SendAsync(Chunk(leaseId, CandidateBytes[..5], 0))).EnsureSuccessStatusCode();
        File.Delete(staging);
        var connection = new WorkerConnection();

        var problem = await Assert.ThrowsAsync<SidecarException>(() => DeliverThroughAsync(worker, connection, leaseId, sourceHash));

        Assert.False(problem.Recoverable);
        Assert.InRange(connection.Count("/result"), 1, 5);
    }

    [Fact]
    public async Task A_part_whose_answer_was_lost_is_not_sent_again()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Lost answer");
        await QueueAJob();
        var (leaseId, sourceHash) = await ClaimAndFetch(worker);
        var (final, _) = await DeliveryPathsAsync(leaseId);
        var connection = new WorkerConnection();
        connection.LoseAnswer = call => call.StartsWith("PATCH", StringComparison.Ordinal) && connection.Count("/result") == 1;

        await DeliverThroughAsync(worker, connection, leaseId, sourceHash);

        Assert.Equal(CandidateBytes, await File.ReadAllBytesAsync(final));
        Assert.Equal(2, connection.Count("/result"));
    }

    /// <summary>An encode that runs until the worker is stopped.</summary>
    private sealed class EndlessEncode(Action started) : ITranscoder
    {
        public async Task<TranscodeResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, IProgress<double>? encodedSeconds,
            CancellationToken cancellationToken, OutputSizeBudget? sizeBudget = null)
        {
            started();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new System.Diagnostics.UnreachableException();
        }

        public Task<ProbeResult> ProbeAsync(string ffprobe, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new ProbeResult(1, ""));
    }

    [Fact]
    public async Task A_worker_stopped_during_an_encode_gives_its_job_back_at_once_and_may_have_it_again()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Stopped during an encode");
        await QueueAJob();
        var scratch = Directory.CreateTempSubdirectory("optimisarr-stopped-").FullName;
        try
        {
            var connection = new WorkerConnection();
            using var http = _api.CreateDefaultClient(connection);
            var pairing = new StoredPairing(http.BaseAddress!.ToString(), worker.DefaultRequestHeaders.Authorization!.Parameter!, 1);
            var client = new SidecarClient(http);
            var assignment = (await client.ClaimAsync(pairing))!;
            using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var runner = new JobRunner(client, new JobTransfer(http), new EndlessEncode(stopping.Cancel), "ffmpeg", scratch, () => null);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(pairing, assignment with { Search = null }, stopping.Token));

            using var scope = _api.Services.CreateScope();
            var lease = await scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>().JobLeases.AsNoTracking()
                .Include(l => l.Job).SingleAsync(l => l.Id == assignment.LeaseId);
            Assert.Equal((LeaseState.Released, LeaseEndReason.WorkerInterrupted, JobStatus.Queued), (lease.State, lease.EndReason, lease.Job!.Status));
            Assert.Equal(assignment.JobId, (await client.ClaimAsync(pairing))?.JobId);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public async Task What_this_server_says_of_a_lease_or_an_address_it_does_not_know_is_what_a_worker_looks_for()
    {
        await EnableRemoteWorkers();
        using var worker = await PairWorker("Unknown lease");
        var folder = Directory.CreateTempSubdirectory("optimisarr-unknown-").FullName;
        try
        {
            var client = new SidecarClient(worker, new JobLogSpool(folder));
            client.Log.ServerWants("Normal");
            using (client.Log.Open(Guid.NewGuid(), null)) JobLogWriter.Say("encode", "For a job that was removed");
            await client.SendLogAsync(new(worker.BaseAddress!.ToString(), worker.DefaultRequestHeaders.Authorization!.Parameter!, 1), TimeSpan.FromSeconds(10), default);
            Assert.Empty(Directory.GetFiles(folder));

            // A worker stops sending its own log for good after this answer, so it must never be mistaken for a proxy's.
            using var unknown = await worker.PostAsJsonAsync("/api/workers/leases/an-address-of-a-later-version", new { });
            Assert.True(unknown.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, unknown.StatusCode.ToString());
            Assert.Empty(await unknown.Content.ReadAsStringAsync());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
