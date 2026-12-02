using Optimisarr.Core.Domain;

namespace Optimisarr.Core.Queue;

/// <summary>Chooses when source decoding may safely use the selected hardware decoder.</summary>
public static class HardwareDecodePolicy
{
    public static bool SupportsProvedWorkerSource(string? codec, string? pixelFormat, string? profile) =>
        string.Equals(codec, "h264", StringComparison.OrdinalIgnoreCase)
        && string.Equals(pixelFormat, "yuv420p", StringComparison.OrdinalIgnoreCase)
        && profile?.ToLowerInvariant() is "baseline" or "constrained baseline" or "main" or "high";

    /// <summary>
    /// Keeps short interactive video comparisons on software decode. Some hardware decoders expose
    /// reordered frames before an input seek (notably QSV with long-GOP H.264), so the encoded clip
    /// can begin several frames before the requested source window and produce a meaningless VMAF
    /// comparison. These clips are deliberately short; preserving exact frame identity is more
    /// important than accelerating their decode, while the selected hardware encoder remains in use.
    /// </summary>
    public static bool ShouldUse(
        bool configured,
        bool isDisposable,
        MediaKind kind,
        string? videoCodec,
        int? clipSeconds,
        // A software picture filter — the downscale — cannot consume frames that a hardware
        // decoder left on the GPU; ffmpeg fails the graph outright. Decoding in software keeps the
        // filter working while the selected hardware encoder stays in use.
        bool requiresSoftwareFilter = false,
        // A source this machine's GPU cannot decode stays in system memory, and the
        // hardware-only filter chain (scale_qsv) then fails before a single picture is written.
        bool sourceDecodableHere = true) =>
        configured
        && !requiresSoftwareFilter
        && sourceDecodableHere
        && !(isDisposable
            && kind is not (MediaKind.Audio or MediaKind.Image)
            && videoCodec is not null
            && clipSeconds is > 0);

    private static readonly HashSet<string> IgpuDecodableCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "h264", "hevc", "av1", "vp8", "vp9", "mpeg2video", "vc1", "wmv3", "mjpeg"
    };

    /// <summary>
    /// Whether the server's iGPU decodes this source codec via QSV/VA-API. Unknown codecs are
    /// left to the hardware decoder as before.
    /// </summary>
    public static bool LocalHardwareDecodes(string? sourceVideoCodec) =>
        string.IsNullOrWhiteSpace(sourceVideoCodec) || IgpuDecodableCodecs.Contains(sourceVideoCodec);
}
