using Optimisarr.Core.Tools;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Optimisarr.Core.Verification;

public sealed record DecodeHealthResult(bool Healthy, string? Error, int ErrorCount = 0)
{
    /// <summary>
    /// How many moving pictures a healthy decode produced, or null when the decode had errors or
    /// did not report a complete total. Kept off the wire: workers send their own counts.
    /// </summary>
    [JsonIgnore]
    public int? DecodedFrameCount { get; init; }

    public static DecodeHealthResult Ok { get; } = new(true, null, 0);

    public static DecodeHealthResult Unhealthy(string error, int errorCount = 1) => new(false, error, errorCount);
}

/// <summary>
/// Runs a full software decode of a file and reports how many decode errors FFmpeg
/// hit. <c>-f null -</c> decodes every frame without writing an output, and at
/// <c>-v error</c> FFmpeg prints one line per corrupt frame or packet read error.
/// A clean file is decoded in full; a candidate with many errors is stopped once
/// the failure is conclusive, so corrupt media cannot keep the host busy indefinitely.
/// FFmpeg is invoked through an explicit argument list, never a shell string.
/// </summary>
public sealed class DecodeHealthCheck
{
    public const int MaximumUsefulDecodeErrors = 100;
    private static readonly TimeSpan DecodeProgressTimeout = TimeSpan.FromMinutes(5);
    private readonly string _ffmpeg;

    public DecodeHealthCheck(string? ffmpegCommand = null)
    {
        _ffmpeg = string.IsNullOrWhiteSpace(ffmpegCommand) ? "ffmpeg" : ffmpegCommand;
    }

    public async Task<DecodeHealthResult> CheckAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return DecodeHealthResult.Unhealthy($"File does not exist: {path}");
        }

        DecodeIntegrity integrity;
        int? decodedFrames;
        int exitCode;

        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = _ffmpeg,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var argument in BuildArguments(path)) process.StartInfo.ArgumentList.Add(argument);
            using var trace = ToolTrace.Start(process.StartInfo);
            process.Start();
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stalled.CancelAfter(DecodeProgressTimeout);
            var stdoutTask = ReadProgressAsync(process.StandardOutput, stalled, stalled.Token);
            var stderrTask = ReadDecodeErrorsAsync(process.StandardError, process, stalled.Token);

            try
            {
                await process.WaitForExitAsync(stalled.Token);
                decodedFrames = await stdoutTask;
                integrity = await stderrTask;
            }
            catch (OperationCanceledException)
            {
                KillQuietly(process);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                return DecodeHealthResult.Unhealthy(
                    $"FFmpeg made no decode progress for {DecodeProgressTimeout.TotalMinutes:0} minutes; verification stopped to protect the host.");
            }
            exitCode = process.ExitCode;
            trace.Completed(exitCode, integrity.ErrorCount == 0 ? null : $"{integrity.ErrorCount} decode errors reported");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return DecodeHealthResult.Unhealthy(ex.Message);
        }

        // A non-zero exit is a hard decode failure; otherwise the stderr lines (at
        // -v error, one per corrupt frame/packet) are the decode-error tally.
        if (exitCode != 0 && integrity.ErrorCount == 0)
        {
            return DecodeHealthResult.Unhealthy($"ffmpeg decode exited with code {exitCode}");
        }

        return integrity.ErrorCount == 0
            ? DecodeHealthResult.Ok with { DecodedFrameCount = decodedFrames }
            : DecodeHealthResult.Unhealthy(
                integrity.ErrorCount >= MaximumUsefulDecodeErrors
                    ? $"At least {integrity.ErrorCount} decode errors; stopped checking this corrupt candidate. First: {integrity.FirstError}"
                    : integrity.FirstError!,
                integrity.ErrorCount);
    }

    internal static string[] BuildArguments(string path) =>
    [
        "-nostdin", "-v", "error", "-nostats", "-progress", "pipe:1",
        "-threads", "4", "-i", path,
        "-map", "0:V?", "-map", "0:a?",
        // A coarse null-output clock can invent duplicate DTS for valid decoded pictures.
        // Preserve their source clock and cadence; the packet timestamp gate remains separate.
        "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
        // The null muxer discards every wrapped_avframe immediately and needs no
        // 10-second interleave buffer. Without this, a 4K 10-bit file whose video and audio
        // packets sit seconds apart buffers ~240 uncompressed frames (~5.6 GiB RAM),
        // pushing smaller hosts into page thrashing. Use 1 microsecond rather than 0, because
        // FFmpeg treats 0 as unlimited buffering.
        "-max_interleave_delta", "1",
        "-f", "null", "-"
    ];

    private static async Task<int?> ReadProgressAsync(
        StreamReader reader,
        CancellationTokenSource stalled,
        CancellationToken cancellationToken)
    {
        var tracker = new DecodeProgressTracker();
        var count = new HardwareCountProgressTracker();
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            count.Observe(line);
            if (tracker.Observe(line))
            {
                stalled.CancelAfter(DecodeProgressTimeout);
            }
        }

        return count.FinalCount;
    }

    private static async Task<DecodeIntegrity> ReadDecodeErrorsAsync(
        StreamReader reader,
        Process process,
        CancellationToken cancellationToken)
    {
        var errors = new DecodeIntegrityAccumulator();
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            errors.AddLine(line);
            if (errors.Result.ErrorCount >= MaximumUsefulDecodeErrors)
            {
                KillQuietly(process);
                break;
            }
        }

        return errors.Result;
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Best effort; the process is exiting anyway.
        }
    }
}

/// <summary>
/// Tracks forward progress from FFmpeg's <c>-progress pipe:1</c> lines. When a Matroska
/// remux carries an embedded cover image alongside a 4K video stream, <c>out_time=</c> can stay
/// pinned at 00:00:00 while <c>frame=</c> advances steadily through the whole movie, tripping the
/// stall watchdog on a healthy decode.
/// </summary>
internal sealed class DecodeProgressTracker
{
    private TimeSpan? _lastMediaTime;
    private long? _lastFrame;

    public bool Observe(string line)
    {
        if (line.StartsWith("out_time=", StringComparison.Ordinal)
            && TimeSpan.TryParse(line.AsSpan("out_time=".Length),
                System.Globalization.CultureInfo.InvariantCulture, out var mediaTime)
            && (_lastMediaTime is not { } previousTime || mediaTime > previousTime))
        {
            _lastMediaTime = mediaTime;
            return true;
        }

        if (line.StartsWith("frame=", StringComparison.Ordinal)
            && long.TryParse(line.AsSpan("frame=".Length).Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var frame)
            && frame > 0
            && (_lastFrame is not { } previousFrame || frame > previousFrame))
        {
            _lastFrame = frame;
            return true;
        }

        return false;
    }
}
