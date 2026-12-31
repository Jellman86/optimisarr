using System.Globalization;

namespace Optimisarr.Core.SuperResolution;

/// <summary>
/// How many threads the engines use to load, upscale and save pictures (their <c>-j</c> option).
/// They save two at a time unless told otherwise. Compressing a 4K PNG takes a processor core about
/// half a second, so a fast GPU would spend much of its time waiting for its pictures to be saved.
/// </summary>
public static class SuperResolutionThreads
{
    private const int EngineSavers = 2;
    private const int MaximumSavers = 8;

    /// <summary>The engine's own load and upscale threads, with half of the processors saving.</summary>
    public static string For(int processors) =>
        "1:2:" + Math.Clamp(processors / 2, EngineSavers, MaximumSavers).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Fills in the threads for a GPU run nobody has set them for. In CPU mode upscaling itself needs
    /// the processors, so the engine keeps its own choice.
    /// </summary>
    public static SuperResolutionOptions Apply(SuperResolutionOptions options, int processors) =>
        options.Device == "cpu" || !string.IsNullOrWhiteSpace(options.ThreadSpec)
            ? options
            : options with { ThreadSpec = For(processors) };
}
