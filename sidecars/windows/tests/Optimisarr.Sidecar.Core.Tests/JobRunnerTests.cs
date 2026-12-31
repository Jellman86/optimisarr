using System.Net;
using System.Text;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// One job from claim to delivery, with a fake server and a fake encoder. What is pinned here is
/// what happens when something goes wrong part-way, because those paths are the ones that decide
/// whether a bad night costs one job or fills a disk and delivers rubbish.
/// </summary>
public sealed class JobRunnerTests : IDisposable
{
    private readonly string _scratch = Path.Combine(
        Path.GetTempPath(), "optimisarr-jobtests", Guid.NewGuid().ToString("N"));

    // The work folder exists before any job does: the service creates and checks it at start, and
    // a job's own folder is only ever created inside it.
    public JobRunnerTests() => Directory.CreateDirectory(_scratch);

    private static Assignment Assignment() => new(
        LeaseId: Guid.NewGuid(),
        JobId: 5888,
        Title: "The Dinosaurs - S01E01",
        SourceBytes: 13,
        VideoEncoder: "hevc_nvenc",
        Vmaf: "Cpu",
        ExpiresUtc: DateTimeOffset.UtcNow.AddMinutes(5),
        RenewWithinSeconds: 120,
        Arguments: ["-i", "{{input}}", "-c:v", "hevc_nvenc", "{{output}}.mkv"],
        OutputExtension: ".mkv",
        Quality: new QualityRequirement(false, "", 1, false, 0, 0, []));

    private static StoredPairing Pairing() => new("https://server.example.com", "secret", 7);

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task A_terminal_delivery_offset_refusal_releases_the_lease_and_removes_scratch(HttpStatusCode status)
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { OffsetStatus = status };
        using var http = new HttpClient(server);
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(), "ffmpeg.exe", _scratch, () => null);
        // Bound a hung fixture without assuming filesystem latency on a loaded Windows host.
        // The single offset request below proves that terminal refusals are never retried.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await runner.RunAsync(Pairing(), Assignment(), deadline.Token);
        Assert.False(outcome.Delivered);
        Assert.Single(server.Calls, c => c.EndsWith("/result/offset"));
        Assert.Contains(server.Calls, c => c.EndsWith("/release"));
        Assert.Empty(Directory.GetDirectories(_scratch));
    }

    [Fact]
    public async Task A_413_chunk_refusal_is_never_retried_and_removes_scratch()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { PatchStatus = HttpStatusCode.RequestEntityTooLarge };
        using var http = new HttpClient(server);
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http, retryPause: TimeSpan.FromMilliseconds(10)),
            new FakeMeasuringTranscoder(), "ffmpeg.exe", _scratch, () => null);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await runner.RunAsync(Pairing(), Assignment(), deadline.Token);

        Assert.False(outcome.Delivered);
        Assert.Single(server.Calls, c => c.StartsWith("PATCH ", StringComparison.Ordinal) && c.EndsWith("/result", StringComparison.Ordinal));
        Assert.Contains(server.Calls, c => c.EndsWith("/release", StringComparison.Ordinal));
        Assert.Empty(Directory.GetDirectories(_scratch));
    }

    [Fact]
    public async Task Persistent_507_insufficient_storage_hands_back_via_capacity_unavailable_after_bounded_retries()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { PatchStatus = HttpStatusCode.InsufficientStorage };
        using var http = new HttpClient(server);
        var runner = new JobRunner(
            new SidecarClient(http),
            new JobTransfer(http, retryPause: TimeSpan.FromMilliseconds(10), maxInsufficientStorageAttempts: 3),
            new FakeMeasuringTranscoder(), "ffmpeg.exe", _scratch, () => null);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await runner.RunAsync(Pairing(), Assignment(), deadline.Token);

        Assert.False(outcome.Delivered);
        Assert.True(outcome.CapacityBlocked);
        Assert.Equal(3, server.Calls.Count(c => c.StartsWith("PATCH ", StringComparison.Ordinal) && c.EndsWith("/result", StringComparison.Ordinal)));
        Assert.Contains(server.Calls, c => c.EndsWith("/capacity-unavailable", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, c => c.EndsWith("/release", StringComparison.Ordinal));
        Assert.Empty(Directory.GetDirectories(_scratch));
    }

    [Fact]
    public async Task A_failed_encode_tells_the_server_what_ffmpeg_said_when_it_hands_the_job_back()
    {
        // Boothby failed two episodes the same way 20 times each and the server never knew why:
        // the hand-back carried nothing. FFmpeg's explanation is at the end of its output.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        using var http = new HttpClient(server);
        const string tail = "frame=25697 fps=442\n[vost#0:0/hevc_qsv @ 0x5626] Non-monotonic DTS; previous: 16507520, "
            + "current: 16444160; Error submitting a packet to the muxer: Invalid argument\nConversion failed!";
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(exitCode: 234, errorTail: tail), "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment(), CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains(server.Calls, c => c.EndsWith("/release", StringComparison.Ordinal));
        Assert.NotNull(server.ReleaseBody);
        var failure = System.Text.Json.JsonDocument.Parse(server.ReleaseBody!).RootElement.GetProperty("failure").GetString();
        Assert.Contains("code 234", failure);
        Assert.Contains("Non-monotonic DTS", failure);
    }

    [Fact]
    public async Task Monitor_progress_arrives_before_a_short_encode_finishes_without_waiting_for_lease_renewal()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        using var http = new HttpClient(server);
        var observed = new List<MonitorJob>();
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(), "ffmpeg.exe", _scratch, () => null, observe: observed.Add);
        await runner.RunAsync(Pairing(), Assignment(), CancellationToken.None);
        Assert.Contains(observed, job => job.Stage == RemoteStage.Encoding && job.EncodedSeconds == 12.5);
    }

    [Fact]
    public async Task A_command_naming_a_file_on_this_machine_is_refused_and_the_job_handed_back()
    {
        // The contract reaching the runner, not merely existing. As LocalSystem this would have
        // read whatever it was pointed at; the source is fetched and then the command is checked,
        // so the refusal costs a download and nothing else.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var http = new HttpClient(server);
        var transcoder = new FakeMeasuringTranscoder();
        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http), transcoder,
            "ffmpeg.exe", _scratch, () => null);

        var assignment = Assignment() with
        {
            Arguments = ["-i", @"C:\Windows\System32\config\SAM", "-c:v:0", "hevc_nvenc", "{{output}}.mkv"],
        };

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("refused", outcome.Detail, StringComparison.OrdinalIgnoreCase);
        // Never started. An encode that ran and was then judged would already have done the damage.
        Assert.DoesNotContain(transcoder.AllRuns, run => run.Contains("hevc_nvenc"));
        Assert.False(server.Completed);
    }

    [Fact]
    public async Task A_job_is_fetched_encoded_and_delivered()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var hash = Hash(source);
        var server = new FakeWorkerServer(source, hash);
        var http = new HttpClient(server);
        var assignment = Assignment();
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(0, candidate), "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.True(outcome.Delivered);
        Assert.True(server.Completed);
        Assert.Equal("encoded-bytes", Encoding.UTF8.GetString(server.Delivered));
        // Scratch is never left behind: a worker keeping every source it was sent fills a disk.
        Assert.False(Directory.Exists(Path.Combine(_scratch, $"job-{assignment.JobId}")));
    }

    [Fact]
    public async Task An_exceeded_size_budget_reports_a_terminal_failure_instead_of_releasing_the_job()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var http = new HttpClient(server);
        var transcoder = new FakeMeasuringTranscoder { SizeBudgetExceededAtBytes = 13 };
        var assignment = Assignment() with { MaxCandidateBytes = 12 };
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http),
            transcoder, "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("Size saving", outcome.Detail);
        Assert.Equal(12, transcoder.LastSizeBudget!.MaxBytes);
        Assert.Contains(server.Calls, call => call.EndsWith("/size-budget-exceeded", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        Assert.False(server.Completed);
    }

    [Fact]
    public async Task A_finished_candidate_over_budget_is_rejected_before_quality_work_or_upload()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var transcoder = new FakeMeasuringTranscoder(0);
        var runner = new JobRunner(new SidecarClient(new HttpClient(server)), new JobTransfer(new HttpClient(server)),
            transcoder, "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment() with { MaxCandidateBytes = 12 }, CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("Size saving", outcome.Detail);
        Assert.Contains(server.Calls, call => call.EndsWith("/size-budget-exceeded", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        Assert.False(server.Completed);
        Assert.Single(transcoder.AllRuns);
    }

    [Fact]
    public async Task A_finished_candidate_below_its_floor_is_rejected_before_quality_work_or_upload()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var transcoder = new FakeMeasuringTranscoder(0);
        var runner = new JobRunner(new SidecarClient(new HttpClient(server)), new JobTransfer(new HttpClient(server)),
            transcoder, "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment() with { MinCandidateBytes = 14 }, CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("Compression ceiling", outcome.Detail);
        Assert.Contains(server.Calls, call => call.EndsWith("/size-budget-undershot", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        Assert.False(server.Completed);
        Assert.Single(transcoder.AllRuns);
    }

    [Fact]
    public async Task A_source_that_did_not_arrive_intact_is_never_encoded()
    {
        // The server declares a hash that will not match what it actually sent. Encoding anyway
        // would spend an hour producing a candidate the server refuses for the wrong source.
        var server = new FakeWorkerServer(Encoding.UTF8.GetBytes("truncated"), Hash(Encoding.UTF8.GetBytes("whole")));
        var http = new HttpClient(server);
        var transcoder = new FakeMeasuringTranscoder(0, null);

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            transcoder, "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment(), CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("hash mismatch", outcome.Detail);
        Assert.Null(transcoder.Arguments);   // never ran
        Assert.Contains(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_encode_gives_the_job_back_with_the_reason()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var http = new HttpClient(server);

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(1, null, "Error while opening encoder for output stream"),
            "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment(), CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("Error while opening encoder", outcome.Detail);
        // Handed back at once rather than left to lapse, so the queue can try elsewhere.
        Assert.Contains(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_encode_that_claims_success_but_produces_nothing_is_not_delivered()
    {
        // Exit code zero is not proof of a file. Delivering nothing would leave the server waiting
        // on an upload that never comes.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var http = new HttpClient(server);

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(0) { ProducesNothing = true },
            "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), Assignment(), CancellationToken.None);

        Assert.False(outcome.Delivered);
        Assert.Contains("no candidate file", outcome.Detail);
        Assert.False(server.Completed);
    }

    [Fact]
    public async Task The_server_chose_the_encode_and_only_the_paths_are_this_machines()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source));
        var http = new HttpClient(server);
        var assignment = Assignment();
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");
        var transcoder = new FakeMeasuringTranscoder(0, candidate);

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            transcoder, "ffmpeg.exe", _scratch, () => null);

        await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        // The encoder and its flags are untouched; only the two paths were filled in.
        Assert.Contains("-c:v", transcoder.Arguments!);
        Assert.Contains("hevc_nvenc", transcoder.Arguments!);
        Assert.DoesNotContain(transcoder.Arguments!, argument => argument.Contains("{{"));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    // Some proxies have no route to a container that is restarting, and say so with their own 404.
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_server_that_blinks_does_not_throw_away_the_encode(HttpStatusCode answer)
    {
        // A deployment restarts the container, the proxy answers 503 for a while, and every encode
        // running at that moment used to be abandoned mid-way. The lease is only really gone when the
        // server says so or when it has lasted as long as it can unrenewed. That is minutes longer
        // than how often the server wants to hear from a worker, which this server puts at a second.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { RenewStatus = answer };
        var http = new HttpClient(server);
        var assignment = Assignment() with { RenewWithinSeconds = 1 };
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            // Long enough to outlast a renewal attempt, short enough to stay inside the lease.
            new FakeMeasuringTranscoder(0, candidate) { EncodeTakes = TimeSpan.FromSeconds(7) },
            "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.True(server.RenewCalls > 0, "the test proves nothing if no renewal was attempted");
        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.True(server.Completed);
    }

    [Fact]
    public async Task A_renewal_that_is_never_answered_is_tried_again()
    {
        // A host that reboots drops the request instead of refusing it, so the worker's own time limit
        // ends it. That is one renewal that did not happen, not a sign that the stage is over.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { UnansweredRenewals = 1 };
        using var http = new HttpClient(server) { Timeout = TimeSpan.FromSeconds(1) };
        var assignment = Assignment() with { RenewWithinSeconds = 1 };
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            // The first renewal is due after five seconds and the next about six seconds later.
            new FakeMeasuringTranscoder(0, candidate) { EncodeTakes = TimeSpan.FromSeconds(13) },
            "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.True(server.RenewCalls >= 2, $"the worker asked {server.RenewCalls} time(s)");
        Assert.True(outcome.Delivered, outcome.Detail);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "worker.lease.lapsed")]
    // Stop and remove in the queue deletes the job, and its lease with it.
    [InlineData(HttpStatusCode.NotFound, "worker.lease.notFound")]
    public async Task A_lease_the_server_says_is_gone_stops_the_encode_at_once(HttpStatusCode answer, string code)
    {
        // The other half of the same rule, and the one that must not be softened by it: a 409 is
        // the server saying this job belongs to someone else now, and finishing the encode would
        // burn a machine's evening on something nobody will accept.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { RenewStatus = answer, RenewCode = code };
        var http = new HttpClient(server);
        var assignment = Assignment() with { RenewWithinSeconds = 10 };
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            // Far longer than the window: if the encode is allowed to finish, this test hangs
            // around for a minute and fails on the assertion below rather than on a timeout.
            new FakeMeasuringTranscoder(0, candidate) { EncodeTakes = TimeSpan.FromSeconds(60) },
            "ffmpeg.exe", _scratch, () => null);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);
        clock.Stop();

        Assert.False(outcome.Delivered);
        Assert.False(server.Completed);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"the encode ran on regardless: {clock.Elapsed}");
    }

    [Fact]
    public async Task A_finished_candidate_is_not_thrown_away_because_the_server_is_restarting()
    {
        // PICARD's own words, from the evening this was found:
        //
        //     Job 5960: quality evidence accepted, so the server need not measure
        //     Job 5960: delivering
        //     Job 5960: Delivering the candidate failed (HTTP 502).
        //
        // A complete encode, measured, accepted, and binned — because a deployment restarted the
        // container while the bytes were going up. Delivery is resumable; a blink should cost a
        // pause.
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var server = new FakeWorkerServer(source, Hash(source)) { DeliveryFailuresRemaining = 4 };
        var http = new HttpClient(server);
        var assignment = Assignment();
        var candidate = Path.Combine(_scratch, $"job-{assignment.JobId}", "candidate.mkv");

        var runner = new JobRunner(
            new SidecarClient(http), new JobTransfer(http),
            new FakeMeasuringTranscoder(0, candidate), "ffmpeg.exe", _scratch, () => null);

        var outcome = await runner.RunAsync(Pairing(), assignment, CancellationToken.None);

        Assert.True(server.DeliveryRefusals > 0, "the test proves nothing if the server never blinked");
        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.True(server.Completed);
        // Every byte, once. A resumed delivery that restarted from zero would deliver more.
        Assert.Equal("encoded-bytes", Encoding.UTF8.GetString(server.Delivered));
    }

    private static string Hash(byte[] data) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }
}
