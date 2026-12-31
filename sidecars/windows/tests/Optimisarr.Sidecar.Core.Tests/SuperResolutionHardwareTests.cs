using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;
using ServerProtocol = Optimisarr.Core.Workers.WorkerProtocol;
using Xunit.Abstractions;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// Needs a Vulkan GPU, a real FFmpeg with ffprobe beside it, named by OPTIMISARR_UPSCALE_FFMPEG, and the
/// engines where a worker looks for them (OPTIMISARR_REALCUGAN and OPTIMISARR_REALESRGAN name them
/// anywhere else). Reported as skipped otherwise.
/// </summary>
public sealed class UpscalingHardwareFactAttribute : FactAttribute
{
    public UpscalingHardwareFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("OPTIMISARR_UPSCALE_FFMPEG")))
            Skip = "Requires a GPU, real engines and OPTIMISARR_UPSCALE_FFMPEG.";
    }
}

/// <summary>The whole job on real hardware: prove each engine, then upscale, encode and deliver a short film with it.</summary>
[Collection("Native scratch ownership")]
public sealed class SuperResolutionHardwareTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-upscale-hardware-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    [UpscalingHardwareFact]
    public async Task Every_installed_engine_is_proved_and_delivers_an_upscaled_film()
    {
        var ffmpeg = Environment.GetEnvironmentVariable("OPTIMISARR_UPSCALE_FFMPEG")!;
        var encoder = Environment.GetEnvironmentVariable("OPTIMISARR_UPSCALE_ENCODER") ?? "libx265";
        var scratch = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        if (OperatingSystem.IsWindows()) KeepToThisAccount(scratch);
        var engines = SuperResolutionEngineLocation.FindAll(AppContext.BaseDirectory, Environment.GetEnvironmentVariable,
            OperatingSystem.IsLinux() ? SuperResolutionEngineLocation.LinuxContainerRoot : null);
        Assert.NotEmpty(engines);
        var worker = new WorkerSuperResolution(engines, () => scratch, output.WriteLine);
        await worker.ProveAsync(CancellationToken.None);
        Assert.Equal(engines.Select(engine => engine.Engine.Name), worker.Proved?.Engines.Select(engine => engine.Engine) ?? []);

        var font = Path.Combine(_root, "font.ttf");
        await File.WriteAllTextAsync(font, "a subtitle font");
        var film = Path.Combine(_root, "film.mkv");
        await Run(ffmpeg, "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24:duration=2", "-f", "lavfi", "-i", "sine=duration=2",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-attach", font, "-metadata:s:t", "mimetype=font/ttf", film);
        var source = await File.ReadAllBytesAsync(film);

        foreach (var engine in worker.Proved!.Engines)
        {
            var model = engine.Models.First(candidate => candidate.Scale == 2);
            var options = SuperResolutionOptions.Defaults with { Enabled = true, EngineId = engine.Engine, Preset = model.Model, Scale = 2, NoiseLevel = model.NoiseLevels?[0] ?? 0 };
            var spec = new TranscodeSpec(ServerProtocol.InputPlaceholder, ServerProtocol.OutputPlaceholder + ".mkv", "hevc", 24, null, TonemapToSdr: false);
            var plan = RemoteSuperResolutionPlanner.Plan(options, worker.Proved, spec, encoder, new SuperResolutionSource(null, 0, 1, 8, SuperResolutionWork.Bt709),
                new PictureSize(160, 90), 24, 48, source.Length, long.MaxValue / 2, "hardware-test");
            var server = new FakeWorkerServer(source, Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant());
            using var http = new HttpClient(server);
            var runner = new JobRunner(new SidecarClient(http), new JobTransfer(http), new ProcessTranscoder(), ffmpeg, scratch, () => null,
                output.WriteLine, superResolution: worker);

            var outcome = await runner.RunAsync(new("https://server.example.com", "secret", 7),
                SuperResolutionWork.Assignment(plan.Assignment, encoder, source.Length), CancellationToken.None);

            Assert.True(outcome.Delivered, $"{outcome.Detail}\n{server.ReleaseBody}");
            var delivered = Path.Combine(_root, engine.Engine + ".mkv");
            await File.WriteAllBytesAsync(delivered, server.Delivered);
            var probe = JsonDocument.Parse(await Run(JobRunner.FfprobeBeside(ffmpeg)!, "-v", "error", "-count_frames", "-show_streams", "-of", "json", delivered));
            var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToDictionary(stream => stream.GetProperty("codec_type").GetString()!);
            Assert.Equal((320, 180, "48"), (streams["video"].GetProperty("width").GetInt32(), streams["video"].GetProperty("height").GetInt32(), streams["video"].GetProperty("nb_read_frames").GetString()));
            Assert.Equal("aac", streams["audio"].GetProperty("codec_name").GetString());
            Assert.Contains("attachment", streams.Keys);
            Assert.DoesNotContain(Directory.GetDirectories(scratch), folder => Path.GetFileName(folder).StartsWith("job-", StringComparison.Ordinal));
        }
    }

    /// <summary>As the installed service does, because a worker refuses a folder other accounts may change.</summary>
    [SupportedOSPlatform("windows")]
    private static void KeepToThisAccount(string folder)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
    }

    private static async Task<string> Run(string tool, params string[] arguments)
    {
        var result = await BoundedToolProcess.RunWithStandardErrorAsync(tool, arguments, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.Error);
        return result.Output;
    }
}
