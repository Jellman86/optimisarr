using System.Net;
using System.Text;
using System.Text.Json;
using Optimisarr.Core.Logging;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// The pairing and check-in conversation, driven against a scripted server rather than a live one.
/// What is pinned here is the wire shape and the handling of each refusal, because the other end is
/// versioned separately: a field quietly renamed on this side is a worker the server records
/// nothing about, and a refusal mishandled is either a loop or a machine that gives up for good.
/// </summary>
public sealed class SidecarClientTests
{
    private sealed class InterruptedReadStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            ValueTask.FromException<int>(new IOException("Response stream interrupted"));
    }
    private sealed class InterruptedResponseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InterruptedReadStream()) });
    }
    private sealed class ScriptedHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static SidecarCapabilities Capabilities() => new(
        Name: "PICARD",
        OperatingSystem: "windows",
        Architecture: "x64",
        VideoEncoders: ["hevc_nvenc", "libx265"],
        AudioEncoders: ["aac"],
        HardwareDecoders: ["hevc_cuvid"],
        Vmaf: VmafCapability.Cuda,
        FreeScratchBytes: 500L * 1024 * 1024 * 1024,
        MaxConcurrency: 1);

    private static (SidecarClient Client, ScriptedHandler Handler) Client(
        HttpStatusCode status, string json)
    {
        var handler = new ScriptedHandler(status, json);
        return (new SidecarClient(new HttpClient(handler)), handler);
    }

    [Fact]
    public async Task Pairing_sends_what_the_machine_proved_and_which_build_is_running()
    {
        var (client, handler) = Client(
            HttpStatusCode.OK,
            """{"workerId":7,"credential":"secret","protocolVersion":1}""");

        var result = await client.PairAsync("https://optimisarr.example.com", "123 456", Capabilities());

        Assert.Equal(7, result.WorkerId);
        Assert.Equal("secret", result.Credential);

        using var sent = JsonDocument.Parse(handler.LastBody!);
        var body = sent.RootElement;
        // Named, not numbered: the two ends are versioned apart, so an ordinal would change meaning
        // the moment the enum gained a member — and this value gates what may be offered.
        Assert.Equal("Cuda", body.GetProperty("vmaf").GetString());
        Assert.Equal("windows", body.GetProperty("operatingSystem").GetString());
        Assert.Equal("hevc_nvenc", body.GetProperty("videoEncoders")[0].GetString());
        Assert.Equal("aac", body.GetProperty("audioEncoders")[0].GetString());
        // The PIN goes as typed, spaces and all: the server tolerates the grouping people read out.
        Assert.Equal("123 456", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("sidecarVersion").GetString()));
    }

    [Fact]
    public async Task A_refused_pairing_code_is_not_worth_retrying_and_says_why()
    {
        var (client, _) = Client(
            HttpStatusCode.Unauthorized,
            """{"code":"worker.pairing.expired","error":"That pairing code has expired."}""");

        var thrown = await Assert.ThrowsAsync<SidecarException>(
            () => client.PairAsync("https://optimisarr.example.com", "000000", Capabilities()));

        // The server's own sentence, not one invented here, so what the operator reads matches what
        // the server would have told them.
        Assert.Equal("That pairing code has expired.", thrown.Message);
        Assert.False(thrown.Recoverable);
    }

    [Fact]
    public async Task Remote_workers_being_switched_off_is_worth_waiting_out()
    {
        var (client, _) = Client(
            HttpStatusCode.Forbidden,
            """{"code":"worker.disabled","error":"Remote workers are turned off."}""");

        var thrown = await Assert.ThrowsAsync<SidecarException>(
            () => client.PairAsync("https://optimisarr.example.com", "123456", Capabilities()));

        // Nothing is wrong with this machine; an operator may turn the feature on at any moment.
        Assert.True(thrown.Recoverable);
    }

    [Fact]
    public async Task A_check_in_carries_the_credential_the_capabilities_and_the_load()
    {
        var (client, handler) = Client(
            HttpStatusCode.OK,
            """{"workerId":7,"protocolVersion":1,"serverTimeUtc":"2026-09-14T20:00:00Z","heartbeatIntervalSeconds":30,"draining":false}""");

        var result = await client.HeartbeatAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7),
            Capabilities(),
            new MachineLoad(CpuBusyFraction: 0.42, GpuBusyFraction: 0.87));

        Assert.Equal(TimeSpan.FromSeconds(30), result.Interval);
        Assert.False(result.Draining);
        Assert.Equal("Bearer secret", handler.LastRequest!.Headers.Authorization!.ToString());

        using var sent = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(0.42, sent.RootElement.GetProperty("cpuBusyFraction").GetDouble());
        Assert.Equal(0.87, sent.RootElement.GetProperty("gpuBusyFraction").GetDouble());
    }

    [Theory]
    [InlineData("https://github.com/Jellman86/optimisarr/releases/tag/v0.2.16", true)]
    [InlineData("http://github.com/Jellman86/optimisarr/releases/tag/v0.2.16", false)]
    [InlineData("https://example.com/Jellman86/optimisarr/releases/tag/v0.2.16", false)]
    [InlineData("https://github.com/someone/else/releases/tag/v0.2.16", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    public async Task A_check_in_carries_only_the_projects_own_release_page(string url, bool accepted)
    {
        // The tray opens this in a browser. A server, or anything answering as one, must not be
        // able to send that browser anywhere but the project's releases.
        var body = "{\"workerId\":7,\"protocolVersion\":2,\"serverTimeUtc\":\"2026-09-14T20:00:00Z\","
            + "\"heartbeatIntervalSeconds\":30,\"draining\":false,\"updateVersion\":\"0.2.16\",\"updateUrl\":\"" + url + "\"}";
        var (client, _) = Client(HttpStatusCode.OK, body);

        var result = await client.HeartbeatAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7), Capabilities(), null);

        Assert.Equal(accepted, result.Update is not null);
        if (accepted)
        {
            Assert.Equal("0.2.16", result.Update!.Version);
            Assert.Equal(url, result.Update.ReleasePage.AbsoluteUri);
        }
    }

    [Theory]
    [InlineData(",\"brandStyle\":\"stellar\"", "pulse")]
    [InlineData(",\"brandStyle\":\"pulse\"", "pulse")]
    [InlineData(",\"brandStyle\":\"frame-stack\"", "pulse")]
    [InlineData(",\"brandStyle\":\"Precession\"", "pulse")]
    [InlineData(",\"brandStyle\":\"<img src=x>\"", null)]
    [InlineData("", null)]
    public async Task A_check_in_carries_the_servers_brand_only_when_it_is_one_we_know(string field, string? expected)
    {
        var body = "{\"workerId\":7,\"protocolVersion\":2,\"serverTimeUtc\":\"2026-09-14T20:00:00Z\","
            + "\"heartbeatIntervalSeconds\":30,\"draining\":false" + field + "}";
        var (client, _) = Client(HttpStatusCode.OK, body);

        var result = await client.HeartbeatAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7), Capabilities(), null);

        Assert.Equal(expected, result.BrandStyle);
    }

    [Theory]
    [InlineData(",\"colourScheme\":\"pulse\"", "pulse")]
    [InlineData(",\"colourScheme\":\"green\"", "green")]
    [InlineData(",\"colourScheme\":\"BLUE\"", "blue")]
    [InlineData(",\"colourScheme\":\"<img src=x>\"", null)]
    [InlineData("", null)]
    public async Task A_check_in_carries_the_servers_colour_scheme_only_when_it_is_known(string field, string? expected)
    {
        var body = "{\"workerId\":7,\"protocolVersion\":2,\"serverTimeUtc\":\"2026-09-14T20:00:00Z\","
            + "\"heartbeatIntervalSeconds\":30,\"draining\":false" + field + "}";
        var (client, _) = Client(HttpStatusCode.OK, body);

        var result = await client.HeartbeatAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7), Capabilities(), null);

        Assert.Equal(expected, result.ColourScheme);
    }

    private sealed class ArtworkHandler(HttpStatusCode status, string contentType, byte[] bytes) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "image/jpeg", 64, true)]
    [InlineData(HttpStatusCode.NotFound, "image/jpeg", 64, false)]
    [InlineData(HttpStatusCode.OK, "text/html", 64, false)]
    [InlineData(HttpStatusCode.OK, "image/png", SidecarClient.MaximumArtworkBytes + 1, false)]
    public async Task Lease_artwork_is_an_optional_bounded_image(HttpStatusCode status, string type, int length, bool kept)
    {
        var handler = new ArtworkHandler(status, type, new byte[length]);
        var client = new SidecarClient(new HttpClient(handler));
        var lease = Guid.NewGuid();

        var artwork = await client.ArtworkAsync(new StoredPairing("https://optimisarr.example.com", "secret", 7), lease);

        Assert.Equal(kept, artwork is not null);
        Assert.Equal($"/api/workers/leases/{lease}/artwork", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("secret", handler.LastRequest.Headers.Authorization!.Parameter);
        if (kept) Assert.Equal(type, artwork!.ContentType);
    }

    [Fact]
    public async Task Load_that_could_not_be_measured_is_left_out_rather_than_sent_as_zero()
    {
        var (client, handler) = Client(
            HttpStatusCode.OK,
            """{"workerId":7,"protocolVersion":1,"serverTimeUtc":"2026-09-14T20:00:00Z","heartbeatIntervalSeconds":30,"draining":false}""");

        await client.HeartbeatAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7),
            Capabilities(),
            new MachineLoad(CpuBusyFraction: 0.5, GpuBusyFraction: null));

        using var sent = JsonDocument.Parse(handler.LastBody!);
        // A zero would be drawn as an idle accelerator; an absent field leaves the server showing
        // the last figure it was actually told.
        Assert.False(sent.RootElement.TryGetProperty("gpuBusyFraction", out _));
        Assert.Equal(0.5, sent.RootElement.GetProperty("cpuBusyFraction").GetDouble());
    }

    [Fact]
    public async Task A_revoked_credential_stops_the_service_rather_than_looping()
    {
        var (client, _) = Client(HttpStatusCode.Unauthorized, """{"error":"Unknown or revoked worker credential."}""");

        var thrown = await Assert.ThrowsAsync<SidecarException>(
            () => client.HeartbeatAsync(
                new StoredPairing("https://optimisarr.example.com", "dead", 7), Capabilities()));

        // Retrying cannot recover a revoked credential; only pairing again can, and that needs a
        // person. Beating on regardless would be an infinite loop of 401s.
        Assert.False(thrown.Recoverable);
    }

    [Theory]
    [InlineData("optimisarr.example.com", "http://optimisarr.example.com/api/workers/pair")]
    [InlineData("https://optimisarr.example.com", "https://optimisarr.example.com/api/workers/pair")]
    [InlineData("https://optimisarr.example.com/", "https://optimisarr.example.com/api/workers/pair")]
    [InlineData("192.168.1.10:8787", "http://192.168.1.10:8787/api/workers/pair")]
    public void An_address_without_a_scheme_is_reached_over_http(string given, string expected)
    {
        // Right for a server on a home network, wrong for one behind a TLS proxy — where it fails
        // with nothing to suggest the scheme is the problem. Callers name the address on failure.
        Assert.Equal(expected, SidecarClient.Endpoint(given, "/api/workers/pair").ToString());
    }

    [Fact]
    public void An_empty_address_is_refused_before_any_request_is_made()
    {
        Assert.Throws<SidecarException>(() => SidecarClient.Endpoint("   ", "/api/workers/pair"));
    }

    [Fact]
    public async Task A_measurement_reports_its_bytes_per_window_and_their_total()
    {
        // The server compares each window with the source's own bytes over the same scenes. The
        // total stays for servers that predate the split; the two must agree or it is refused.
        var (client, handler) = Client(
            HttpStatusCode.OK, "{\"nextStep\":null,\"selectedQuality\":24,\"reason\":\"done\"}");

        await client.ReportAdaptiveProbeAsync(
            new StoredPairing("https://optimisarr.example.com", "secret", 7),
            Guid.NewGuid(), 24, [100, 110, 120], ["{}", "{}", "{}"]);

        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(330, body.RootElement.GetProperty("encodedBytes").GetInt64());
        Assert.Equal(
            [100L, 110L, 120L],
            body.RootElement.GetProperty("windowEncodedBytes").EnumerateArray().Select(e => e.GetInt64()));
    }

    [Fact]
    public async Task Perceptual_reports_send_raw_source_evidence_and_read_the_servers_frozen_command()
    {
        var (client, handler) = Client(HttpStatusCode.OK,
            """{"nextStep":null,"selectedValue":80,"arguments":["-i","{{input}}","{{output}}.jpg"],"sourceBlocked":false,"reason":"measured"}""");
        var id = Guid.NewGuid();
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "mjpeg", 80, new('a', 64),
            new(Error: "unsupported original profile"), [], EncoderSha256: new('b', 64));
        var result = await client.ReportPerceptualProbeAsync(new("https://server.example.com", "credential", 7), id, report);
        Assert.Equal($"/api/workers/leases/{id}/perceptual-probe", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer credential", handler.LastRequest.Headers.Authorization!.ToString());
        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(report.ContractId, body.RootElement.GetProperty("contractId").GetGuid());
        Assert.Equal("unsupported original profile", body.RootElement.GetProperty("source").GetProperty("error").GetString());
        Assert.Equal(80, result.SelectedValue); Assert.Equal("{{output}}.jpg", result.Arguments![^1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task Perceptual_report_transport_distinguishes_replayable_outages_from_terminal_contract_refusals(HttpStatusCode status, bool recoverable)
    {
        var (client, _) = Client(status, "{}");
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "aac", 128, new('a', 64), new(), []);
        var error = await Assert.ThrowsAsync<SidecarException>(() => client.ReportPerceptualProbeAsync(new("https://server.example.com", "secret", 7), Guid.NewGuid(), report));
        Assert.Equal(recoverable, error.Recoverable);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{broken")]
    [InlineData("{\"nextStep\":null,\"sourceBlocked\":false,\"selectedValue\":80,\"arguments\":null}")]
    [InlineData("{\"nextStep\":null,\"sourceBlocked\":true,\"selectedValue\":80,\"arguments\":[\"encode\"]}")]
    public async Task An_unreadable_or_ambiguous_perceptual_direction_cannot_silently_resume_baseline_encoding(string json)
    {
        var (client, _) = Client(HttpStatusCode.OK, json);
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "aac", 128, new('a', 64), new(), []);
        var error = await Assert.ThrowsAsync<SidecarException>(() => client.ReportPerceptualProbeAsync(new("https://server.example.com", "secret", 7), Guid.NewGuid(), report));
        Assert.False(error.Recoverable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Perceptual_transport_limits_UTF8_bytes_in_both_directions(bool oversizedRequest)
    {
        var (client, handler) = Client(HttpStatusCode.OK, oversizedRequest
            ? "{\"sourceBlocked\":true,\"reason\":\"unavailable\"}"
            : "{\"sourceBlocked\":true,\"reason\":\"" + new string('é', 40000) + "\"}");
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "aac", 128, new('a', 64),
            new(Error: oversizedRequest ? new string('é', 30000) : "unavailable"), []);
        var error = await Assert.ThrowsAsync<SidecarException>(() => client.ReportPerceptualProbeAsync(new("https://server.example.com", "secret", 7), Guid.NewGuid(), report));
        Assert.False(error.Recoverable); Assert.Contains("budget", error.Message);
        Assert.Equal(oversizedRequest, handler.LastRequest is null);
    }

    [Fact]
    public async Task User_cancellation_is_not_relabelled_as_a_recoverable_perceptual_transport_failure()
    {
        var (client, handler) = Client(HttpStatusCode.OK, "{\"sourceBlocked\":true}");
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "aac", 128, new('a', 64), new(), []);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ReportPerceptualProbeAsync(new("https://server.example.com", "secret", 7), Guid.NewGuid(), report, cancellation.Token));
        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task An_interrupted_response_body_can_replay_the_same_perceptual_evidence()
    {
        using var http = new HttpClient(new InterruptedResponseHandler()); var client = new SidecarClient(http);
        var report = new Optimisarr.Core.Workers.RemotePerceptualProbeReport(Guid.NewGuid(), "aac", 128, new('a', 64), new(), []);
        var error = await Assert.ThrowsAsync<SidecarException>(() => client.ReportPerceptualProbeAsync(new("https://server.example.com", "secret", 7), Guid.NewGuid(), report));
        Assert.True(error.Recoverable);
    }
}

/// <summary>
/// The shapes the server actually sends. A model that cannot hold one of them is not a cosmetic
/// problem: the claim throws, the job never starts, and the lease lapses in silence two minutes
/// later — which looks from the server like a worker that went quiet rather than one that refused.
/// </summary>
public sealed class AssignmentShapeTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void An_assignment_carrying_measurement_commands_can_be_read()
    {
        // Each command is a full argument list, so the field is a list of lists. It was a flat list
        // of strings until the quality search needed to run them, and any job whose library had a
        // VMAF gate could not be deserialised at all.
        const string json = """
        {
          "leaseId": "8b1e2c3d-0000-4000-8000-000000000001",
          "jobId": 12,
          "title": "The Dinosaurs",
          "sourceBytes": 4096,
          "videoEncoder": "hevc_nvenc",
          "vmaf": "Cpu",
          "expiresUtc": "2026-09-15T09:00:00Z",
          "renewWithinSeconds": 120,
          "arguments": ["-i", "{{input}}", "{{output}}.mkv"],
          "outputExtension": ".mkv",
          "quality": {
            "measure": true,
            "model": "vmaf_v0.6.1",
            "frameSubsample": 1,
            "clipVmaf": true,
            "minimumHarmonicMean": 93,
            "minimumMinimum": 80,
            "commands": [
              ["-i", "{{distorted}}", "-i", "{{reference}}", "-lavfi", "libvmaf=log_path={{log}}", "-f", "null", "-"],
              ["-i", "{{distorted}}", "-i", "{{reference}}", "-lavfi", "libvmaf=log_path={{log}}", "-f", "null", "-"]
            ]
          }
        }
        """;

        var assignment = JsonSerializer.Deserialize<Assignment>(json, Web);

        Assert.NotNull(assignment);
        Assert.Equal(2, assignment!.Quality.Commands.Count);
        Assert.Contains("{{distorted}}", assignment.Quality.Commands[0]);
    }

    [Fact]
    public void An_assignment_carrying_a_quality_search_can_be_read()
    {
        const string json = """
        {
          "leaseId": "8b1e2c3d-0000-4000-8000-000000000001",
          "jobId": 12,
          "title": "The Dinosaurs",
          "sourceBytes": 4096,
          "videoEncoder": "hevc_nvenc",
          "vmaf": "Cpu",
          "expiresUtc": "2026-09-15T09:00:00Z",
          "renewWithinSeconds": 120,
          "arguments": ["-i", "{{input}}", "{{output}}.mkv"],
          "outputExtension": ".mkv",
          "quality": {
            "measure": false, "model": "", "frameSubsample": 1, "clipVmaf": false,
            "minimumHarmonicMean": 0, "minimumMinimum": 0, "commands": []
          },
          "search": {
            "quality": 24,
            "sampleCommands": [["-i", "{{input}}", "{{output}}.mkv"]],
            "measurement": {
              "measure": true, "model": "vmaf_v0.6.1", "frameSubsample": 1, "clipVmaf": true,
              "minimumHarmonicMean": 93, "minimumMinimum": 80,
              "commands": [["-i", "{{distorted}}", "-f", "null", "-"]]
            }
          }
        }
        """;

        var assignment = JsonSerializer.Deserialize<Assignment>(json, Web);

        Assert.Equal(24, assignment!.Search!.Quality);
        Assert.Single(assignment.Search.SampleCommands);
        Assert.Single(assignment.Search.Measurement.Commands);
    }

    [Fact]
    public void An_assignment_without_a_search_still_reads_as_one_to_encode_straight_away()
    {
        // What every settled job sends, and what a server predating the search sends.
        const string json = """
        {
          "leaseId": "8b1e2c3d-0000-4000-8000-000000000001", "jobId": 12, "title": "x",
          "sourceBytes": 4096, "videoEncoder": "hevc_nvenc", "vmaf": "None",
          "expiresUtc": "2026-09-15T09:00:00Z", "renewWithinSeconds": 120,
          "arguments": ["-i", "{{input}}", "{{output}}.mkv"], "outputExtension": ".mkv",
          "quality": {
            "measure": false, "model": "", "frameSubsample": 1, "clipVmaf": false,
            "minimumHarmonicMean": 0, "minimumMinimum": 0, "commands": []
          }
        }
        """;

        Assert.Null(JsonSerializer.Deserialize<Assignment>(json, Web)!.Search);
    }

    [Fact]
    public async Task Heartbeat_ships_spooled_device_logs_and_clears_acknowledged_backlog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "optimisarr-devlog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var deviceLog = new DeviceLogSpool(dir);
            deviceLog.Write(JobLogLevel.Info, "startup", "sidecar.start", "Started up cleanly");
            deviceLog.Write(JobLogLevel.Warning, "storage", "sidecar.lowSpace", "Scratch space getting low");

            var requests = new List<(string Path, string Body)>();
            var handler = new MultiStepHandler(async (req, _) =>
            {
                var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync();
                var path = req.RequestUri!.AbsolutePath;
                requests.Add((path, body));
                if (path == "/api/workers/heartbeat")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"workerId":4,"protocolVersion":17,"heartbeatIntervalSeconds":15,"draining":false,"logLevel":"Normal"}""", Encoding.UTF8, "application/json")
                    };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"acknowledged":2}""", Encoding.UTF8, "application/json")
                };
            });

            var client = new SidecarClient(new HttpClient(handler), deviceLog: deviceLog);
            var pairing = new StoredPairing("https://example.invalid", "cred-secret", 4);
            await client.HeartbeatAsync(pairing, new SidecarCapabilities("PC", "windows", "x64", ["hevc_nvenc"], [], [], VmafCapability.Cpu, 1024, 1), null, CancellationToken.None);

            Assert.Equal(["/api/workers/heartbeat", "/api/workers/log"], requests.Select(r => r.Path).ToArray());
            using var payload = JsonDocument.Parse(requests[1].Body);
            Assert.False(string.IsNullOrWhiteSpace(payload.RootElement.GetProperty("sessionId").GetString()));
            Assert.Equal(2, payload.RootElement.GetProperty("lines").GetArrayLength());
            Assert.Null(deviceLog.Next());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    // An older server without this address answers 405 with an empty body.
    [InlineData(HttpStatusCode.MethodNotAllowed, "", false)]
    // What proxies say while the server behind them restarts, including an empty 404.
    [InlineData(HttpStatusCode.NotFound, "", true)]
    [InlineData(HttpStatusCode.NotFound, "<html><body><h1>404 Not Found</h1></body></html>", true)]
    [InlineData(HttpStatusCode.NotFound, "404 page not found\n", true)]
    [InlineData(HttpStatusCode.MethodNotAllowed, "<html><body><h1>405 Not Allowed</h1></body></html>", true)]
    [InlineData(HttpStatusCode.BadGateway, "", true)]
    public async Task Device_log_shipping_stops_only_for_a_server_that_has_no_such_address(HttpStatusCode status, string body, bool stillWanted)
    {
        var dir = Path.Combine(Path.GetTempPath(), "optimisarr-devlog-404-" + Guid.NewGuid().ToString("N"));
        try
        {
            var deviceLog = new DeviceLogSpool(dir);
            deviceLog.ServerWants("Normal");
            deviceLog.Write(JobLogLevel.Info, "session", "sidecar.connected", "Connected");

            var calls = 0;
            var handler = new MultiStepHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
            });

            var client = new SidecarClient(new HttpClient(handler), deviceLog: deviceLog);
            var pairing = new StoredPairing("https://example.invalid", "cred-secret", 4);
            await client.SendDeviceLogAsync(pairing, TimeSpan.FromSeconds(5), CancellationToken.None);
            await client.SendDeviceLogAsync(pairing, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.Equal(stillWanted ? 2 : 1, calls);
            Assert.Equal(stillWanted, deviceLog.Wanted);
            Assert.Equal(stillWanted, deviceLog.Next() is not null);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Device_log_spool_ignores_non_guid_filenames_and_counts_utf8_bytes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "optimisarr-devlog-safe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Malformed non-GUID filenames must never be loaded or interpolated into JSON.
            File.WriteAllText(Path.Combine(dir, "device-not-a-guid.jsonl"), "{\"sequence\":1,\"time\":\"2026-01-01T00:00:00Z\",\"level\":\"Info\",\"kind\":\"Step\",\"code\":\"x\",\"text\":\"bad\"}\n");
            if (!OperatingSystem.IsWindows())
                File.WriteAllText(Path.Combine(dir, "device-bad\"name.jsonl"), "{\"sequence\":1,\"time\":\"2026-01-01T00:00:00Z\",\"level\":\"Info\",\"kind\":\"Step\",\"code\":\"x\",\"text\":\"bad\"}\n");
            var spool = new DeviceLogSpool(dir);
            spool.ServerWants("Normal");
            // Multi-byte UTF-8 characters (3 bytes each) must be batched by UTF-8 byte length, not UTF-16 char count.
            var text = new string('中', 12_000);
            for (var i = 0; i < 6; i++)
                spool.Write(JobLogLevel.Info, "session", "sidecar.utf8", text);

            var batch = spool.Next();
            Assert.NotNull(batch);
            Assert.All(batch!.Lines, line => Assert.DoesNotContain("\"bad\"", line));
            Assert.True(batch.Lines.Sum(l => Encoding.UTF8.GetByteCount(l)) <= 160 * 1024);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class MultiStepHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
