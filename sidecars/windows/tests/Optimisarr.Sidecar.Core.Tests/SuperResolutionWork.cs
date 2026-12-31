using System.Runtime.InteropServices;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;
using ServerProtocol = Optimisarr.Core.Workers.WorkerProtocol;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>Super-resolution assignments built by the server's own planner, so no test invents a contract.</summary>
internal static class SuperResolutionWork
{
    private const long GiB = 1024L * 1024 * 1024;
    public static readonly SuperResolutionColour Bt709 = new("bt709", "tv", "bt709", "bt709", "bt709", RangeTagged: true);

    public static WorkerSuperResolutionCapabilities Proof(int gpu = 0) => new([
        new("realesrgan", [new(RealEsrganEngine.DrawnVideoModel, 2), new(RealEsrganEngine.DrawnVideoModel, 4)], new(gpu, "Test GPU")),
        new("realcugan", [new("mixed", 2, [-1, 0, 1, 2, 3])], new(gpu, "Test GPU"))]);

    public static RemoteSuperResolutionAssignment Plan(
        string encoder = "libx265", string extension = ".mkv", int attachments = 0, double videoStart = 0, int bitDepth = 8,
        SuperResolutionColour? colour = null, SampleAspectRatio? shape = null, EncoderTuning? tuning = null, int? keyframes = null,
        IReadOnlyList<int>? removeAudio = null, long sourceBytes = 13, PictureSize? picture = null, int? frames = 48, int gpu = 0,
        string? marker = "1.2.3.4")
    {
        var spec = new TranscodeSpec(ServerProtocol.InputPlaceholder, ServerProtocol.OutputPlaceholder + extension,
            VideoCodec: "hevc", Crf: 20, Preset: "medium", TonemapToSdr: false, Tuning: tuning, RemoveAudioStreamIndexes: removeAudio,
            RemoveSubtitleStreamIndexes: removeAudio) { KeyframeIntervalFrames = keyframes };
        var plan = RemoteSuperResolutionPlanner.Plan(
            SuperResolutionOptions.Defaults with { Enabled = true, EngineId = "realesrgan", Preset = RealEsrganEngine.DrawnVideoModel, Scale = 2, NoiseLevel = 0 },
            Proof(gpu), spec, encoder, new SuperResolutionSource(null, videoStart, attachments, bitDepth, colour ?? Bt709) { PixelAspect = shape },
            picture ?? new PictureSize(64, 48), 24000 / 1001d, frames, sourceBytes, 100 * GiB, marker);
        return plan.Assignment ?? throw new InvalidOperationException(plan.Reason);
    }

    public static Assignment Assignment(RemoteSuperResolutionAssignment? work = null, string encoder = "libx265", long sourceBytes = 13) => new(
        LeaseId: Guid.NewGuid(), JobId: 77, Title: "Small picture", SourceBytes: sourceBytes, VideoEncoder: encoder, Vmaf: "None",
        ExpiresUtc: DateTimeOffset.UtcNow.AddMinutes(5), RenewWithinSeconds: 120, Arguments: [], OutputExtension: ".mkv",
        Quality: new QualityRequirement(false, "", 1, false, 0, 0, []),
        SourceMedia: new WorkerMediaInfo("h264", 64, 48, DurationSeconds: 2, null, null, null),
        RequiredScratchBytes: (work ??= Plan(sourceBytes: sourceBytes)).RequiredScratchBytes, SuperResolution: work);
}

/// <summary>An installed engine that is really the fixture executable, with empty model files beside it.</summary>
internal static class FixtureEngine
{
    /// <summary>One program standing in for both FFmpeg and the engine; see <c>FakeMediaTools</c>.</summary>
    public static string Executable { get; } = FindExecutable();

    public static SuperResolutionEngineLocation Install(string root, ISuperResolutionEngine engine, string behaviour = "", string? binary = null)
    {
        foreach (var preset in engine.Presets)
        {
            var folder = Path.Combine(root, engine.ModelDirectory(preset)!);
            Directory.CreateDirectory(folder);
            if (behaviour.Length > 0) File.WriteAllText(Path.Combine(folder, "behaviour"), behaviour);
            foreach (var scale in engine.Scales)
            foreach (var noise in new[] { -1, 0, 1, 2, 3 })
            {
                if (engine.ModelFile(preset, scale, noise) is not { } model) continue;
                File.WriteAllText(Path.Combine(folder, model + ".param"), "");
                File.WriteAllText(Path.Combine(folder, model + ".bin"), new string('w', scale));
            }
        }
        return new(engine, binary ?? Executable, root);
    }

    private static string FindExecutable()
    {
        // The fixture starts as its own program, which finds the runtime through this variable.
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is null)
            Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")));
        return Path.ChangeExtension(typeof(ScratchFixture.Program).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);
    }
}
