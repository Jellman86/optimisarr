using System.Net;
using System.Text;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// The fake server and fake encoder both job-runner suites drive.
///
/// <para>Shared rather than copied. Two fakes of one protocol drift, and a suite passing against a
/// fake that no longer matches the other is worth nothing — which is the shape of most of what has
/// gone wrong in this sidecar.</para>
/// </summary>
internal sealed class FakeWorkerServer(byte[] source, string sourceHash) : HttpMessageHandler
{
    public readonly List<string> Calls = [];
    public byte[] Delivered = [];
    public bool Completed;
    public HttpStatusCode OffsetStatus = HttpStatusCode.OK;
    public HttpStatusCode PatchStatus = HttpStatusCode.OK;
    /// <summary>The evidence body a worker offered, if it offered any.</summary>
    public string? QualityBody;
    /// <summary>Whether the candidate had already arrived when the evidence was offered.</summary>
    public bool QualityOfferedBeforeDelivery;
    /// <summary>What the server answers an offer of evidence with.</summary>
    public HttpStatusCode QualityStatus = HttpStatusCode.OK;
    /// <summary>Whether the source response carries the hash header. An older server sends none.</summary>
    public bool DeclareSourceHash = true;
    /// <summary>What the server answers a lease renewal with. 503 is a restarting container.</summary>
    public HttpStatusCode RenewStatus = HttpStatusCode.OK;
    /// <summary>The code in the body of a refused renewal. A proxy's own error page has none.</summary>
    public string? RenewCode;
    /// <summary>Leave the offer of evidence unanswered until the caller gives up.</summary>
    public bool QualityUnanswered;
    /// <summary>Leave this many renewals unanswered, as a rebooting host does, until the caller gives up.</summary>
    public int UnansweredRenewals;
    /// <summary>Answer this many delivery-related calls with 502 before behaving, as a restart does.</summary>
    public int DeliveryFailuresRemaining;
    /// <summary>How many delivery-related calls were refused that way.</summary>
    public int DeliveryRefusals;
    /// <summary>How many renewals were asked for.</summary>
    public int RenewCalls;
    /// <summary>The body of the last hand-back, if it had one.</summary>
    public string? ReleaseBody;
    /// <summary>How many times a call whose path ends this way finds the server away before it is answered.</summary>
    public readonly Dictionary<string, int> Away = [];
    /// <summary>What a proxy says in the server's place, with no code of the server's own.</summary>
    public HttpStatusCode AwayStatus = HttpStatusCode.BadGateway;
    /// <summary>Set when the refusal is the server's own, which carries a code.</summary>
    public string? AwayCode;
    /// <summary>Whether a hand-back was answered.</summary>
    public bool Released;
    /// <summary>What an answered hand-back is told. 409 is a lease the server has already ended.</summary>
    public HttpStatusCode ReleaseStatus = HttpStatusCode.NoContent;
    /// <summary>What the server answers a reported measurement of a quality search with.</summary>
    public string SearchDirection = "{}";

    private bool IsAway(string path)
    {
        if (Away.Keys.FirstOrDefault(call => path.EndsWith(call, StringComparison.Ordinal)) is not { } away || Away[away] <= 0) return false;
        Away[away]--;
        return true;
    }

    private async Task<HttpResponseMessage> AnswerRenewalAsync(bool answers, CancellationToken cancellationToken)
    {
        if (!answers) await NeverAnswerAsync(cancellationToken);
        return new HttpResponseMessage(RenewStatus)
        {
            Content = RenewCode is null ? new StringContent("<html>404 page not found</html>")
                : new StringContent($$"""{"code":"{{RenewCode}}","error":"No lease."}""", Encoding.UTF8, "application/json"),
        };
    }

    private static async Task<HttpResponseMessage> NeverAnswerAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new System.Diagnostics.UnreachableException();
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add($"{request.Method} {path}");
        if (IsAway(path))
        {
            return Task.FromResult(new HttpResponseMessage(AwayStatus)
            {
                Content = AwayCode is null ? new StringContent("404 page not found")
                    : new StringContent($$"""{"code":"{{AwayCode}}","error":"Refused."}""", Encoding.UTF8, "application/json"),
            });
        }
        if (path.EndsWith("/release", StringComparison.Ordinal) && request.Content is not null)
        {
            ReleaseBody = request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
        }

        // A lease that is not there to renew is not there to hand back either.
        if (path.EndsWith("/release", StringComparison.Ordinal) && RenewCode == "worker.lease.notFound")
        {
            return AnswerRenewalAsync(answers: true, cancellationToken);
        }

        if (path.EndsWith("/release", StringComparison.Ordinal))
        {
            Released = true;
            return Task.FromResult(new HttpResponseMessage(ReleaseStatus));
        }

        if (path.EndsWith("/quality-probe", StringComparison.Ordinal)) return Json(SearchDirection);

        if (path.EndsWith("/renew", StringComparison.Ordinal))
        {
            return AnswerRenewalAsync(Interlocked.Increment(ref RenewCalls) > UnansweredRenewals, cancellationToken);
        }

        if (path.EndsWith("/source", StringComparison.Ordinal))
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(source),
            };
            if (DeclareSourceHash)
            {
                response.Headers.Add("X-Optimisarr-Source-Sha256", sourceHash);
            }
            return Task.FromResult(response);
        }

        if (path.EndsWith("/quality", StringComparison.Ordinal))
        {
            QualityBody = request.Content!.ReadAsStringAsync(cancellationToken).Result;
            QualityOfferedBeforeDelivery = Delivered.Length == 0;
            if (QualityUnanswered) return NeverAnswerAsync(cancellationToken);
            return Task.FromResult(new HttpResponseMessage(QualityStatus)
            {
                Content = new StringContent(
                    """{"leaseId":"x","vmafHarmonicMean":95.0}""", Encoding.UTF8, "application/json"),
            });
        }

        if (path.EndsWith("/result/offset", StringComparison.Ordinal))
        {
            if (Blink()) { return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)); }
            if (OffsetStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(OffsetStatus));
            return Json($$"""{"bytes":{{Delivered.Length}}}""");
        }

        if (path.EndsWith("/result/complete", StringComparison.Ordinal))
        {
            if (Blink()) { return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)); }
            Completed = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        if (path.EndsWith("/result", StringComparison.Ordinal))
        {
            if (Blink()) { return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)); }
            if (PatchStatus != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(PatchStatus));
            var body = request.Content!.ReadAsByteArrayAsync(cancellationToken).Result;
            Delivered = [.. Delivered, .. body];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    /// <summary>A restarting container, one refusal at a time.</summary>
    private bool Blink()
    {
        if (DeliveryFailuresRemaining <= 0) { return false; }
        DeliveryFailuresRemaining--;
        DeliveryRefusals++;
        return true;
    }

    private static Task<HttpResponseMessage> Json(string body) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
}

/// <summary>
/// FFmpeg, faked.
///
/// <para>It writes the file the command told it to write, taken from the last argument, rather than
/// one the test named. That is not fussiness: the runner rebuilds the candidate's path from the
/// assignment's extension, and a fake writing wherever the test pointed it meant the two could
/// disagree for as long as they liked with every test still green. They did — FFmpeg wrote
/// candidate.mkv and the sidecar looked for candidatemkv, on every job, for a day.</para>
/// </summary>
internal sealed class FakeMeasuringTranscoder(
    int exitCode = 0, string? writeCandidate = null, string errorTail = "") : ITranscoder
{
    public IReadOnlyList<string>? Arguments { get; private set; }
    public List<IReadOnlyList<string>> AllRuns { get; } = [];
    public List<string> Executables { get; } = [];
    public List<IReadOnlyList<string>> Probes { get; } = [];

    /// <summary>Written by any run whose arguments name a libvmaf log, so a measurement can succeed.</summary>
    public bool WriteVmafLogs { get; init; }

    /// <summary>What a probe of a file's timeline answers with. Null makes the probe fail.</summary>
    public string? ProbeOutput { get; init; }

    /// <summary>Answers a probe from its arguments instead, when set; null makes that probe fail.</summary>
    public Func<IReadOnlyList<string>, string?>? AnswerProbe { get; init; }

    /// <summary>Exits cleanly having written nothing, as a broken encoder does.</summary>
    public bool ProducesNothing { get; init; }

    /// <summary>How long an encode takes, so a test can outlast a lease renewal interval.</summary>
    public TimeSpan EncodeTakes { get; init; }

    /// <summary>Runs as each FFmpeg starts.</summary>
    public Action? Starting { get; init; }

    public long? SizeBudgetExceededAtBytes { get; init; }
    public OutputSizeBudget? LastSizeBudget { get; private set; }

    public Task<TranscodeResult> RunAsync(
        string ffmpeg, IReadOnlyList<string> arguments,
        IProgress<double>? encodedSeconds, CancellationToken cancellationToken,
        OutputSizeBudget? sizeBudget = null)
    {
        LastSizeBudget = sizeBudget;
        if (sizeBudget is not null && SizeBudgetExceededAtBytes is { } observed)
            return Task.FromResult(new TranscodeResult(-1, "Size saving budget exceeded.", observed));
        Arguments = arguments;
        AllRuns.Add(arguments);
        Executables.Add(ffmpeg);
        Starting?.Invoke();
        encodedSeconds?.Report(12.5);

        if (EncodeTakes > TimeSpan.Zero)
        {
            // Cooperative, like the real one: a lease that is genuinely lost stops the encode
            // rather than waiting for it.
            Task.Delay(EncodeTakes, cancellationToken).GetAwaiter().GetResult();
        }

        if (WriteVmafLogs && LogPathIn(arguments) is { } log)
        {
            // Frames as well as the pooled figure, because a real libvmaf log carries both and
            // two different readers depend on it: the server pools the frames, and the alignment
            // probe scores them. A log with only the pooled figure made every candidate offset
            // unscoreable, so the alignment silently found nothing.
            File.WriteAllText(
                log,
                """
                {"frames":[{"frameNum":0,"metrics":{"vmaf":95.0}},{"frameNum":5,"metrics":{"vmaf":95.0}}],
                 "pooled_metrics":{"vmaf":{"harmonic_mean":95.0}}}
                """);
            return Task.FromResult(new TranscodeResult(0, ""));
        }

        // Where the command says, not where the test says. A measurement ends in the null muxer
        // and writes nothing, which is how a run with no file to produce is told apart from one
        // that produced nothing it should have.
        var output = writeCandidate ?? OutputPathIn(arguments);
        if (output is not null && exitCode == 0 && !ProducesNothing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "encoded-bytes");
        }
        return Task.FromResult(new TranscodeResult(exitCode, errorTail));
    }

    public Task<ProbeResult> ProbeAsync(
        string ffprobe, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        Probes.Add(arguments);
        if (AnswerProbe is not null)
        {
            return Task.FromResult(AnswerProbe(arguments) is { } answer
                ? new ProbeResult(0, answer)
                : new ProbeResult(1, string.Empty));
        }
        return Task.FromResult(ProbeOutput is null
            ? new ProbeResult(1, string.Empty)
            : new ProbeResult(0, ProbeOutput));
    }

    /// <summary>The file this command would write, or nothing for a command that writes no file.</summary>
    private static string? OutputPathIn(IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
        {
            return null;
        }

        var last = arguments[^1];
        // "-f null -" is the null muxer: a measurement, which produces a log and no file.
        return last is "-" or "" ? null : last;
    }

    /// <summary>Reads the log path back out of the filter, the way FFmpeg would.</summary>
    private static string? LogPathIn(IReadOnlyList<string> arguments)
    {
        var filter = arguments.FirstOrDefault(a => a.Contains("libvmaf", StringComparison.Ordinal));
        if (filter is null)
        {
            return null;
        }

        var marker = filter.IndexOf("log_path=", StringComparison.Ordinal);
        if (marker < 0)
        {
            return null;
        }

        var value = filter[(marker + "log_path=".Length)..];
        var end = value.IndexOf(":shortest", StringComparison.Ordinal);
        if (end >= 0)
        {
            value = value[..end];
        }

        // Undo the escaping the sidecar applied for FFmpeg's filter parser.
        return value.Replace(@"\\:", ":", StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);
    }
}

/// <summary>
/// Records the whole-file reads of a job. A stage that renews the lease gives its work a token of its own and ends
/// it with the stage, so a read left outside one is seen at once, without waiting seconds for a renewal.
/// </summary>
internal sealed class StageReads
{
    private readonly List<(string Name, CancellationToken Stage)> _reads = [];

    public IEnumerable<string> Names => _reads.Select(read => read.Name);

    public Task<string> HashAsync(string path, CancellationToken token)
    {
        Assert.False(token.IsCancellationRequested);
        _reads.Add((Path.GetFileName(path), token));
        return JobTransfer.HashAsync(path, token);
    }

    public void AssertEachHadItsOwnStage()
    {
        Assert.All(_reads, read => Assert.True(read.Stage.IsCancellationRequested, $"{read.Name} was read outside a renewing stage"));
        Assert.Equal(_reads.Count, _reads.Select(read => read.Stage).Distinct().Count());
    }
}
