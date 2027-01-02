using System.Net;
using System.Text;
using System.Text.Json;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// An upscale from claim to delivery with real child processes: a decoder, an engine run per batch and
/// an encoder. The contract comes from the server's planner, and the server is the usual fake.
/// </summary>
public sealed class SuperResolutionJobRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "optimisarr-upscale-jobs", Guid.NewGuid().ToString("N"));
    private readonly string _scratch;
    private readonly List<string> _said = [];

    public SuperResolutionJobRunnerTests() => Directory.CreateDirectory(_scratch = Path.Combine(_root, "work"));
    public void Dispose() => Directory.Delete(_root, true);

    private static StoredPairing Pairing() => new("https://server.example.com", "secret", 7);

    private static async Task<WorkerSuperResolution> Proved(SuperResolutionEngineLocation engine, int gpu = 0)
    {
        var proved = new WorkerSuperResolution([engine], (_, _) => Task.FromResult<WorkerSuperResolutionCapabilities?>(SuperResolutionWork.Proof(gpu)), () => "work");
        await proved.ProveAsync(CancellationToken.None);
        return proved;
    }

    private async Task<(JobOutcome Outcome, FakeWorkerServer Server)> RunAsync(
        string source = "20 64 48", string engine = "", Func<Assignment, Assignment>? change = null, WorkerSuperResolution? superResolution = null,
        Func<long?>? free = null, TimeSpan? leaseLifetime = null, CancellationToken token = default, int attachments = 0, FakeWorkerServer? server = null, TimeSpan? requestLimit = null)
    {
        var bytes = Encoding.UTF8.GetBytes(source);
        server ??= new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        using var http = new HttpClient(server) { Timeout = requestLimit ?? TimeSpan.FromSeconds(100) };
        var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http, retryPause: TimeSpan.FromMilliseconds(10)), new FakeMeasuringTranscoder(), FixtureEngine.Executable, _scratch, () => null,
            report: line => { lock (_said) _said.Add(line); }, freeScratchBytes: free, leaseLifetime: leaseLifetime,
            superResolution: superResolution ?? await Proved(FixtureEngine.Install(Path.Combine(_root, "engine"), RealEsrganEngine.Instance, engine)));
        var assignment = SuperResolutionWork.Assignment(SuperResolutionWork.Plan(sourceBytes: bytes.Length, frames: 20, attachments: attachments), sourceBytes: bytes.Length);
        return (await runner.RunAsync(Pairing(), change?.Invoke(assignment) ?? assignment, token), server);
    }

    private static Assignment EightPicturesAtATime(Assignment assignment)
    {
        var work = assignment.SuperResolution! with { FramesPerBatch = 8, WorstCaseBatchBytes = 8 * SuperResolutionBatchPlan.WorstCaseBytesPerFrame(new(64, 48), 2) };
        work = work with { RequiredScratchBytes = WorkerScratchBudget.RequiredSuperResolutionBytes(assignment.SourceBytes, 2, work.WorstCaseBatchBytes, false)!.Value };
        return assignment with { SuperResolution = work, RequiredScratchBytes = work.RequiredScratchBytes };
    }

    private static string? Failure(FakeWorkerServer server) =>
        server.ReleaseBody is null ? null : JsonDocument.Parse(server.ReleaseBody).RootElement.GetProperty("failure").GetString();

    private void AssertNothingLeft() => Assert.Empty(Directory.GetFileSystemEntries(_scratch));

    [Fact]
    public async Task Every_picture_is_upscaled_encoded_and_delivered_and_nothing_is_left_behind()
    {
        // Two full batches and a part of one.
        var (outcome, server) = await RunAsync(change: EightPicturesAtATime);

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal("20 pictures at 128x96", Encoding.UTF8.GetString(server.Delivered));
        Assert.True(server.Completed);
        // The server judges the result, so this worker offers no evidence about it.
        Assert.Null(server.QualityBody);
        Assert.Contains(_said, line => line.Contains("upscaling 64x48 to 128x96 with realesrgan realesr-animevideov3 2x on GPU 0", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task Attachments_are_copied_in_before_delivery()
    {
        var (outcome, server) = await RunAsync(attachments: 2);

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal("20 pictures at 128x96+attachments", Encoding.UTF8.GetString(server.Delivered));
        AssertNothingLeft();
    }

    [Fact]
    public async Task A_server_that_restarts_while_the_result_is_delivered_still_gets_all_of_it()
    {
        var bytes = Encoding.UTF8.GetBytes("20 64 48");
        var server = new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()) { DeliveryFailuresRemaining = 3 };

        var (outcome, _) = await RunAsync(server: server);

        Assert.True(outcome.Delivered, outcome.Detail);
        Assert.Equal(3, server.DeliveryRefusals);
        Assert.Equal("20 pictures at 128x96", Encoding.UTF8.GetString(server.Delivered));
    }

    [Theory]
    [InlineData("crash", "vkQueueSubmit failed")]
    [InlineData("drop", "did not produce picture 1")]
    [InlineData("wrong-size", "64x48 picture where 128x96 was expected")]
    public async Task An_engine_failure_hands_the_job_back_with_what_went_wrong(string behaviour, string reason)
    {
        var (outcome, server) = await RunAsync(engine: behaviour);

        Assert.False(outcome.Delivered);
        Assert.False(outcome.CapacityBlocked);
        Assert.Contains(reason, Failure(server));
        Assert.Empty(server.Delivered);
        AssertNothingLeft();
    }

    [Fact]
    public async Task The_engine_is_told_to_save_pictures_on_half_of_this_machines_processors()
    {
        var (_, server) = await RunAsync(engine: "tell-threads");

        Assert.Contains($"started with threads 1:2:{Math.Clamp(Environment.ProcessorCount / 2, 2, 8)}", Failure(server));
    }

    [Fact]
    public async Task Running_out_of_working_space_is_reported_as_capacity_and_not_as_a_bad_file()
    {
        var (outcome, server) = await RunAsync(free: () => WorkerScratchBudget.WorkerSuperResolutionReserveBytes + 1);

        Assert.True(outcome.CapacityBlocked);
        Assert.Contains("working space", outcome.Detail);
        Assert.Contains(server.Calls, call => call.EndsWith("/capacity-unavailable", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task Running_out_of_space_after_pictures_were_made_counts_as_a_failure_so_each_retry_waits_longer()
    {
        var asked = 0;
        var (outcome, server) = await RunAsync(change: EightPicturesAtATime,
            free: () => ++asked == 1 ? long.MaxValue : WorkerScratchBudget.WorkerSuperResolutionReserveBytes + 1);

        Assert.False(outcome.Delivered);
        Assert.False(outcome.CapacityBlocked);
        Assert.StartsWith("The working space ran out after 8 upscaled pictures. ", Failure(server));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/capacity-unavailable", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task An_engine_removed_after_it_was_proved_hands_the_job_back()
    {
        var gone = FixtureEngine.Install(Path.Combine(_root, "engine"), RealEsrganEngine.Instance, binary: Path.Combine(_root, "removed"));

        var (outcome, server) = await RunAsync(superResolution: await Proved(gone));

        Assert.False(outcome.Delivered);
        Assert.StartsWith("Super-resolution could not run", Failure(server));
        AssertNothingLeft();
    }

    public static TheoryData<string> Unproved() => new("no engines", "another gpu", "another model", "a changed command", "no decoder", "no encoder");

    [Theory]
    [MemberData(nameof(Unproved))]
    public async Task Work_this_worker_has_not_proved_is_refused_before_the_source_is_fetched(string kind)
    {
        var engine = FixtureEngine.Install(Path.Combine(_root, "engine"), RealEsrganEngine.Instance);
        var (outcome, server) = await RunAsync(
            superResolution: kind switch
            {
                "no engines" => new WorkerSuperResolution([], () => _scratch),
                "another gpu" => await Proved(engine, gpu: 1),
                _ => await Proved(engine),
            },
            change: assignment => assignment with
            {
                SuperResolution = kind switch
                {
                    "another model" => assignment.SuperResolution! with { Engine = "realcugan", Model = "nose" },
                    "no decoder" => assignment.SuperResolution! with { DecoderArguments = null! },
                    "no encoder" => assignment.SuperResolution! with { EncoderArguments = null! },
                    "a changed command" => assignment.SuperResolution! with { DecoderArguments = ["-i", "/etc/passwd", "-f", "image2pipe", "-"] },
                    _ => assignment.SuperResolution,
                },
            });

        Assert.False(outcome.Delivered);
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/source", StringComparison.Ordinal));
        Assert.Contains(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task Stopping_the_worker_ends_the_engine_before_its_files_are_removed()
    {
        using var stop = new CancellationTokenSource();
        var started = Path.Combine(_root, "engine", "models", "behaviour-started");
        var bytes = Encoding.UTF8.GetBytes("20 64 48");
        var server = new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        var running = RunAsync(engine: "hang", server: server, token: stop.Token);
        while (!File.Exists(started))
        {
            Assert.False(running.IsCompleted, "The job ended before its engine started.");
            await Task.Delay(20);
        }
        var engine = int.Parse(await File.ReadAllTextAsync(started));

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(engine));
        Assert.Single(server.Calls, call => call.EndsWith("/interrupted", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task An_upscale_that_fails_as_the_worker_stops_is_not_a_failure_of_the_file()
    {
        // Ctrl+C and a Windows shutdown reach the engine as well, so a failure can come back first.
        using var stop = new CancellationTokenSource();
        var bytes = Encoding.UTF8.GetBytes("20 64 48");
        var server = new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        var asked = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(change: EightPicturesAtATime, server: server, token: stop.Token, free: () =>
        {
            if (++asked == 1) return long.MaxValue;
            stop.Cancel();
            return 0;
        }));

        Assert.Single(server.Calls, call => call.EndsWith("/interrupted", StringComparison.Ordinal));
        Assert.DoesNotContain(server.Calls, call => call.EndsWith("/release", StringComparison.Ordinal));
        AssertNothingLeft();
    }

    [Fact]
    public async Task A_lease_the_server_took_back_stops_the_upscale()
    {
        var bytes = Encoding.UTF8.GetBytes("20 64 48");
        var server = new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()) { RenewStatus = HttpStatusCode.Conflict };

        // Renewed every five seconds, the shortest interval the worker uses.
        var (outcome, _) = await RunAsync(engine: "hang", server: server, change: assignment => assignment with { RenewWithinSeconds = 10 });

        Assert.False(outcome.Delivered);
        Assert.Contains("lease lapsed", outcome.Detail);
        AssertNothingLeft();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_server_that_stays_away_for_as_long_as_a_lease_lasts_stops_the_upscale(bool neverAnswers)
    {
        var bytes = Encoding.UTF8.GetBytes("20 64 48");
        var server = new FakeWorkerServer(bytes, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()) { RenewStatus = HttpStatusCode.ServiceUnavailable, UnansweredRenewals = neverAnswers ? int.MaxValue : 0 };
        using var testLimit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var (outcome, _) = await RunAsync(engine: "hang", server: server, leaseLifetime: TimeSpan.FromSeconds(1), requestLimit: TimeSpan.FromSeconds(1), token: testLimit.Token, change: assignment => assignment with { RenewWithinSeconds = 10 });

        Assert.False(outcome.Delivered);
        Assert.Contains("lease lapsed", outcome.Detail);
        AssertNothingLeft();
    }

    [Fact]
    public void Start_up_removes_only_the_folders_an_interrupted_upscale_left()
    {
        string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([_scratch, .. parts])).FullName;
        Folder("job-12", "super-resolution", "abc", "in-000001");
        File.WriteAllText(Path.Combine(_scratch, "job-12", "source"), "a film");
        Folder("job-13");
        Folder("job-14-native", "super-resolution");
        Folder("films", "super-resolution");
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "keep"), "");

        Assert.Equal(1, WorkerSuperResolution.ClearAbandoned(_scratch));

        Assert.Equal(["films", "job-13", "job-14-native"], Directory.GetDirectories(_scratch).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(outside, "keep")));
        Assert.Equal(0, WorkerSuperResolution.ClearAbandoned(_scratch));
        Assert.Equal(0, WorkerSuperResolution.ClearAbandoned(Path.Combine(_root, "missing")));
    }
}
