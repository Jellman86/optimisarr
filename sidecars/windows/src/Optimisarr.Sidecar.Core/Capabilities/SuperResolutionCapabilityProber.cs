using System.Diagnostics;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Capabilities;

internal delegate Task<ToolProcessResult> RunEngine(string binary, IReadOnlyList<string> arguments, CancellationToken token);

/// <summary>
/// Proves super-resolution by doing it. Each model, scale and noise level is reported only after this
/// machine's engine upscaled a small picture with it, on the GPU named beside it, to exactly the right
/// size. A missing engine, a GPU that is really the processor, a failed run and a run that takes too
/// long all come to the same answer: not proved.
/// </summary>
public sealed class SuperResolutionCapabilityProber
{
    private const int SampleSide = 64;
    // Large enough that a slow GPU takes visibly longer than a fast one.
    private const int ComparisonSide = 256;
    private const int MaximumDevicesCompared = 4;
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ProofLimit = TimeSpan.FromMinutes(10);

    private readonly IReadOnlyList<SuperResolutionEngineLocation> _engines;
    private readonly RunEngine _run;
    private readonly TimeSpan _limit;
    private readonly Action<string> _delete;

    public SuperResolutionCapabilityProber(IReadOnlyList<SuperResolutionEngineLocation> engines)
        : this(engines, (binary, arguments, token) => BoundedToolProcess.RunWithStandardErrorAsync(binary, arguments, token, RunLimit)) { }

    internal SuperResolutionCapabilityProber(
        IReadOnlyList<SuperResolutionEngineLocation> engines, RunEngine run, TimeSpan? limit = null, Action<string>? delete = null) =>
        (_engines, _run, _limit, _delete) = (engines, run, limit ?? ProofLimit, delete ?? (path => Directory.Delete(path, recursive: true)));

    /// <summary>
    /// What was proved, or null when no engine managed it. Throws the caller's own cancellation, and the
    /// reason when nothing could be tried, such as a work folder that other accounts can change.
    /// </summary>
    public async Task<WorkerSuperResolutionCapabilities?> ProbeAsync(string scratchRoot, CancellationToken token)
    {
        if (_engines.Count == 0) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_limit);
        NativeScratchWorkspace? workspace = null;
        var proved = new List<WorkerSuperResolutionEngineCapability>();
        try
        {
            NativeScratchWorkspace.Recover(scratchRoot, cancellationToken: deadline.Token);
            workspace = NativeScratchWorkspace.CreateCapability(scratchRoot);
            foreach (var engine in _engines)
                if (await ProveAsync(engine, workspace.DirectoryPath, deadline.Token) is { } capability)
                    proved.Add(capability);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        // Whatever was proved before the folder failed was still really done.
        catch (Exception error) when (proved.Count > 0 && IsLocalProblem(error)) { }
        finally
        {
            if (workspace is not null) { workspace.Cleanup(); workspace.Dispose(); }
        }
        // A worker told to stop part-way keeps no partial proof; the next start proves everything again.
        token.ThrowIfCancellationRequested();
        return proved.Count > 0 ? new(proved) : null;
    }

    private sealed record Combination(string Preset, int Scale, int NoiseLevel, long ModelBytes);

    private async Task<WorkerSuperResolutionEngineCapability?> ProveAsync(SuperResolutionEngineLocation location, string scratch, CancellationToken token)
    {
        var combinations = Combinations(location);
        if (combinations.Count == 0 || await ChooseDeviceAsync(location, combinations, scratch, token) is not { } device) return null;

        var proved = new List<Combination>();
        try
        {
            foreach (var combination in combinations)
                if ((await UpscaleAsync(location, combination, SampleSide, device.Index, scratch, token)).Succeeded)
                    proved.Add(combination);
        }
        // Whatever finished before the time ran out or the folder failed was still really done.
        catch (Exception error) when (proved.Count > 0 && (error is OperationCanceledException || IsLocalProblem(error))) { }

        var models = proved
            .GroupBy(combination => (combination.Preset, combination.Scale))
            .Select(group => new WorkerSuperResolutionModelCapability(group.Key.Preset, group.Key.Scale,
                location.Engine == RealCuganEngine.Instance ? [.. group.Select(combination => combination.NoiseLevel)] : null))
            .ToArray();
        return models.Length == 0 ? null : new(location.Engine.Name, models, device);
    }

    /// <summary>Every combination the engine supports whose model files are here. Only Real-CUGAN has noise levels.</summary>
    private static IReadOnlyList<Combination> Combinations(SuperResolutionEngineLocation location) =>
        (from preset in location.Engine.Presets
         from scale in location.Engine.Scales
         from noise in location.Engine == RealCuganEngine.Instance ? new[] { -1, 0, 1, 2, 3 } : [0]
         where location.Engine.ValidateModel(preset, scale, noise).Count == 0
         let model = Path.Combine(location.ModelsRoot, location.Engine.ModelDirectory(preset)!, location.Engine.ModelFile(preset, scale, noise)!)
         where File.Exists(model + ".param") && File.Exists(model + ".bin")
         select new Combination(preset, scale, noise, new FileInfo(model + ".bin").Length)).ToArray();

    /// <summary>
    /// The GPU to use, by the index the engine itself gives it. A machine with two is common, and the one
    /// built into the processor is often listed first, so more than one is settled by timing the heaviest
    /// model on each. The second run counts, because the first also compiles the GPU's programs.
    /// </summary>
    private async Task<WorkerSuperResolutionVulkanDevice?> ChooseDeviceAsync(
        SuperResolutionEngineLocation location, IReadOnlyList<Combination> combinations, string scratch, CancellationToken token)
    {
        // Every run lists the devices, whether or not it then works on the one it picked.
        var listing = await UpscaleAsync(location, combinations.MinBy(combination => combination.ModelBytes)!, SampleSide, null, scratch, token);
        var devices = SuperResolutionVulkanDevice.ParseDevices(listing.Log)
            .Where(device => !device.IsSoftware && device.Index <= WorkerSuperResolutionVulkanDevice.MaximumIndex)
            .Take(MaximumDevicesCompared)
            .Select(device => new WorkerSuperResolutionVulkanDevice(device.Index, PrintableName(device.Name)))
            .ToArray();
        if (devices.Length <= 1) return devices.FirstOrDefault();

        var heaviest = combinations.MaxBy(combination => combination.ModelBytes)!;
        var timed = new List<(WorkerSuperResolutionVulkanDevice Device, TimeSpan Elapsed)>();
        foreach (var device in devices)
        {
            if (!(await UpscaleAsync(location, heaviest, ComparisonSide, device.Index, scratch, token)).Succeeded) continue;
            var second = await UpscaleAsync(location, heaviest, ComparisonSide, device.Index, scratch, token);
            if (second.Succeeded) timed.Add((device, second.Elapsed));
        }
        return timed.Count == 0 ? null : timed.MinBy(result => result.Elapsed).Device;
    }

    /// <summary>One real run over a folder of one picture, as a job runs it. Without a device the engine picks its own.</summary>
    private async Task<(bool Succeeded, TimeSpan Elapsed, string? Log)> UpscaleAsync(
        SuperResolutionEngineLocation location, Combination combination, int side, int? gpu, string scratch, CancellationToken token)
    {
        var attempt = Path.Combine(scratch, "upscale-" + Guid.NewGuid().ToString("N"));
        var (input, output) = (Path.Combine(attempt, "in"), Path.Combine(attempt, "out"));
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        try
        {
            var name = SuperResolutionPipeline.FrameName(0);
            await File.WriteAllBytesAsync(Path.Combine(input, name), ProbePicture.Gradient(side, side), token);
            var options = new SuperResolutionOptions(true, combination.Preset, combination.Scale, combination.NoiseLevel,
                gpu is { } index ? $"gpu:{index}" : "auto", location.BinaryPath, location.ModelsRoot, location.Engine.Name);
            var started = Stopwatch.GetTimestamp();
            var result = await _run(location.BinaryPath, location.Engine.BuildArguments(input, output, location.ModelsRoot, options), token);
            var elapsed = Stopwatch.GetElapsedTime(started);
            var expected = new PictureSize(side * combination.Scale, side * combination.Scale);
            return (result.ExitCode == 0 && await SizeOfAsync(Path.Combine(output, name), token) == expected, elapsed, result.Error);
        }
        finally
        {
            // A virus scanner may hold a picture for a moment. That says nothing about the engine, and the
            // whole workspace is removed at the end.
            try { _delete(attempt); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A failure of this machine's files or programs, which is no verdict on the GPU.</summary>
    private static bool IsLocalProblem(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception;

    private static async Task<PictureSize?> SizeOfAsync(string picture, CancellationToken token)
    {
        if (!File.Exists(picture)) return null;
        try
        {
            // Read whole, so a picture cut short by a crash is not taken for a finished one.
            await using var stream = File.OpenRead(picture);
            return await PngStreamReader.ReadNextAsync(stream, token) is { } png ? PngStreamReader.Dimensions(png) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static string PrintableName(string name)
    {
        var printable = new string([.. name.Select(character => character is >= ' ' and <= '~' ? character : '?')]);
        return printable.Length <= WorkerSuperResolutionVulkanDevice.MaximumNameLength
            ? printable : printable[..WorkerSuperResolutionVulkanDevice.MaximumNameLength];
    }
}
