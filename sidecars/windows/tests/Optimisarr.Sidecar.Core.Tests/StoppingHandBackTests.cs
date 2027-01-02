using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;
using Xunit.Abstractions;

namespace Optimisarr.Sidecar.Core.Tests;

[Collection("Native scratch ownership")]
public sealed class StoppingHandBackTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "optimisarr-stop-limit-" + Guid.NewGuid().ToString("N"));
    // Matches PerceptualJobFixture.Assignment()'s SourceBytes (12).
    private static readonly byte[] Source = Encoding.UTF8.GetBytes("source-bytes");
    private static readonly string SourceHash = Convert.ToHexString(SHA256.HashData(Source)).ToLowerInvariant();

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Tool()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "encoder");
        if (!File.Exists(path)) File.WriteAllText(path, "test encoder");
        return path;
    }

    private static Assignment VideoJob(int jobId = 10) => new(
        Guid.NewGuid(), jobId, $"Film {jobId}", Source.Length, "libx265", "Cpu",
        DateTimeOffset.UtcNow.AddMinutes(5), 30,
        ["-y", "-i", "{{input}}", "-c:v", "libx265", "{{output}}.mkv"], ".mkv",
        new QualityRequirement(false, "", 1, false, 0, 0, []));

    private static Assignment NativeJob(int jobId = 11, bool image = true) =>
        PerceptualJobFixture.Assignment(image) with { JobId = jobId };

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Stopping_with_an_unreachable_or_502_server_ends_within_the_five_second_limit_without_faulting(
        bool nativeSearch, bool silent)
    {
        await using var server = new LocalInterruptionServer(silent);
        // Same 30 s control timeout the Windows and Linux hosts use.
        using var control = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var bulk = JobTransfer.CreateClient();
        var client = new SidecarClient(control);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tools = new WaitingNativeTools(started);
        var transcoder = new WaitingTranscoder(started);
        var runner = new JobRunner(client, new JobTransfer(bulk), transcoder, Tool(), _root, () => null,
            perceptual: new PerceptualJobRuntime(tools, _ => long.MaxValue, () => long.MaxValue, new PerceptualJobResourcePool()));
        var assignment = nativeSearch ? NativeJob() : VideoJob();
        server.Offer(assignment);

        var statuses = new List<SessionStatus>();
        JobOutcome? captured = null;
        var session = new SidecarSession(
            client,
            new MemoryStore(new StoredPairing(server.Address, "secret-credential", 1)),
            _ => Task.FromResult(new SidecarCapabilities("test", "linux", "x64", ["libx265"], ["libopus"], [], Optimisarr.Sidecar.Core.Capabilities.VmafCapability.Cpu, 10_000_000_000, 2)),
            () => null,
            Task.Delay,
            report: status => { lock (statuses) statuses.Add(status); },
            runJob: async (pairing, job, ct) =>
            {
                var outcome = await runner.RunAsync(pairing, job, ct);
                captured = outcome;
                return outcome;
            });

        using var stopping = new CancellationTokenSource();
        var running = session.RunAsync(stopping.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        await stopping.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(35));
        stopwatch.Stop();

        output.WriteLine($"nativeSearch={nativeSearch}, silent={silent}: stopped in {stopwatch.Elapsed.TotalMilliseconds:F0} ms, interruptedRequests={server.InterruptedRequests}, finalState={session.Status.State}, detail={captured?.Detail ?? session.Status.Detail}");

        Assert.Equal(0, server.UnreadableRequests);
        Assert.Equal(1, server.InterruptedRequests);
        Assert.DoesNotContain(statuses, status => status.State == SidecarState.Faulted);
        Assert.NotEqual(SidecarState.Faulted, session.Status.State);
        Assert.False(session.HasUnacknowledgedResult);
        if (silent)
        {
            Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(4.5), $"Stopped too early ({stopwatch.Elapsed.TotalSeconds:F2} s); should wait the 5 s hand-back limit.");
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(7.5), $"Stopped too slowly ({stopwatch.Elapsed.TotalSeconds:F2} s); must finish clearly under a 10 s docker stop.");
        }
        else
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2.5), $"502 hand-back took {stopwatch.Elapsed.TotalSeconds:F2} s.");
        }
        if (nativeSearch)
        {
            Assert.NotNull(captured);
            Assert.False(captured!.Delivered);
            Assert.False(captured.CapacityBlocked);
            Assert.DoesNotContain("acknowledged", captured.Detail, StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(Directory.GetDirectories(_root), path => Path.GetFileName(path) != NativeScratchWorkspace.ControlDirectoryName);
    }

    [Fact]
    public async Task Several_jobs_stopping_together_against_a_silent_server_still_finish_under_ten_seconds()
    {
        await using var server = new LocalInterruptionServer(silent: true);
        using var control = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var bulk = JobTransfer.CreateClient();
        var client = new SidecarClient(control);
        var videoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new JobRunner(client, new JobTransfer(bulk), new WaitingTranscoder(videoStarted), Tool(), _root, () => null,
            perceptual: new PerceptualJobRuntime(new WaitingNativeTools(nativeStarted), _ => long.MaxValue, () => long.MaxValue, new PerceptualJobResourcePool()));
        server.Offer(VideoJob(21));
        server.Offer(NativeJob(22, image: false));

        var statuses = new List<SessionStatus>();
        var session = new SidecarSession(
            client,
            new MemoryStore(new StoredPairing(server.Address, "secret-credential", 1)),
            _ => Task.FromResult(new SidecarCapabilities("test", "linux", "x64", ["libx265"], ["libopus"], [], Optimisarr.Sidecar.Core.Capabilities.VmafCapability.Cpu, 10_000_000_000, 2)),
            () => null,
            (_, token) => Task.Delay(TimeSpan.FromMilliseconds(20), token),
            report: status => { lock (statuses) statuses.Add(status); },
            runJob: runner.RunAsync);

        using var stopping = new CancellationTokenSource();
        var running = session.RunAsync(stopping.Token);
        await Task.WhenAll(videoStarted.Task, nativeStarted.Task).WaitAsync(TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        await stopping.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(35));
        stopwatch.Stop();

        output.WriteLine($"2 concurrent jobs (video + native audio), silent server: stopped in {stopwatch.Elapsed.TotalMilliseconds:F0} ms, interruptedRequests={server.InterruptedRequests}");

        Assert.Equal(0, server.UnreadableRequests);
        Assert.Equal(2, server.InterruptedRequests);
        Assert.DoesNotContain(statuses, status => status.State == SidecarState.Faulted);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(7.5), $"2 concurrent jobs took {stopwatch.Elapsed.TotalSeconds:F2} s to stop.");
        Assert.DoesNotContain(Directory.GetDirectories(_root), path => Path.GetFileName(path) != NativeScratchWorkspace.ControlDirectoryName);
    }

    private sealed class WaitingTranscoder(TaskCompletionSource started) : ITranscoder
    {
        public async Task<TranscodeResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, IProgress<double>? encodedSeconds,
            CancellationToken cancellationToken, OutputSizeBudget? sizeBudget = null)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }

        public Task<ProbeResult> ProbeAsync(string ffprobe, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new ProbeResult(1, ""));
    }

    private sealed class WaitingNativeTools(TaskCompletionSource started) : IPerceptualJobTools
    {
        public async Task<RemotePerceptualProbeReport> MeasureAsync(RemotePerceptualSearchStep step, string source, string sourceHash,
            string scratch, CancellationToken token)
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new UnreachableException();
        }

        public Task<ImagePreparationResult> PrepareImageAsync(string source, string candidate, string? marker, CancellationToken token) =>
            throw new UnreachableException();

        public Task<RemoteVerificationEvidence> VerifyAsync(string source, string candidate, RemoteVerificationContract contract,
            string sourceHash, string candidateHash, CancellationToken token) =>
            throw new UnreachableException();
    }

    private sealed class MemoryStore(StoredPairing pairing) : ICredentialStore
    {
        public StoredPairing? Load() => pairing;
        public void Save(StoredPairing value) { }
        public void Clear() { }
    }

    /// <summary>Real loopback HTTP server whose /interrupted route either hangs silently or replies 502.</summary>
    private sealed class LocalInterruptionServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Queue<Assignment> _assignments = new();
        private readonly List<Task> _connections = [];
        private readonly bool _silent;
        private readonly Task _accept;
        private int _interruptedRequests;
        private int _unreadableRequests;

        public LocalInterruptionServer(bool silent)
        {
            _silent = silent;
            _listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _accept = AcceptLoopAsync();
        }

        public string Address { get; }
        public int InterruptedRequests => Volatile.Read(ref _interruptedRequests);
        public int UnreadableRequests => Volatile.Read(ref _unreadableRequests);
        public void Offer(Assignment assignment) => _assignments.Enqueue(assignment);

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_shutdown.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_shutdown.Token);
                    var task = HandleAsync(client);
                    lock (_connections) _connections.Add(task);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                try
                {
                    while (!_shutdown.IsCancellationRequested)
                    {
                        var line = await ReadLineAsync(stream, _shutdown.Token);
                        if (line is null) return;
                        var parts = line.Split(' ');
                        if (parts.Length < 2)
                        {
                            Interlocked.Increment(ref _unreadableRequests);
                            return;
                        }
                        var path = parts[1];
                        var contentLength = 0;
                        var chunked = false;
                        while (true)
                        {
                            var header = await ReadLineAsync(stream, _shutdown.Token);
                            if (string.IsNullOrEmpty(header)) break;
                            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                                && int.TryParse(header["Content-Length:".Length..].Trim(), out var parsed))
                                contentLength = parsed;
                            chunked |= header.StartsWith("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
                        }
                        if (contentLength > 0)
                        {
                            var discard = new byte[contentLength];
                            await stream.ReadExactlyAsync(discard, _shutdown.Token);
                        }
                        // HttpClient sends JSON in chunks. Left unread, they end the connection, and on Windows the next request with it.
                        while (chunked)
                        {
                            var size = Convert.ToInt32(await ReadLineAsync(stream, _shutdown.Token), 16);
                            await stream.ReadExactlyAsync(new byte[size + 2], _shutdown.Token);
                            chunked = size > 0;
                        }

                        if (path.EndsWith("/interrupted", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref _interruptedRequests);
                            if (_silent)
                            {
                                await Task.Delay(Timeout.Infinite, _shutdown.Token);
                                return;
                            }
                            await WriteResponseAsync(stream, 502, "Bad Gateway", "text/plain", Encoding.ASCII.GetBytes("502 Bad Gateway"), close: true);
                            return;
                        }

                        if (path == "/api/workers/heartbeat")
                        {
                            var body = Encoding.UTF8.GetBytes("""{"workerId":1,"protocolVersion":19,"serverTimeUtc":"2027-01-02T00:00:00Z","heartbeatIntervalSeconds":30,"draining":false}""");
                            await WriteResponseAsync(stream, 200, "OK", "application/json", body);
                            continue;
                        }

                        if (path == "/api/workers/claim")
                        {
                            Assignment? next;
                            lock (_assignments) next = _assignments.Count > 0 ? _assignments.Dequeue() : null;
                            if (next is null)
                            {
                                await WriteResponseAsync(stream, 204, "No Content", null, []);
                            }
                            else
                            {
                                var body = JsonSerializer.SerializeToUtf8Bytes(next, SidecarClient.Json);
                                await WriteResponseAsync(stream, 200, "OK", "application/json", body);
                            }
                            continue;
                        }

                        if (path.EndsWith("/source", StringComparison.Ordinal))
                        {
                            await WriteResponseAsync(stream, 200, "OK", "application/octet-stream", Source,
                                extraHeaders: $"X-Optimisarr-Source-Sha256: {SourceHash}\r\n");
                            continue;
                        }

                        if (path.EndsWith("/renew", StringComparison.Ordinal))
                        {
                            await WriteResponseAsync(stream, 200, "OK", "application/json", Encoding.UTF8.GetBytes("{}"));
                            continue;
                        }

                        await WriteResponseAsync(stream, 404, "Not Found", "text/plain", Encoding.ASCII.GetBytes("not found"));
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }

        private static async Task<string?> ReadLineAsync(NetworkStream stream, CancellationToken token)
        {
            var bytes = new List<byte>();
            var single = new byte[1];
            while (true)
            {
                var read = await stream.ReadAsync(single, token);
                if (read == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
                if (single[0] == '\n')
                {
                    if (bytes.Count > 0 && bytes[^1] == '\r') bytes.RemoveAt(bytes.Count - 1);
                    return Encoding.ASCII.GetString(bytes.ToArray());
                }
                bytes.Add(single[0]);
            }
        }

        private async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string? contentType, byte[] body,
            string extraHeaders = "", bool close = false)
        {
            var headers = new StringBuilder();
            headers.Append($"HTTP/1.1 {status} {reason}\r\nContent-Length: {body.Length}\r\n");
            if (contentType is not null) headers.Append($"Content-Type: {contentType}\r\n");
            headers.Append(extraHeaders);
            headers.Append(close ? "Connection: close\r\n\r\n" : "Connection: keep-alive\r\n\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), _shutdown.Token);
            if (body.Length > 0) await stream.WriteAsync(body, _shutdown.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await _shutdown.CancelAsync();
            _listener.Stop();
            try { await _accept; } catch { }
            Task[] active;
            lock (_connections) active = [.. _connections];
            try { await Task.WhenAll(active).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _shutdown.Dispose();
        }
    }
}
