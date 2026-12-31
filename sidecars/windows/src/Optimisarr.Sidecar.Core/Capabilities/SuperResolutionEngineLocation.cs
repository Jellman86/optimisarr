using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Sidecar.Core.Capabilities;

/// <summary>One engine installed on this machine, with the models beside it. Finding it proves nothing.</summary>
public sealed record SuperResolutionEngineLocation(ISuperResolutionEngine Engine, string BinaryPath, string ModelsRoot)
{
    /// <summary>Where the Linux image keeps its engines, one folder each.</summary>
    public const string LinuxContainerRoot = "/opt";

    /// <summary>
    /// The engines this machine has. A configured path is used alone. Otherwise each is looked for beside
    /// the worker, in its own folder there, under <paramref name="containerRoot"/>, then on the PATH.
    /// </summary>
    /// <param name="containerRoot">Null on Windows, where any user may create such a folder at the root of
    /// the drive and have the worker service run what they put there.</param>
    public static IReadOnlyList<SuperResolutionEngineLocation> FindAll(
        string packageRoot, Func<string, string?> read, string? containerRoot, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var found = new List<SuperResolutionEngineLocation>();
        foreach (var engine in SuperResolutionEngines.All)
        {
            var configured = read(SettingFor(engine));
            var executable = engine.BinaryName + (OperatingSystem.IsWindows() ? ".exe" : "");
            var binary = string.IsNullOrWhiteSpace(configured)
                ? new[] { packageRoot, Path.Combine(packageRoot, engine.Name), containerRoot is null ? null : Path.Combine(containerRoot, engine.Name) }
                    .OfType<string>()
                    .Select(folder => Path.Combine(folder, executable))
                    .FirstOrDefault(exists) ?? SuperResolutionDetectionService.ResolveBinary(engine, null)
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
