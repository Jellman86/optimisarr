using System.Globalization;
using Optimisarr.Core.Queue;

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

    /// <summary>Eight 4K pictures. Each picture being saved takes memory for itself and for its PNG.</summary>
    private const long MaximumPixelsBeingSaved = MaximumSavers * 3840L * 2160;

    /// <summary>The engine's own load and upscale threads, with half of the processors saving.</summary>
    public static string For(int processors, PictureSize upscaled)
    {
        var savers = Math.Min(processors / 2, MaximumPixelsBeingSaved / Math.Max(1, (long)upscaled.Width * upscaled.Height));
        return "1:2:" + Math.Clamp(savers, EngineSavers, MaximumSavers).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Fills in the threads for a GPU run nobody has set them for. In CPU mode upscaling itself needs
    /// the processors, so the engine keeps its own choice. A CPU limit above 0 counts as the number of
    /// processors, but never as more than there are: inside a container the engine would see them all.
    /// </summary>
    public static SuperResolutionOptions Apply(
        SuperResolutionOptions options, PictureSize upscaled, int processors, int cpuThreadLimit = 0) =>
        options.Device == "cpu" || !string.IsNullOrWhiteSpace(options.ThreadSpec)
            ? options
            : options with { ThreadSpec = For(cpuThreadLimit > 0 ? Math.Min(cpuThreadLimit, processors) : processors, upscaled) };
}
