using System.Diagnostics;
using System.Text.Json;
using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

/// <summary>
/// Runs the server's own commands through a real FFmpeg with libvmaf, so the escaping rule is what
/// FFmpeg accepts rather than what its documentation suggests. Skipped when no such FFmpeg is on PATH.
/// </summary>
public sealed class FfmpegFilterOptionPathIntegrationTests : IDisposable
{
    // Windows allows neither a colon nor a backslash in a file name.
    private static readonly string[] FolderNames =
        [.. new[] { "O'Brien's", "vol:1", "my dir", @"dir\sub", "a,b", "a;b", "a[b", "a]b", @"O'Brien [vol:1],a;b\c = d" }
            .Where(name => !OperatingSystem.IsWindows() || !name.AsSpan().ContainsAny(':', '\\'))];

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "optimisarr-filter-path-ffmpeg-" + Guid.NewGuid().ToString("N"));

    public FfmpegFilterOptionPathIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [FfmpegVmafFact]
    public async Task Libvmaf_writes_its_log_to_every_unusual_path_the_server_builds()
    {
        var clip = Path.Combine(_root, "clip.mkv");
        await RunFfmpegAsync(["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:r=24:d=0.25,format=yuv420p", "-c:v", "libx264", clip]);

        foreach (var log in UnusualPaths("vmaf.json"))
        {
            var command = QualityScoreCommandBuilder.Build(clip, clip, log,
                new QualityMeasurementContext(320, 240, ReferenceIsHdr: false, HdrConvertedToSdr: false,
                    ModelVersion: QualityScoreCommandBuilder.LegacyHdModelVersion),
                threads: 1);

            await RunFfmpegAsync(command.Arguments);

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(log));
            Assert.Equal(6, document.RootElement.GetProperty("frames").GetArrayLength());
        }
    }

    [FfmpegVmafFact]
    public async Task Image_ssim_writes_its_statistics_to_every_unusual_path_the_server_builds()
    {
        var image = Path.Combine(_root, "image.png");
        await RunFfmpegAsync(["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=64x64:r=1:d=1", "-frames:v", "1", image]);

        foreach (var log in UnusualPaths("ssim.log"))
        {
            var command = ImageQualityCommandBuilder.Build(image, image, log,
                new ImageQualityMeasurementContext(64, 64, ReferenceMayHaveAlpha: false));

            await RunFfmpegAsync(command.Arguments);

            Assert.Contains("All:1.000000", await File.ReadAllTextAsync(log));
        }
    }

    private IEnumerable<string> UnusualPaths(string fileName) =>
        FolderNames.Select(name => Path.Combine(Directory.CreateDirectory(Path.Combine(_root, name)).FullName, fileName));

    private static async Task RunFfmpegAsync(IReadOnlyList<string> arguments)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var process = Process.Start(new ProcessStartInfo("ffmpeg", arguments)
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        var error = await process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, error);
    }
}
