using Optimisarr.Core.Verification;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// Escapes a path where FFmpeg expects an unquoted filter option value (such as
/// <c>libvmaf=…:log_path=…</c>). Delegates to <see cref="FfmpegFilterOptionPath.Escape"/> so the
/// server, Windows sidecar, and Linux sidecar share one verified two-pass escaping rule.
/// </summary>
public static class FilterPath
{
    public static string ForFilterOption(string path) =>
        FfmpegFilterOptionPath.Escape(path);
}
