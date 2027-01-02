using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// A server that restarts just as a worker has something to tell it. The server holds the job for five
/// minutes, so nothing finished in that time may be thrown away because one request went unanswered.
/// </summary>
public sealed class ServerOutageTests : IDisposable
{
    private static readonly byte[] Source = Encoding.UTF8.GetBytes("source-bytes");
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "optimisarr-outage", Guid.NewGuid().ToString("N"));
    private readonly FakeWorkerServer _server = new(Source, Convert.ToHexString(SHA256.HashData(Source)).ToLowerInvariant());

    /// <summary>Runs as each request arrives, before the server answers it.</summary>
    private Func<string, Task> _arriving = _ => Task.CompletedTask;

    public ServerOutageTests() => Directory.CreateDirectory(_scratch);

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private static StoredPairing Pairing() => new("https://server.example.com", "secret", 7);

    private static readonly IReadOnlyList<string> Encode = ["-i", "{{input}}", "-c:v", "hevc_nvenc", "{{output}}.mkv"];

    private static QualityRequirement Quality(bool measure) => new(measure, "vmaf_v0.6.1", 1, false, 85, 70, !measure ? [] :
        [["-i", "{{distorted}}", "-i", "{{reference}}", "-lavfi", "[0:v]null[d];[1:v]null[r];[d][r]libvmaf=log_path={{log}}:shortest=1", "-f", "null", "-"]]);

    private static Assignment Job(bool measure = false, bool search = false, bool strict = false, long? maximum = null, long? minimum = null) => new(
        LeaseId: Guid.NewGuid(), JobId: 12, Title: "A film", SourceBytes: Source.Length, VideoEncoder: "hevc_nvenc", Vmaf: "Cpu",
        ExpiresUtc: DateTimeOffset.UtcNow.AddMinutes(5), RenewWithinSeconds: 120, Arguments: Encode, OutputExtension: ".mkv", Quality: Quality(measure),
        Search: search ? new Session.AdaptiveSearchStep(24, [Encode], Quality(measure: true)) : null,
        FullVerification: strict ? new RemoteVerificationContract(1, Guid.NewGuid(), false) : null,
        MaxCandidateBytes: maximum, MinCandidateBytes: minimum);

    private JobRunner Runner(int exitCode = 0, TimeSpan? leaseLifetime = null, Func<string, CancellationToken, Task<string>>? hash = null,
        TimeSpan? retryLimit = null, TimeSpan encodeTakes = default, TimeSpan? stoppingLimit = null, Action? encodeStarts = null)
    {
        var http = new HttpClient(new Arrivals(_server, path => _arriving(path)));
        var pause = TimeSpan.FromMilliseconds(1);
        return new JobRunner(new SidecarClient(http), new JobTransfer(http, pause, retryLimit: retryLimit), new FakeMeasuringTranscoder(exitCode, errorTail: "No space on the encoder")
            { WriteVmafLogs = true, EncodeTakes = encodeTakes, Starting = encodeStarts }, Path.Combine(_scratch, "ffmpeg"), _scratch, () => null, leaseLifetime: leaseLifetime, retryPause: pause, hash: hash, stoppingLimit: stoppingLimit);
    }

    private int Calls(string path) => _server.Calls.Count(call => call.EndsWith(path, StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(CallsThatAStageEndsWith))]
    public async Task A_stage_that_ends_while_the_server_is_away_still_gets_its_answer(string call, HttpStatusCode away)
    {
        _server.Away[call] = 3;
        _server.AwayStatus = away;
        _server.SearchDirection = """{"selectedQuality":24,"arguments":["-i","{{input}}","-c:v","hevc_nvenc","{{output}}.mkv"]}""";
        var job = Job(measure: call == "/quality", search: call == "/quality-probe", strict: call == "/verification",
            maximum: call == "/size-budget-exceeded" ? 1 : null, minimum: call == "/size-budget-undershot" ? 1_000_000 : null);

        var outcome = await Runner().RunAsync(Pairing(), job, CancellationToken.None);

        Assert.Equal(0, _server.Away[call]);
        Assert.True(Calls(call) >= 4, $"asked {Calls(call)} time(s)");
        Assert.False(_server.Released, outcome.Detail);
        if (call.StartsWith("/size-budget", StringComparison.Ordinal))
        {
            Assert.Contains("byte", outcome.Detail);
            return;
        }
        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal("encoded-bytes", Encoding.UTF8.GetString(_server.Delivered));
        if (call == "/quality") Assert.NotNull(_server.QualityBody);
    }

    public static TheoryData<string, HttpStatusCode> CallsThatAStageEndsWith()
    {
        var data = new TheoryData<string, HttpStatusCode>();
        foreach (var call in (string[])["/source", "/quality-probe", "/quality", "/verification", "/size-budget-exceeded", "/size-budget-undershot",
            "/result/offset", "/result", "/result/complete"])
        {
            data.Add(call, HttpStatusCode.BadGateway);
            // Some proxies have no route to a container that is restarting, and say so with their own 404.
            data.Add(call, HttpStatusCode.NotFound);
        }
        return data;
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_job_that_fails_while_the_server_is_away_is_handed_back_with_its_reason(HttpStatusCode away)
    {
        _server.Away["/release"] = 3;
        _server.AwayStatus = away;

        var outcome = await Runner(exitCode: 1).RunAsync(Pairing(), Job(), CancellationToken.None);

        Assert.True(_server.Released);
        Assert.Contains("No space on the encoder", _server.ReleaseBody);
        Assert.Contains("FFmpeg exited with code 1", outcome.Detail);
    }

    [Fact]
    public async Task A_hand_back_the_server_never_hears_is_over_once_it_cannot_still_hold_the_job()
    {
        // An exception here marks the result as unacknowledged, which blocks a planned shutdown until a restart.
        _server.Away["/release"] = int.MaxValue;

        var outcome = await Runner(exitCode: 1, leaseLifetime: TimeSpan.FromSeconds(3)).RunAsync(Pairing(), Job(), CancellationToken.None);

        Assert.True(Calls("/release") > 1);
        Assert.Contains("FFmpeg exited with code 1", outcome.Detail);
    }

    [Fact]
    public async Task A_lease_that_ran_out_while_the_server_was_away_is_not_waited_for_a_second_time()
    {
        // The wait holds a job slot and its working space, and the server may already be offering the job again.
        _server.Away["/verification"] = _server.Away["/release"] = int.MaxValue;
        _server.RenewStatus = HttpStatusCode.BadGateway;

        var outcome = await Runner(leaseLifetime: TimeSpan.FromSeconds(4)).RunAsync(Pairing(), Job(strict: true) with { RenewWithinSeconds = 10 }, CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Equal(1, Calls("/release"));
    }

    [Fact]
    public async Task A_report_that_fails_after_its_lease_has_ended_still_hands_the_job_back()
    {
        // Connecting to a machine that is switched off can take longer to fail than the lease takes to end.
        _server.RenewStatus = HttpStatusCode.Conflict;
        _server.RenewCode = "worker.lease.notHeld";
        _arriving = async path =>
        {
            if (!path.EndsWith("/size-budget-exceeded", StringComparison.Ordinal)) return;
            while (Calls("/renew") == 0) await Task.Delay(20);
            await Task.Delay(500);
            throw new HttpRequestException("No route to host");
        };

        var outcome = await Runner().RunAsync(Pairing(), Job(maximum: 1) with { RenewWithinSeconds = 10 }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(outcome.Delivered);
        Assert.Equal(1, Calls("/release"));
    }

    [Fact]
    public async Task A_hand_back_cut_short_by_stopping_the_worker_is_not_reported_as_heard()
    {
        _server.Away["/release"] = int.MaxValue;
        using var stopping = new CancellationTokenSource();
        _arriving = path => path.EndsWith("/release", StringComparison.Ordinal) && Calls("/release") == 1 ? stopping.CancelAsync() : Task.CompletedTask;

        await Assert.ThrowsAsync<HttpRequestException>(() => Runner(exitCode: 1).RunAsync(Pairing(), Job(), stopping.Token).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(2, Calls("/release"));
        Assert.False(_server.Released);
    }

    [Fact]
    public async Task A_job_the_server_has_already_taken_back_leaves_nothing_to_hand_back()
    {
        _server.ReleaseStatus = HttpStatusCode.Conflict;

        var outcome = await Runner(exitCode: 1).RunAsync(Pairing(), Job(), CancellationToken.None);

        Assert.Equal(1, Calls("/release"));
        Assert.Contains("FFmpeg exited with code 1", outcome.Detail);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task Scores_that_cannot_be_sent_do_not_stop_a_server_that_measures_for_itself(HttpStatusCode status)
    {
        _server.QualityStatus = status;

        var outcome = await Runner(leaseLifetime: TimeSpan.FromMilliseconds(200)).RunAsync(Pairing(), Job(measure: true), CancellationToken.None);

        Assert.True(outcome.Delivered, outcome.Detail);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task Scores_that_cannot_be_sent_hand_the_job_back_to_a_server_that_leaves_measuring_to_its_workers(HttpStatusCode status)
    {
        // Delivered without its scores, the file would fail on a server that never measures it itself.
        _server.QualityStatus = status;

        var outcome = await Runner(leaseLifetime: TimeSpan.FromMilliseconds(200)).RunAsync(Pairing(), Job(measure: true, strict: true), CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Empty(_server.Delivered);
        Assert.True(_server.Released);
    }

    [Fact]
    public async Task A_lease_is_renewed_while_a_whole_film_is_read_to_confirm_it()
    {
        // A film of a hundred gigabytes on a hard disk takes longer to read than the server holds a job for.
        var read = new List<string>();
        async Task<string> UntilRenewed(string path, CancellationToken token)
        {
            read.Add(Path.GetFileName(path));
            for (var renewed = Volatile.Read(ref _server.RenewCalls); Volatile.Read(ref _server.RenewCalls) == renewed;) await Task.Delay(20, token);
            return await JobTransfer.HashAsync(path, token);
        }

        var outcome = await Runner(hash: UntilRenewed).RunAsync(Pairing(), Job(measure: true, strict: true) with { RenewWithinSeconds = 10 }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(40));

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal(["source", "candidate.mkv"], read);
    }

    [Fact]
    public async Task A_candidate_checked_without_scores_is_read_in_a_stage_that_renews()
    {
        var reads = new StageReads();

        var outcome = await Runner(hash: reads.HashAsync).RunAsync(Pairing(), Job(strict: true), CancellationToken.None);

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal(["source", "candidate.mkv"], reads.Names);
        reads.AssertEachHadItsOwnStage();
    }

    [Theory]
    [InlineData("/result")]
    [InlineData("/result/complete")]
    public async Task A_file_the_server_is_busy_with_is_waited_for_and_the_finished_encode_is_kept(string call)
    {
        // A clean-up elsewhere on the server holds its files for a moment. The encode may have taken hours.
        _server.Away[call] = 3;
        (_server.AwayStatus, _server.AwayCode) = (HttpStatusCode.Conflict, "dedupe.reserved");

        var outcome = await Runner().RunAsync(Pairing(), Job(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal(4, Calls(call));
        Assert.Equal(1, Calls("/result/offset"));
        Assert.Equal("encoded-bytes", Encoding.UTF8.GetString(_server.Delivered));
    }

    [Fact]
    public async Task A_file_the_server_never_lets_go_of_is_not_waited_for_without_end()
    {
        _server.Away["/result"] = int.MaxValue;
        (_server.AwayStatus, _server.AwayCode) = (HttpStatusCode.Conflict, "dedupe.reserved");

        var outcome = await Runner(retryLimit: TimeSpan.FromMilliseconds(200)).RunAsync(Pairing(), Job(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(outcome.Delivered);
        Assert.True(_server.Released);
    }

    [Theory]
    [InlineData("worker.result.budgetUnavailable")]
    [InlineData("worker.result.contractMissing")]
    [InlineData("worker.result.evidenceMissing")]
    [InlineData("worker.result.attemptEnded")]
    [InlineData("worker.result.jobNotLeased")]
    [InlineData("worker.lease.notHeld")]
    public async Task A_refusal_that_waiting_cannot_change_hands_the_job_back_at_once(string code)
    {
        _server.Away["/result"] = int.MaxValue;
        (_server.AwayStatus, _server.AwayCode) = (HttpStatusCode.Conflict, code);

        var outcome = await Runner().RunAsync(Pairing(), Job(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(outcome.Delivered);
        Assert.Equal(1, Calls("/result"));
        Assert.True(_server.Released);
    }

    [Theory]
    [InlineData("worker.result.offsetMismatch")]
    [InlineData("worker.result.uploadChanged")]
    public async Task A_server_that_refuses_the_same_place_again_and_again_ends_the_delivery(string code)
    {
        // A part the server has lost is refused this way for good, and each try sends eight megabytes.
        _server.Away["/result"] = int.MaxValue;
        (_server.AwayStatus, _server.AwayCode) = (HttpStatusCode.Conflict, code);

        var outcome = await Runner().RunAsync(Pairing(), Job(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(outcome.Delivered);
        Assert.InRange(Calls("/result"), 2, 5);
        Assert.True(_server.Released);
    }

    [Fact]
    public async Task A_worker_stopped_during_an_encode_hands_the_job_back_and_says_nothing_against_it()
    {
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => Runner(encodeTakes: TimeSpan.FromMinutes(5)).RunAsync(Pairing(), Job(), stopping.Token))
            .WaitAsync(TimeSpan.FromSeconds(20)));

        // A release is counted as this worker refusing the file, and makes its next offer wait.
        Assert.Equal(1, Calls("/interrupted"));
        Assert.Equal(0, Calls("/release"));
        Assert.Empty(Directory.GetDirectories(_scratch));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_encoder_that_ends_because_the_worker_is_stopping_is_not_a_failure_of_the_file(bool search)
    {
        // Ctrl+C and a Windows shutdown reach FFmpeg as well, so it can be gone before its worker ends it.
        using var stopping = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Runner(exitCode: 255, encodeStarts: stopping.Cancel)
            .RunAsync(Pairing(), Job(search: search), stopping.Token).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(1, Calls("/interrupted"));
        Assert.Equal(0, Calls("/release"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stopping_worker_asks_a_server_that_is_away_only_once_and_then_ends(bool silently)
    {
        _server.Away["/interrupted"] = int.MaxValue;
        if (silently) _arriving = path => path.EndsWith("/interrupted", StringComparison.Ordinal) ? Task.Delay(Timeout.Infinite) : Task.CompletedTask;
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => Runner(encodeTakes: TimeSpan.FromMinutes(5), stoppingLimit: TimeSpan.FromMilliseconds(300)).RunAsync(Pairing(), Job(), stopping.Token))
            .WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(silently ? 0 : 1, Calls("/interrupted"));
        Assert.Empty(Directory.GetDirectories(_scratch));
    }

    [Theory]
    [InlineData("/size-budget-exceeded")]
    [InlineData("/size-budget-undershot")]
    public async Task A_verdict_on_its_way_when_the_worker_stops_still_arrives(string call)
    {
        // Lost, the same hours would be spent again to reach the same answer.
        using var stopping = new CancellationTokenSource();
        _arriving = async path =>
        {
            if (!path.EndsWith(call, StringComparison.Ordinal)) return;
            await stopping.CancelAsync();
            await Task.Delay(200);
        };
        var job = call == "/size-budget-exceeded" ? Job(maximum: 1) : Job(minimum: 1_000_000);

        var outcome = await Runner().RunAsync(Pairing(), job, stopping.Token).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(1, Calls(call));
        Assert.Equal(0, Calls("/interrupted"));
        Assert.Contains("byte", outcome.Detail);
    }

    [Fact]
    public async Task A_lease_the_server_ends_stops_the_wait_for_an_answer()
    {
        _server.Away["/verification"] = int.MaxValue;
        _server.RenewStatus = HttpStatusCode.Conflict;
        _server.RenewCode = "worker.lease.notHeld";

        var outcome = await Runner().RunAsync(Pairing(), Job(strict: true) with { RenewWithinSeconds = 1 }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(outcome.Delivered);
        Assert.Empty(_server.Delivered);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_source_the_server_itself_refuses_is_not_asked_for_again(HttpStatusCode status)
    {
        using var http = new HttpClient(new Answers(_ => new HttpResponseMessage(status)
            { Content = new StringContent("""{"code":"worker.source.missing","error":"Gone."}""", Encoding.UTF8, "application/json") }));

        var problem = await Assert.ThrowsAsync<SidecarException>(() => new JobTransfer(http, TimeSpan.FromMilliseconds(1))
            .FetchSourceAsync(Pairing(), Guid.NewGuid(), Path.Combine(_scratch, "source")).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.False(problem.Recoverable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_download_cut_off_part_way_carries_on_from_what_has_arrived(bool silently)
    {
        // A server that loses its power never closes the connection, so nothing says that no more will come.
        var asked = new List<long?>();
        using var http = new HttpClient(new Answers(request =>
        {
            var from = request.Headers.Range?.Ranges.Single().From;
            asked.Add(from);
            var response = new HttpResponseMessage(from is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = from is null ? new StreamContent(new CutOff(Source[..5], silently)) : new ByteArrayContent(Source[(int)from..]),
            };
            response.Headers.Add("X-Optimisarr-Source-Sha256", "declared");
            return response;
        }));
        var destination = Path.Combine(_scratch, "source");

        var hash = await new JobTransfer(http, TimeSpan.FromMilliseconds(1), longestSilence: TimeSpan.FromMilliseconds(300))
            .FetchSourceAsync(Pairing(), Guid.NewGuid(), destination).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal([null, 5], asked);
        Assert.Equal(Source, await File.ReadAllBytesAsync(destination));
        Assert.Equal("declared", hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_download_is_given_up_only_when_nothing_new_has_arrived_for_as_long_as_the_server_holds_a_job(bool moves)
    {
        // Hours of a large film can be cut off more than once. Only the time since the last new byte counts.
        using var http = new HttpClient(new Answers(request =>
        {
            var from = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            return new HttpResponseMessage(from == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = from + 1 == Source.Length ? new ByteArrayContent(Source[from..]) : new StreamContent(new CutOff(moves ? [Source[from]] : [])),
            };
        }));
        var destination = Path.Combine(_scratch, "source");
        var fetch = new JobTransfer(http, TimeSpan.FromMilliseconds(40), retryLimit: TimeSpan.FromMilliseconds(100))
            .FetchSourceAsync(Pairing(), Guid.NewGuid(), destination).WaitAsync(TimeSpan.FromSeconds(20));

        if (moves)
        {
            await fetch;
            Assert.Equal(Source, await File.ReadAllBytesAsync(destination));
        }
        else
        {
            await Assert.ThrowsAsync<SidecarException>(() => fetch);
        }
    }

    [Fact]
    public void A_transfer_with_no_time_limit_notices_a_server_that_has_gone()
    {
        using var socket = JobTransfer.OpenSocket();

        Assert.NotEqual(0, socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
        Assert.Equal(30, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime));
        Assert.Equal(10, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval));
        if (!OperatingSystem.IsWindows() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
            Assert.Equal(3, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount));
    }

    private sealed class Arrivals(HttpMessageHandler server, Func<string, Task> arriving) : DelegatingHandler(server)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await arriving(request.RequestUri!.AbsolutePath).WaitAsync(cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    /// <summary>A response whose connection drops, or falls silent for good, once these bytes have been read.</summary>
    private sealed class CutOff(byte[] bytes, bool silently = false) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
            if (silently) await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new HttpIOException(HttpRequestError.ResponseEnded);
        }
    }
}
