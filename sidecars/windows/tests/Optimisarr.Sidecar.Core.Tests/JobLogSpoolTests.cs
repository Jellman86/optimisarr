using System.Net;
using System.Text;
using System.Text.Json;
using Optimisarr.Core.Logging;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// This worker's part of a job's log. It must reach the server once the connection allows, and must
/// never cost the job anything when it cannot.
/// </summary>
public sealed class JobLogSpoolTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-worker-log-").FullName;
    private readonly LogServer _server = new();
    private static readonly StoredPairing Pairing = new("https://server.example.com", "a-worker-credential", 7);

    private string Folder => Path.Combine(_root, "job-logs");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private SidecarClient Client(string? level = "Normal")
    {
        var client = new SidecarClient(new HttpClient(_server), new JobLogSpool(Folder));
        client.Log.ServerWants(level);
        return client;
    }

    private static Task Send(SidecarClient client) => client.SendLogAsync(Pairing, TimeSpan.FromSeconds(10), CancellationToken.None);

    [Fact]
    public async Task Lines_reach_the_server_in_order_and_the_file_goes_once_it_has_them_all()
    {
        var client = Client();
        var lease = Guid.NewGuid();
        using (client.Log.Open(lease, Pairing.Credential))
        {
            JobLogWriter.Say("encode", "First");
            await Send(client);
            JobLogWriter.Say("encode", "Second", JobLogLevel.Warning);
        }
        Assert.Single(Directory.GetFiles(Folder));
        await Send(client);

        Assert.Equal([(1L, "First", "Info"), (2L, "Second", "Warning")],
            _server.Lines(lease).Select(line => (line.GetProperty("sequence").GetInt64(), line.GetProperty("text").GetString()!, line.GetProperty("level").GetString()!)));
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Lines_wait_out_a_lost_connection_and_a_restart()
    {
        var lease = Guid.NewGuid();
        var before = Client();
        _server.Status = null;
        using (before.Log.Open(lease, Pairing.Credential)) JobLogWriter.Say("encode", "Written while the server was away");
        await Send(before);

        _server.Status = HttpStatusCode.OK;
        var after = Client();
        await Send(after);

        Assert.Equal("Written while the server was away", Assert.Single(_server.Lines(lease)).GetProperty("text").GetString());
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "worker.log.unavailable", 1)]
    [InlineData(HttpStatusCode.Unauthorized, "worker.credential.invalid", 1)]
    [InlineData(HttpStatusCode.NotFound, "worker.lease.notFound", 0)]
    // A proxy answers for a container that is restarting, and knows nothing of the lease.
    [InlineData(HttpStatusCode.NotFound, null, 1)]
    [InlineData(HttpStatusCode.Gone, null, 1)]
    [InlineData(HttpStatusCode.Gone, "worker.log.closed", 0)]
    [InlineData(HttpStatusCode.Forbidden, "workers.disabled", 1)]
    [InlineData(HttpStatusCode.Forbidden, "worker.lease.notHolder", 0)]
    [InlineData(HttpStatusCode.BadRequest, "worker.log.invalid", 0)]
    public async Task Lines_are_kept_only_while_the_server_might_still_take_them(HttpStatusCode answer, string? code, int files)
    {
        var client = Client();
        _server.Status = answer;
        _server.Reply = code is null ? "<html><body><h1>404 Not Found</h1></body></html>" : $$"""{"code":"{{code}}","error":"No."}""";
        using (client.Log.Open(Guid.NewGuid(), Pairing.Credential)) JobLogWriter.Say("encode", "x");
        await Send(client);

        Assert.Equal(files, Directory.GetFiles(Folder).Length);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task An_older_server_that_names_no_level_is_sent_nothing()
    {
        var client = Client(level: null);
        using (client.Log.Open(Guid.NewGuid(), Pairing.Credential)) JobLogWriter.Say("encode", "x");
        await Send(client);

        Assert.Empty(_server.Requests);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task A_command_is_shown_when_it_fails_or_when_the_level_is_verbose()
    {
        if (OperatingSystem.IsWindows()) return;
        var client = Client();
        var lease = Guid.NewGuid();
        var transcoder = new ProcessTranscoder();
        using (client.Log.Open(lease, Pairing.Credential))
        {
            await transcoder.ProbeAsync("/bin/sh", ["-c", "echo quiet"], CancellationToken.None);
            await transcoder.ProbeAsync("/bin/sh", ["-c", "echo broken >&2; exit 3"], CancellationToken.None);
            client.Log.ServerWants("Verbose");
            await transcoder.ProbeAsync("/bin/sh", ["-c", "echo loud"], CancellationToken.None);
        }
        await Send(client);

        var texts = _server.Lines(lease).Select(line => line.GetProperty("text").GetString()!).ToList();
        Assert.DoesNotContain(texts, text => text.Contains("quiet"));
        Assert.Contains(texts, text => text.StartsWith("sh exited with code 3"));
        Assert.Contains("broken", texts);
        Assert.Contains("loud", texts);
        Assert.Equal(["run", "tool"], _server.Lines(lease)[0].GetProperty("values").EnumerateObject().Select(value => value.Name).Order());
    }

    [Fact]
    public async Task The_credential_never_reaches_the_file_or_the_server()
    {
        var client = Client();
        var lease = Guid.NewGuid();
        using (client.Log.Open(lease, Pairing.Credential))
        {
            JobLogWriter.Say("encode", $"Sent with {Pairing.Credential}");
            Assert.DoesNotContain(Pairing.Credential, File.ReadAllText(Directory.GetFiles(Folder)[0]));
        }
        await Send(client);

        Assert.DoesNotContain(Pairing.Credential, _server.Requests[0]);
    }

    [Fact]
    public async Task One_claims_log_is_bounded_and_keeps_room_for_its_steps()
    {
        var client = Client("Verbose");
        var lease = Guid.NewGuid();
        using (client.Log.Open(lease, Pairing.Credential))
        {
            using (var run = Optimisarr.Core.Tools.ToolTrace.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg")))
                for (var i = 0; i < 60_000; i++) run.Line(new string('x', 400));
            JobLogWriter.Say("encode", "Still recorded");
            Assert.True(new FileInfo(Directory.GetFiles(Folder)[0]).Length < JobLogSpool.MaximumBytes);
        }
        await client.SendLogAsync(Pairing, TimeSpan.FromSeconds(60), CancellationToken.None);

        var lines = _server.Lines(lease);
        Assert.Single(lines, line => line.GetProperty("code").GetString() == "worker.detailStopped");
        Assert.Equal("Still recorded", lines[^1].GetProperty("text").GetString());
        Assert.All(_server.Requests, request => Assert.True(Encoding.UTF8.GetByteCount(request) < 256 * 1024));
    }

    [Fact]
    public async Task A_line_cut_short_by_a_crash_is_left_out()
    {
        var lease = Guid.NewGuid();
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, $"{lease:N}.jsonl"), "{\"sequence\":1,\"text\":\"whole\"}\n{\"sequence\":2,\"te");
        await Send(Client());

        Assert.Equal("whole", Assert.Single(_server.Lines(lease)).GetProperty("text").GetString());
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task A_corrupt_line_is_skipped_without_losing_valid_lines_in_the_same_batch()
    {
        var lease = Guid.NewGuid();
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, $"{lease:N}.jsonl"),
            "{\"sequence\":1,\"text\":\"first\"}\n{\"sequence\":2,\"broken{\"sequence\":3,\"text\":\"corrupt\"}\n{\"sequence\":4,\"text\":\"last\"}\n");
        await Send(Client());

        Assert.Equal(["first", "last"], _server.Lines(lease).Select(line => line.GetProperty("text").GetString()));
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Long_output_keeps_both_start_and_end()
    {
        var input = "BANNER_START " + new string('x', 25_000) + " TAIL_ERROR_REASON";
        var truncated = JobLogSpool.TruncateKeepingEnds(input, 16 * 1024);

        Assert.Contains("BANNER_START", truncated);
        Assert.Contains("TAIL_ERROR_REASON", truncated);
        Assert.Contains("characters in the middle left out", truncated);
    }

    [Fact]
    public async Task What_an_earlier_run_left_is_dropped_after_a_day_and_other_files_are_left_alone()
    {
        Directory.CreateDirectory(Folder);
        var old = Path.Combine(Folder, $"{Guid.NewGuid():N}.jsonl");
        var other = Path.Combine(Folder, "notes.jsonl");
        File.WriteAllText(old, "{\"sequence\":1}\n");
        File.WriteAllText(other, "mine");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-25));
        await Send(Client());

        Assert.Equal([other], Directory.GetFiles(Folder));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_costs_the_log_and_nothing_else()
    {
        File.WriteAllText(Folder, "a file where the folder should be");
        var client = Client();
        using (client.Log.Open(Guid.NewGuid(), Pairing.Credential)) JobLogWriter.Say("encode", "x");
        await Send(client);

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task The_level_comes_from_the_check_in_and_changes_with_a_renewal()
    {
        var client = Client(level: null);
        _server.Reply = """{"workerId":7,"protocolVersion":17,"heartbeatIntervalSeconds":30,"logLevel":"Normal"}""";
        await client.HeartbeatAsync(Pairing, new SidecarCapabilities("PICARD", "windows", "x64", [], [], [], VmafCapability.None, 1, 1));
        Assert.True(client.Log.Wanted);
        Assert.False(client.Log.Verbose);

        _server.Reply = """{"leaseId":"4e5f5a2e-0c3b-4b0e-9d0a-0e6c1f1f1f1f","logLevel":"Verbose"}""";
        await client.RenewAsync(Pairing, Guid.NewGuid(), RemoteStage.Encoding);
        Assert.True(client.Log.Verbose);
    }

    [Fact]
    public async Task A_job_tells_its_story_from_start_to_finish()
    {
        var source = Encoding.UTF8.GetBytes("source-bytes");
        var worker = new FakeWorkerServer(source, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(source)));
        var client = new SidecarClient(new HttpClient(worker), new JobLogSpool(Folder));
        client.Log.ServerWants("Normal");
        var assignment = new Assignment(Guid.NewGuid(), 5888, "The Dinosaurs - S01E01", source.Length, "hevc_nvenc", "Cpu",
            DateTimeOffset.UtcNow.AddMinutes(5), 120, ["-i", "{{input}}", "-c:v", "hevc_nvenc", "{{output}}.mkv"], ".mkv",
            new QualityRequirement(false, "", 1, false, 0, 0, []));
        var runner = new JobRunner(client, new JobTransfer(new HttpClient(worker)), new FakeMeasuringTranscoder(exitCode: 1, errorTail: "No space left on device"),
            "ffmpeg", _root, () => null);

        Assert.False((await runner.RunAsync(Pairing, assignment, CancellationToken.None)).Delivered);

        Assert.Contains(worker.Calls, call => call == $"POST /api/workers/leases/{assignment.LeaseId}/log");
        Assert.Empty(Directory.GetFiles(Folder));
    }

    private sealed class LogServer : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        /// <summary>Null is a server that cannot be reached.</summary>
        public HttpStatusCode? Status { get; set; } = HttpStatusCode.OK;

        public string Reply { get; set; } = "{}";

        private readonly Dictionary<Guid, List<JsonElement>> _lines = [];

        public IReadOnlyList<JsonElement> Lines(Guid lease) => _lines.GetValueOrDefault(lease) ?? [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Status is not { } status) throw new HttpRequestException("No route to host");
            if (request.RequestUri!.AbsolutePath is var path && path.EndsWith("/log", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                Requests.Add(body);
                var lease = Guid.Parse(path.Split('/')[^2]);
                if (status == HttpStatusCode.OK)
                {
                    if (!_lines.TryGetValue(lease, out var lines)) _lines[lease] = lines = [];
                    lines.AddRange(JsonDocument.Parse(body).RootElement.GetProperty("lines").EnumerateArray());
                }
            }
            return new HttpResponseMessage(status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }
}
