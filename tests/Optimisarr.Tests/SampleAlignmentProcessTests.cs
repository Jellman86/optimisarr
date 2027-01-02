using System.Text.Json;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

// The stand-in FFmpeg uses a POSIX shebang and records the filter graph of every run.
public sealed class SampleAlignmentProcessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "optimisarr-sample-alignment-" + Guid.NewGuid().ToString("N"));

    private static QualityMeasurementContext Window => new(320, 180, false, false,
        ReferenceStartSeconds: 20, MeasureDurationSeconds: 2, ReferenceFrameRate: 50, ModelVersion: "vmaf_v0.6.1");

    [PosixFact]
    public async Task A_cut_clip_is_scored_once_without_alignment_probes()
    {
        var (result, graphs) = await MeasureAsync(Window with { DistortedIsCutClip = true });

        Assert.True(result.Measured, result.Error);
        Assert.Equal("0", result.DistortedShiftToken);
        Assert.Contains("optimisarr-vmaf-", Assert.Single(graphs));
    }

    [PosixFact]
    public async Task A_finished_candidate_window_still_tries_every_alignment_before_scoring()
    {
        var (result, graphs) = await MeasureAsync(Window with { DistortedStartSeconds = 20 });

        Assert.True(result.Measured, result.Error);
        var probes = graphs.Where(graph => graph.Contains("optimisarr-align-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(TimelineAlignmentProbe.FramesToTry.Count, probes.Length);
        Assert.Contains("setpts=PTS-0*1000000", probes[0]);
        Assert.Contains("setpts=PTS-0.02*1000000", probes[1]);
        Assert.Contains("setpts=PTS--0.02*1000000", probes[2]);
        Assert.Single(graphs, graph => graph.Contains("optimisarr-vmaf-", StringComparison.Ordinal));
    }

    private async Task<(QualityResult Result, string[] Graphs)> MeasureAsync(QualityMeasurementContext context)
    {
        Directory.CreateDirectory(_root);
        var source = Path.Combine(_root, "source");
        var candidate = Path.Combine(_root, "candidate");
        var runs = Path.Combine(_root, "runs");
        File.WriteAllText(source, "source");
        File.WriteAllText(candidate, "candidate");
        var tool = Path.Combine(_root, "fake-ffmpeg");
        File.WriteAllText(tool, TestPython.Shebang + """
            import sys,json,re,pathlib
            graph=sys.argv[sys.argv.index('-lavfi')+1]
            with open(__RUNS__,'a') as runs: runs.write(graph+'\n')
            log=re.search(r'log_path=([^:]+)',graph).group(1).strip("'")
            pathlib.Path(log).write_text(json.dumps({'frames':[{'frameNum':0,'metrics':{'vmaf':96}},{'frameNum':1,'metrics':{'vmaf':96}}],'pooled_metrics':{'vmaf':{'mean':96,'harmonic_mean':96,'min':96}}}))
            """.Replace("__RUNS__", JsonSerializer.Serialize(runs), StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var result = await new QualityScoreService(tool).MeasureAsync(source, candidate, context, CancellationToken.None);
        return (result, await File.ReadAllLinesAsync(runs));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
