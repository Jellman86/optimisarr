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
/// <param name="retryAfter">How long to wait before trying again when the engines could not be tried.</param>
public sealed class WorkerSuperResolution(
    IReadOnlyList<SuperResolutionEngineLocation> engines,
    Func<string, CancellationToken, Task<WorkerSuperResolutionCapabilities?>> probe,
    Func<string?> workFolder,
    Action<string>? report = null,
    TimeSpan? retryAfter = null)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    /// <summary>Holds an attempt's pictures inside its job's folder, and so marks that folder as an upscale's.</summary>
    internal const string JobFolder = "super-resolution";

    private WorkerSuperResolutionCapabilities? _proved;
    private string? _lastReport;

    public WorkerSuperResolution(IReadOnlyList<SuperResolutionEngineLocation> engines, Func<string?> workFolder, Action<string>? report = null)
        : this(engines, new SuperResolutionCapabilityProber(engines).ProbeAsync, workFolder, report) { }

    public WorkerSuperResolutionCapabilities? Proved => Volatile.Read(ref _proved);

    /// <summary>
    /// Proves the engines, and tries again later while something other than the engines is in the way. A
    /// machine whose engines ran and failed is not tried again until the worker restarts.
    /// </summary>
    public async Task ProveUntilSettledAsync(CancellationToken token)
    {
        try
        {
            while (!await ProveAsync(token)) await Task.Delay(retryAfter ?? RetryAfter, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>
    /// Proves the engines once, and says whether that settled it. A proof already held is kept, and only
    /// cancellation ends it early.
    /// </summary>
    public async Task<bool> ProveAsync(CancellationToken token)
    {
        if (engines.Count == 0 || Proved is not null) return true;
        try
        {
            if (workFolder() is not { } scratch)
            {
                Report("Super-resolution is not available: the work folder cannot be used safely.");
                return false;
            }
            var proved = await probe(scratch, token);
            Volatile.Write(ref _proved, proved);
            Report(proved is null
                ? $"Super-resolution is not available: {string.Join(" and ", engines.Select(engine => engine.Engine.Name))} could not upscale a test picture on a Vulkan GPU."
                : "Super-resolution proved: " + string.Join("; ", proved.Engines.Select(engine =>
                    $"{engine.Engine} on {engine.Device.Name} (GPU {engine.Device.Index}) with {string.Join(", ", engine.Models.Select(model => $"{model.Model} {model.Scale}x"))}")) + ".");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return true; }
        catch (Exception error)
        {
            Report($"Super-resolution is not available: {error.Message}");
            return false;
        }
    }

    // A problem that stays for hours is said once, not at every attempt.
    private void Report(string text)
    {
        if (text != _lastReport) report?.Invoke(text);
        _lastReport = text;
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
