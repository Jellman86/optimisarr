using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Sidecar.Core.Capabilities;

/// <summary>One engine installed on this machine, with the models beside it. Finding it proves nothing.</summary>
public sealed record SuperResolutionEngineLocation(ISuperResolutionEngine Engine, string BinaryPath, string ModelsRoot)
{
    /// <summary>
    /// The engines this machine has. A configured path is used alone. Otherwise each is looked for beside
    /// the worker, in its own folder there, in the container's <c>/opt</c> folder, then on the PATH.
    /// </summary>
    public static IReadOnlyList<SuperResolutionEngineLocation> FindAll(string packageRoot, Func<string, string?> read, string containerRoot = "/opt")
    {
        var found = new List<SuperResolutionEngineLocation>();
        foreach (var engine in SuperResolutionEngines.All)
        {
            var configured = read(SettingFor(engine));
            var executable = engine.BinaryName + (OperatingSystem.IsWindows() ? ".exe" : "");
            var binary = string.IsNullOrWhiteSpace(configured)
                ? new[] { packageRoot, Path.Combine(packageRoot, engine.Name), Path.Combine(containerRoot, engine.Name) }
                    .Select(folder => Path.Combine(folder, executable))
                    .FirstOrDefault(File.Exists) ?? SuperResolutionDetectionService.ResolveBinary(engine, null)
                : configured.Trim();
            // A bare name is what an engine missing from the PATH comes back as.
            if (Path.IsPathFullyQualified(binary) && File.Exists(binary) && ModelsBeside(engine, binary) is { } models)
                found.Add(new(engine, binary, models));
        }
        return found;
    }

    /// <summary>The setting naming an engine executable kept somewhere else, such as OPTIMISARR_REALCUGAN.</summary>
    public static string SettingFor(ISuperResolutionEngine engine) => "OPTIMISARR_" + engine.Name.ToUpperInvariant();

    // The executable may be a link into the folder that really holds the release.
    private static string? ModelsBeside(ISuperResolutionEngine engine, string binary) =>
        new[] { binary, File.ResolveLinkTarget(binary, returnFinalTarget: true)?.FullName }
            .Select(path => Path.GetDirectoryName(path))
            .Where(folder => !string.IsNullOrEmpty(folder))
            .Select(folder => engine.ModelsRootBeside(folder!))
            .FirstOrDefault(root => engine.Presets.Any(preset => Directory.Exists(Path.Combine(root, engine.ModelDirectory(preset)!))));
}
