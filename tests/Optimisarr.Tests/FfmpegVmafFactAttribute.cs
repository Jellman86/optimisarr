using System.Diagnostics;

namespace Optimisarr.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class FfmpegVmafFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> UnavailableReason = new(DetectUnavailableReason);

    public FfmpegVmafFactAttribute()
    {
        var required = string.Equals(
            Environment.GetEnvironmentVariable("OPTIMISARR_REQUIRE_FFMPEG_VMAF_TESTS"),
            "1",
            StringComparison.Ordinal);
        if (!required && UnavailableReason.Value is { } reason)
        {
            Skip = reason;
        }
    }

    private static string? DetectUnavailableReason()
    {
        if (!CanRun("ffprobe", ["-version"]))
        {
            return "Requires local ffprobe on PATH.";
        }

        if (!TryCapture("ffmpeg", ["-hide_banner", "-filters"], out var filters)
            || !filters.Contains("libvmaf", StringComparison.Ordinal))
        {
            return "Requires local ffmpeg with libvmaf on PATH.";
        }

        if (!TryCapture("ffmpeg", ["-hide_banner", "-encoders"], out var encoders)
            || !encoders.Contains("libx264", StringComparison.Ordinal)
            || !encoders.Contains("libx265", StringComparison.Ordinal))
        {
            return "Requires local ffmpeg with libx264 and libx265 on PATH.";
        }

        return null;
    }

    private static bool CanRun(string executable, string[] arguments) =>
        TryCapture(executable, arguments, out _);

    private static bool TryCapture(string executable, string[] arguments, out string stdout)
    {
        stdout = string.Empty;
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executable)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }
            process.Start();
            var output = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            stdout = output;
            return process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
