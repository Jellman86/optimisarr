using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Core.Workers;

/// <summary>The Vulkan device a worker's engine listed, by the index the engine's own <c>-g</c> option takes.</summary>
public sealed record WorkerSuperResolutionVulkanDevice(int Index, string Name, bool IsSoftware = false)
{
    public const int MaximumIndex = 64;
    public const int MaximumNameLength = 160;

    // Shown to an operator and written to a log, so only plain printable text is accepted.
    public bool Valid() =>
        Index is >= 0 and <= MaximumIndex
        && Name is { Length: > 0 and <= MaximumNameLength }
        && Name.All(character => character is >= ' ' and <= '~');
}

/// <summary>One model and scale a worker really upscaled a picture with, and the noise levels it did so at.</summary>
public sealed record WorkerSuperResolutionModelCapability(string Model, int Scale, IReadOnlyList<int>? NoiseLevels = null)
{
    public bool Valid() =>
        WorkerSuperResolutionCapabilities.IsPlainName(Model)
        && Scale is >= 2 and <= 4
        && (NoiseLevels is null || NoiseLevels is { Count: <= 5 } && NoiseLevels.All(level => level is >= -1 and <= 3));
}

/// <summary>One engine a worker proved, on the one device it proved it with.</summary>
public sealed record WorkerSuperResolutionEngineCapability(
    string Engine,
    IReadOnlyList<WorkerSuperResolutionModelCapability> Models,
    WorkerSuperResolutionVulkanDevice Device)
{
    public bool Valid() =>
        WorkerSuperResolutionCapabilities.IsPlainName(Engine)
        && Models is { Count: >= 1 and <= 16 }
        && Models.All(model => model is not null && model.Valid())
        && Device is not null
        && Device.Valid();
}

/// <summary>What one super-resolution job needs a worker to have proved.</summary>
public sealed record SuperResolutionRequirement(string Engine, string Model, int Scale, int NoiseLevel)
{
    public static SuperResolutionRequirement For(SuperResolutionOptions options) =>
        new(options.EngineId, options.Preset, options.Scale, options.NoiseLevel);
}

/// <summary>
/// The super-resolution a worker proved by upscaling a small picture for real with each engine,
/// model and scale it lists, on the device it names, and checking the size of what came out. Never
/// assumed from the platform, an installed binary or a listed device. The server believes nothing
/// else about a worker's engines.
/// </summary>
public sealed record WorkerSuperResolutionCapabilities(IReadOnlyList<WorkerSuperResolutionEngineCapability> Engines)
{
    public bool Valid() =>
        Engines is { Count: <= 4 } && Engines.All(engine => engine is not null && engine.Valid());

    /// <summary>
    /// The proof covering exactly this engine, model, scale and noise level, or null. Software Vulkan
    /// such as llvmpipe passes a small sample but takes days on a film, so it never counts.
    /// </summary>
    public WorkerSuperResolutionEngineCapability? ProofFor(SuperResolutionRequirement need)
    {
        if (!Valid()
            || SuperResolutionEngines.Find(need.Engine) is not { } engine
            || engine.ValidateModel(need.Model, need.Scale, need.NoiseLevel).Count > 0)
        {
            return null;
        }

        return Engines.FirstOrDefault(proved =>
            proved.Engine == engine.Name
            && !proved.Device.IsSoftware
            && proved.Models.Any(model => model.Model == need.Model
                && model.Scale == need.Scale
                // Only Real-CUGAN has noise levels, and each is a different model file.
                && (engine != RealCuganEngine.Instance || model.NoiseLevels?.Contains(need.NoiseLevel) == true)));
    }

    public bool Supports(SuperResolutionRequirement need) => ProofFor(need) is not null;

    internal static bool IsPlainName(string? name) =>
        name is { Length: > 0 and <= 64 } && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
