using System.Diagnostics;
using Optimisarr.Core.Tools;

namespace Optimisarr.Core.SuperResolution;

/// <summary>Reads the facts super-resolution needs about one video file.</summary>
public interface ISuperResolutionSourceProbe
{
    Task<SuperResolutionSource> ProbeAsync(string path, bool deinterlaced, CancellationToken cancellationToken);
}

/// <summary>One ffprobe of a file's streams, read by <see cref="SuperResolutionSource"/>.</summary>
public sealed class SuperResolutionSourceProbe(string ffprobeCommand) : ISuperResolutionSourceProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public async Task<SuperResolutionSource> ProbeAsync(string path, bool deinterlaced, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(ffprobeCommand)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        foreach (var argument in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Limit);
        using var trace = ToolTrace.Start(process.StartInfo);
        process.Start();
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            trace.Completed(process.ExitCode, await error, await output);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Probing {Path.GetFileName(path)} for super-resolution failed: {(await error).Trim()}");
            }
            return SuperResolutionSource.Parse(await output, deinterlaced);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
