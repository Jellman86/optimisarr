using System.Text.Json;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Library;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;

namespace Optimisarr.Tests;

/// <summary>
/// The report's overall location says who ran the full verification. VMAF can come from the other
/// machine, so its own evidence must say who measured it.
/// </summary>
public sealed class VmafMeasurementLocationTests : IDisposable
{
    private const string Probe = """{"streams":[{"codec_type":"video","codec_name":"hevc","profile":"Main","width":64,"height":64,"pix_fmt":"yuv420p","avg_frame_rate":"24/1","duration":"8"}],"format":{"duration":"8","format_name":"matroska"}}""";
    private static readonly VerificationPolicy Policy = VerificationPolicy.Default with { QualityGateEnabled = true };
    private static readonly RemoteQuality WorkerQuality = new(
        QualityResult.Ok(new(95, 95, 95, null, null, "vmaf_v0.6.1", "worker", 95, 192)), "Full file");

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "optimisarr-vmaf-location-" + Guid.NewGuid().ToString("N"));
    private readonly string _output;

    public VmafMeasurementLocationTests()
    {
        Directory.CreateDirectory(_root);
        _output = Path.Combine(_root, "candidate.mkv");
        File.WriteAllText(_output, "candidate");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [PosixFact]
    public async Task Worker_scores_used_by_ordinary_server_verification_are_attributed_to_the_worker()
    {
        var outcome = await ServiceWithWorkingTools().VerifyAsync(Original(), _output, Policy, default,
            remoteQuality: WorkerQuality);

        Assert.True(outcome.Report.Vmaf!.Measured);
        Assert.Equal("Worker", outcome.Report.Vmaf.MeasurementLocation);
    }

    [PosixFact]
    public async Task A_score_this_server_measures_after_refusing_worker_evidence_is_attributed_to_the_server()
    {
        // The dispatcher passes no worker quality when the returned evidence cannot be used.
        var outcome = await ServiceWithWorkingTools().VerifyAsync(Original(), _output, Policy, default,
            remoteQuality: null);

        Assert.Equal("Server", outcome.Report.Vmaf!.MeasurementLocation);
    }

    [Fact]
    public async Task Strict_worker_verification_attributes_vmaf_to_the_worker()
    {
        var outcome = await ServiceWithoutTools().VerifyAsync(Original(), _output, Policy, default,
            remoteQuality: WorkerQuality, remoteEvidence: Evidence(DecodeHealthResult.Ok));

        Assert.True(outcome.Report.Passed, string.Join("; ", outcome.Report.Checks.Select(check => check.Detail)));
        Assert.Equal("Worker", outcome.Report.Vmaf!.MeasurementLocation);
    }

    [Fact]
    public async Task A_score_nobody_measured_is_attributed_to_nobody()
    {
        var outcome = await ServiceWithoutTools().VerifyAsync(Original(), _output, Policy, default,
            remoteQuality: WorkerQuality, remoteEvidence: Evidence(DecodeHealthResult.Unhealthy("AV1 parser error", 100)));

        Assert.False(outcome.Report.Vmaf!.Measured);
        Assert.Null(outcome.Report.Vmaf.MeasurementLocation);
    }

    [Fact]
    public void A_report_saved_before_the_location_was_recorded_does_not_claim_one()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var evidence = JsonSerializer.Deserialize<VmafEvidence>("""{"measured":true,"error":null,"scores":null}""", options);

        Assert.Null(evidence!.MeasurementLocation);
    }

    private OriginalSnapshot Original() => new(Path.Combine(_root, "source.mkv"), 1000, 8, 0, 0, false, false,
        ExpectedVideoCodec: "hevc");

    private static RemoteVerificationEvidence Evidence(DecodeHealthResult decode) => new(
        Guid.NewGuid(), new('a', 64), new('b', 64), Probe, Probe, decode,
        new(true, 0, null, 8), new(true, 0, null, 8), TimestampCheckResult.NotMeasured,
        SourceDecodedFrameCount: 192, CandidateDecodedFrameCount: 192);

    private VerificationService ServiceWithoutTools()
    {
        var missing = Path.Combine(_root, "no-media-tool-is-installed");
        return Service(missing, missing);
    }

    // Enough of each tool for the candidate to pass its decode check, so verification reaches VMAF.
    private VerificationService ServiceWithWorkingTools() => Service(
        Script("ffprobe", $"cat <<'JSON'\n{Probe}\nJSON"),
        Script("ffmpeg", "exit 0"));

    private static VerificationService Service(string ffprobe, string ffmpeg) => new(
        new MediaProbeService(ffprobe), new DecodeHealthCheck(ffmpeg), new TimestampIntegrityCheck(ffprobe, ffmpeg),
        new ReferenceFrameAlignmentProbe(ffprobe), new QualityScoreService(ffmpeg), new LoudnessService(ffmpeg),
        new ImageQualityService(ffmpeg), new ImageMetadataService(ffmpeg), new TranscodeOptions(ffmpeg));

    private string Script(string name, string body)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
