using System.Text.Json;
using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class DecodeHealthFrameCountTests : IDisposable
{
    private const string Probe = """{"streams":[{"codec_type":"video","codec_name":"hevc","profile":"Main","width":64,"height":64,"pix_fmt":"yuv420p","duration":"8"}],"format":{"duration":"8","format_name":"matroska"}}""";
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-health-count-").FullName;
    private readonly string _source;
    private readonly string _output;
    private readonly string _counted;

    public DecodeHealthFrameCountTests()
    {
        _source = Path.Combine(_root, "source.mkv");
        _output = Path.Combine(_root, "output.mkv");
        _counted = Path.Combine(_root, "counted.log");
        File.WriteAllText(_source, "source");
        File.WriteAllText(_output, "output");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [PosixFact]
    public async Task A_healthy_decode_reports_how_many_pictures_it_decoded()
    {
        var result = await new DecodeHealthCheck(Ffmpeg("print('frame=10\\nprogress=continue\\nframe=192\\ndrop_frames=0\\nprogress=end')"))
            .CheckAsync(_output, CancellationToken.None);

        Assert.True(result.Healthy);
        Assert.Equal(192, result.DecodedFrameCount);
    }

    [PosixTheory]
    [InlineData("print('frame=192\\nprogress=continue')")]
    [InlineData("print('frame=192\\ndrop_frames=1\\nprogress=end')")]
    [InlineData("print('frame=192\\ndup_frames=1\\nprogress=end')")]
    [InlineData("print('out_time=00:00:08.000000\\nprogress=end')")]
    public async Task A_healthy_decode_without_a_complete_total_reports_no_count(string script)
    {
        var result = await new DecodeHealthCheck(Ffmpeg(script)).CheckAsync(_output, CancellationToken.None);

        Assert.True(result.Healthy);
        Assert.Null(result.DecodedFrameCount);
    }

    [PosixTheory]
    [InlineData("import sys\nsys.stderr.write('[hevc] Could not find ref with POC 4\\n')\nprint('frame=192\\nprogress=end')")]
    [InlineData("import sys\nprint('frame=192\\nprogress=end')\nsys.exit(1)")]
    public async Task A_damaged_output_reports_no_count(string script)
    {
        var result = await new DecodeHealthCheck(Ffmpeg(script)).CheckAsync(_output, CancellationToken.None);

        Assert.False(result.Healthy);
        Assert.Null(result.DecodedFrameCount);
    }

    [Fact]
    public void The_count_is_not_added_to_worker_evidence()
    {
        Assert.Equal(
            JsonSerializer.Serialize(DecodeHealthResult.Ok),
            JsonSerializer.Serialize(DecodeHealthResult.Ok with { DecodedFrameCount = 192 }));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(28, true)]
    public void The_source_is_counted_during_the_health_check_only_when_both_fit_in_half_the_processors(int processors, bool expected)
    {
        Assert.Equal(expected, FramePairing.CountsSourceDuringDecodeHealth(processors));
    }

    [PosixFact]
    public async Task The_output_is_not_decoded_again_when_the_health_check_counted_it()
    {
        var report = await VerifyAsync("print('frame=192\\nprogress=end')", sourceFrames: 192);

        Assert.Equal([_source], File.ReadAllLines(_counted));
        Assert.Equal(CheckOutcome.Passed, PictureRetention(report));
    }

    [PosixFact]
    public async Task A_missing_picture_still_fails_after_the_output_is_counted_separately()
    {
        var report = await VerifyAsync("print('frame=191\\nprogress=end')", sourceFrames: 192, outputFrames: 191);

        Assert.Equal([_source, _output], File.ReadAllLines(_counted));
        Assert.Equal(CheckOutcome.Failed, PictureRetention(report));
    }

    [PosixTheory]
    [InlineData("print('out_time=00:00:08.000000\\nprogress=end')")]
    [InlineData("print('frame=191\\nprogress=end')")]
    public async Task The_output_is_counted_separately_when_the_health_check_total_does_not_settle_it(string healthScript)
    {
        var report = await VerifyAsync(healthScript, sourceFrames: 192);

        Assert.Equal([_source, _output], File.ReadAllLines(_counted));
        Assert.Equal(CheckOutcome.Passed, PictureRetention(report));
    }

    [Fact]
    public async Task A_failed_health_check_stops_the_source_count()
    {
        var stopped = false;

        var (decode, frames) = await VerificationService.CheckDecodeWhileCountingSourceAsync(
            _ => Task.FromResult(DecodeHealthResult.Unhealthy("damaged")),
            token => CountUntilStoppedAsync(() => stopped = true, token),
            CancellationToken.None);

        Assert.False(decode.Healthy);
        Assert.Null(frames);
        Assert.True(stopped);
    }

    [Fact]
    public async Task Cancelling_the_job_stops_both_decodes_before_returning()
    {
        using var job = new CancellationTokenSource();
        var stopped = false;

        var checking = VerificationService.CheckDecodeWhileCountingSourceAsync(
            async token => { await Task.Delay(Timeout.Infinite, token); return DecodeHealthResult.Ok; },
            token => CountUntilStoppedAsync(() => stopped = true, token),
            job.Token);
        await job.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checking);
        Assert.True(stopped);
    }

    [Fact]
    public async Task The_source_count_starts_before_the_health_check_finishes()
    {
        var counting = new TaskCompletionSource();

        var (decode, frames) = await VerificationService.CheckDecodeWhileCountingSourceAsync(
            async _ => { await counting.Task.WaitAsync(TimeSpan.FromSeconds(10)); return DecodeHealthResult.Ok; },
            _ => { counting.SetResult(); return Task.FromResult<int?>(192); },
            CancellationToken.None);

        Assert.True(decode.Healthy);
        Assert.Equal(192, frames);
    }

    private static async Task<int?> CountUntilStoppedAsync(Action onStopped, CancellationToken token)
    {
        try { await Task.Delay(Timeout.Infinite, token); }
        finally { onStopped(); }
        return null;
    }

    private static CheckOutcome? PictureRetention(VerificationReport report) =>
        report.Checks.SingleOrDefault(check => check.Name == "Picture retention")?.Outcome;

    private async Task<VerificationReport> VerifyAsync(
        string healthScript, int sourceFrames, int? outputFrames = null)
    {
        var ffmpeg = Ffmpeg(healthScript);
        var ffprobe = Tool("ffprobe",
            "import sys\n" +
            "if '-count_frames' in sys.argv:\n" +
            $"    open('{_counted}', 'a').write(sys.argv[-1] + '\\n')\n" +
            $"    print('{sourceFrames}' if sys.argv[-1] == '{_source}' else '{outputFrames ?? sourceFrames}')\n" +
            "elif any('packet=' in argument for argument in sys.argv):\n" +
            "    print('\\n'.join(f'{i / 24:.6f},{i / 24:.6f},0.041667' for i in range(192)))\n" +
            $"else:\n    print('''{Probe}''')\n");
        var missing = Path.Combine(_root, "not-installed");
        var service = new VerificationService(new MediaProbeService(ffprobe), new DecodeHealthCheck(ffmpeg),
            new TimestampIntegrityCheck(ffprobe), new ReferenceFrameAlignmentProbe(missing),
            new QualityScoreService(missing), new LoudnessService(missing),
            new ImageQualityService(missing), new ImageMetadataService(missing), new TranscodeOptions(missing));
        var original = new OriginalSnapshot(_source, 6, 8, 0, 0, false, false, MediaKind.Video);
        return (await service.VerifyAsync(original, _output, VerificationPolicy.Default, CancellationToken.None)).Report;
    }

    private string Ffmpeg(string script) => Tool("ffmpeg", script);

    private string Tool(string name, string script)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, TestPython.Shebang + script + "\n");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
