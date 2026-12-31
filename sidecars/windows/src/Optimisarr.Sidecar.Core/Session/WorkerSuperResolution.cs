using System.Globalization;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// This worker's super-resolution engines and what they have proved. The proof runs beside the check-ins,
/// so an engine that is slow, broken or missing never delays or changes the worker's ordinary jobs. Until
/// it finishes the worker reports no super-resolution and is offered none.
/// </summary>
/// <param name="workFolder">Where the proof may write, or null while there is nowhere sound.</param>
public sealed class WorkerSuperResolution(
    IReadOnlyList<SuperResolutionEngineLocation> engines,
    Func<string, CancellationToken, Task<WorkerSuperResolutionCapabilities?>> probe,
    Func<string?> workFolder,
    Action<string>? report = null)
{
    /// <summary>Holds an attempt's pictures inside its job's folder, and so marks that folder as an upscale's.</summary>
    internal const string JobFolder = "super-resolution";

    private WorkerSuperResolutionCapabilities? _proved;

    public WorkerSuperResolution(IReadOnlyList<SuperResolutionEngineLocation> engines, Func<string?> workFolder, Action<string>? report = null)
        : this(engines, new SuperResolutionCapabilityProber(engines).ProbeAsync, workFolder, report) { }

    public WorkerSuperResolutionCapabilities? Proved => Volatile.Read(ref _proved);

    /// <summary>Proves the engines once. A proof already held is kept, and only cancellation ends it early.</summary>
    public async Task ProveAsync(CancellationToken token)
    {
        if (engines.Count == 0 || Proved is not null) return;
        try
        {
            if (workFolder() is not { } scratch) return;
            var proved = await probe(scratch, token);
            Volatile.Write(ref _proved, proved);
            report?.Invoke(proved is null
                ? $"Super-resolution is not available: {string.Join(" and ", engines.Select(engine => engine.Engine.Name))} could not upscale a test picture on a Vulkan GPU."
                : "Super-resolution proved: " + string.Join("; ", proved.Engines.Select(engine =>
                    $"{engine.Engine} on {engine.Device.Name} (GPU {engine.Device.Index}) with {string.Join(", ", engine.Models.Select(model => $"{model.Model} {model.Scale}x"))}")) + ".");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { report?.Invoke($"Super-resolution is not available: {error.Message}"); }
    }

    /// <summary>
    /// The engine run for this work with this machine's own files, or null unless this worker proved
    /// exactly that model, scale and noise level on the GPU the work names.
    /// </summary>
    public SuperResolutionOptions? OptionsFor(RemoteSuperResolutionAssignment work) =>
        Proved?.ProofFor(work.Requirement)?.Device.Index == work.GpuIndex
        && engines.FirstOrDefault(engine => engine.Engine.Name == work.Engine) is { } location
            ? work.OptionsFor(location.BinaryPath, location.ModelsRoot)
            : null;

    /// <summary>
    /// Removes the job folders of upscales that a crash or a power cut left behind. They hold the source,
    /// part of a large candidate and a batch of pictures, and nothing else would ever remove them. Only a
    /// host that owns the work folder may call this, before it takes a job.
    /// </summary>
    public static int ClearAbandoned(string workFolder)
    {
        var removed = 0;
        try
        {
            foreach (var folder in Directory.GetDirectories(workFolder, "job-*"))
            {
                if (!int.TryParse(Path.GetFileName(folder).AsSpan("job-".Length), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    || !Directory.Exists(Path.Combine(folder, JobFolder))) continue;
                try
                {
                    JobScratch.Delete(folder);
                    removed++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return removed;
    }
}
