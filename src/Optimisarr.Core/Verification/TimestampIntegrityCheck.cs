using Optimisarr.Core.Tools;
using System.Diagnostics;

namespace Optimisarr.Core.Verification;

/// <summary>The outcome of reading a file's video packet timestamps.</summary>
/// <param name="Measured">True when ffprobe returned a packet timestamp stream to judge.</param>
/// <param name="NonMonotonicCount">How many packets stepped backward in decode order.</param>
/// <param name="FirstRegressionDetail">A description of the first backward step, or null.</param>
/// <param name="LastPresentationSeconds">The latest packet endpoint, i.e. where the selected stream ends, or null.</param>
public sealed record TimestampCheckResult(
    bool Measured,
    int NonMonotonicCount,
    string? FirstRegressionDetail,
    double? LastPresentationSeconds,
    // How many packets carried a timestamp. This is not necessarily the decoded frame count. Null
    // from an older worker's evidence, which then keeps timestamp pairing. See FramePairing.
    int? PacketCount = null,
    // Earliest packet presentation (or decode) time, for containers like AVI whose header
    // reports start_time = 0 even when leading padding delays the first real video packet.
    double? FirstPresentationSeconds = null)
{
    public static TimestampCheckResult NotMeasured { get; } = new(false, 0, null, null);

    /// <summary>
    /// All video packet presentation timestamps sorted in ascending presentation order, when
    /// collected locally and every video packet carried a finite PTS. Never serialised over
    /// remote worker verification payloads.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<double>? SortedPresentationTimestamps { get; init; }
}
/// <summary>
/// Reads the output's video packet timestamps with ffprobe and, via the pure
/// <see cref="PacketTimestampParser"/>, tallies any decode timestamp that steps backward
/// and tracks the latest presentation time (where the video actually ends). This is a
/// metadata-only read (<c>-show_entries packet=pts_time,dts_time</c>), not a decode, and
/// one pass feeds both the monotonicity and truncated-tail gates. It still traverses the
/// source, so callers must not repeat it on each queue poll or worker claim. ffprobe uses
/// an explicit argument list, never a shell string. A probe that yields no timestamps is
/// reported as not-measured so the gates abstain rather than blocking on missing evidence.
/// </summary>
public sealed class TimestampIntegrityCheck
{
    // Uppercase V excludes attached pictures and thumbnails, matching MediaProbeService's
    // primary video selection. Lowercase v:0 can measure a single cover-art packet instead.
    public const string MovingPictureStreamSpecifier = "V:0";
    private static readonly TimeSpan DefaultHardwareCountProgressTimeout = TimeSpan.FromMinutes(5);
    private readonly string _ffprobe;
    private readonly string? _ffmpeg;
    private readonly TimeSpan _hardwareCountProgressTimeout;

    /// <param name="ffprobeCommand">The ffprobe binary used for timestamp and CPU frame-count checks.</param>
    /// <param name="ffmpegCommand">An ffmpeg that can decode on the server's GPU, used only to count candidate frames.</param>
    public TimestampIntegrityCheck(string? ffprobeCommand = null, string? ffmpegCommand = null)
        : this(ffprobeCommand, ffmpegCommand, DefaultHardwareCountProgressTimeout)
    {
    }

    internal TimestampIntegrityCheck(
        string? ffprobeCommand,
        string? ffmpegCommand,
        TimeSpan hardwareCountProgressTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(hardwareCountProgressTimeout, TimeSpan.Zero);
        _ffprobe = string.IsNullOrWhiteSpace(ffprobeCommand) ? "ffprobe" : ffprobeCommand;
        _ffmpeg = string.IsNullOrWhiteSpace(ffmpegCommand) ? null : ffmpegCommand;
        _hardwareCountProgressTimeout = hardwareCountProgressTimeout;
    }

    public async Task<TimestampCheckResult> CheckAsync(string path, CancellationToken cancellationToken)
        => await CheckAsync(path, MovingPictureStreamSpecifier, false, false, cancellationToken);

    public async Task<TimestampCheckResult> CheckAsync(
        string path,
        bool collectPresentationTimestamps,
        CancellationToken cancellationToken)
        => await CheckAsync(path, MovingPictureStreamSpecifier, false, collectPresentationTimestamps, cancellationToken);

    /// <summary>Matches the encoder's source demuxing for inputs, such as VC-1, carrying only DTS.</summary>
    public async Task<TimestampCheckResult> CheckSourceAsync(string path, CancellationToken cancellationToken)
        => await CheckAsync(path, MovingPictureStreamSpecifier, true, false, cancellationToken);

    /// <summary>
    /// Reads the source video packet timestamps. When <paramref name="collectPresentationTimestamps"/>
    /// is true, first scans without <c>+genpts</c> so missing stored packet PTS (such as VfW MPEG-4
    /// MKVs) are never hidden behind synthesized timestamps; if any packet lacks a stored PTS, re-reads
    /// with <c>+genpts</c> for tail/sync checks while leaving <see cref="TimestampCheckResult.SortedPresentationTimestamps"/> null.
    /// </summary>
    public async Task<TimestampCheckResult> CheckSourceAsync(
        string path,
        bool collectPresentationTimestamps,
        CancellationToken cancellationToken)
    {
        if (!collectPresentationTimestamps)
        {
            return await CheckAsync(path, MovingPictureStreamSpecifier, true, false, cancellationToken);
        }

        var (result, hasMissingPts) = await CheckWithDetailsAsync(
            path,
            MovingPictureStreamSpecifier,
            generateMissingPts: false,
            collectPresentationTimestamps: true,
            cancellationToken);
        if (!hasMissingPts)
        {
            return result;
        }

        return await CheckAsync(path, MovingPictureStreamSpecifier, true, false, cancellationToken);
    }

    /// <summary>
    /// Reads the primary audio packet endpoint. This deliberately excludes subtitles and secondary
    /// audio tracks so an unusually long ancillary stream cannot make a complete picture look
    /// truncated.
    /// </summary>
    public async Task<TimestampCheckResult> CheckPrimaryAudioAsync(
        string path,
        CancellationToken cancellationToken)
        => await CheckAsync(path, "a:0", false, false, cancellationToken);

    /// <summary>
    /// Counts the source's and the candidate's decoded pictures. The source is always counted on the
    /// CPU: it is the independent reference for picture retention, and a GPU decoder that dropped
    /// pictures during the encode could drop the same ones while counting, so equal counts would
    /// hide the loss. Only the candidate uses the job's GPU, where a short count fails the gate.
    /// Runs both counts concurrently only when a hardware count path is active; CPU-only runs stay
    /// sequential so thread usage does not double.
    /// </summary>
    public async Task<(int? Source, int? Candidate)> CountSourceAndCandidateAsync(
        string source, string candidate, VmafAcceleration acceleration, CancellationToken cancellationToken)
    {
        if (_ffmpeg is not null && FramePairing.HardwareCountArguments(candidate, acceleration) is { } hardware)
        {
            var sourceCount = CountDecodedFramesAsync(source, cancellationToken);
            var candidateCount = RunHardwareCountAsync(_ffmpeg, hardware, cancellationToken);
            await Task.WhenAll(sourceCount, candidateCount);
            var sourceFrames = await sourceCount;
            // If the GPU count failed early, run the CPU fallback only after the source count
            // finishes so two 4-thread ffprobe decodes never overlap.
            var candidateFrames = await candidateCount is > 0 and var counted
                ? counted
                : await RunCpuCountAsync(candidate, cancellationToken);
            return (sourceFrames, candidateFrames);
        }

        var sequentialSource = await CountDecodedFramesAsync(source, cancellationToken);
        var sequentialCandidate = await CountDecodedFramesAsync(candidate, cancellationToken);
        return (sequentialSource, sequentialCandidate);
    }

    /// <summary>Counts decoded pictures on the CPU with ffprobe.</summary>
    public Task<int?> CountDecodedFramesAsync(string path, CancellationToken cancellationToken) =>
        RunCpuCountAsync(path, cancellationToken);

    /// <summary>
    /// Counts a candidate's decoded pictures on the GPU when given the job's hardware path and an
    /// ffmpeg to use it, and falls back to the CPU count with ffprobe otherwise or when the GPU
    /// count fails, emits stderr errors, stalls, or reports no positive frame total.
    /// </summary>
    internal async Task<int?> CountCandidateDecodedFramesAsync(
        string path, VmafAcceleration acceleration, CancellationToken cancellationToken)
    {
        if (_ffmpeg is not null && FramePairing.HardwareCountArguments(path, acceleration) is { } hardware
            && await RunHardwareCountAsync(_ffmpeg, hardware, cancellationToken) is > 0 and var counted)
        {
            return counted;
        }

        return await RunCpuCountAsync(path, cancellationToken);
    }

    private async Task<int?> RunCpuCountAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = CreateProcess(_ffprobe, FramePairing.CountArguments(path));
            using var trace = ToolTrace.Start(process.StartInfo);
            process.Start();
            using var readers = new CancellationTokenSource();
            var outputTask = process.StandardOutput.ReadToEndAsync(readers.Token);
            var errorTask = ReadBoundedStderrAsync(process.StandardError, readers.Token);

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await Task.WhenAll(outputTask, errorTask).WaitAsync(cancellationToken).ConfigureAwait(false);
                trace.Completed(process.ExitCode);
                return process.ExitCode == 0 ? FramePairing.ParseCount(await outputTask.ConfigureAwait(false)) : null;
            }
            catch (OperationCanceledException)
            {
                await StopProcessAsync(process, readers, outputTask, errorTask).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            catch
            {
                await StopProcessAsync(process, readers, outputTask, errorTask).ConfigureAwait(false);
                throw;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException
            && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task<int?> RunHardwareCountAsync(
        string ffmpeg,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = CreateProcess(ffmpeg, arguments);
            // Quick Sync opens libva itself, which then reports each start-up on stderr whatever ffmpeg's
            // log level, and any stderr discards the count. Level 1 leaves only the library's errors.
            process.StartInfo.Environment["LIBVA_MESSAGING_LEVEL"] = "1";
            using var trace = ToolTrace.Start(process.StartInfo);
            process.Start();
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var readers = new CancellationTokenSource();
            stalled.CancelAfter(_hardwareCountProgressTimeout);
            void RenewDeadline()
            {
                if (!stalled.IsCancellationRequested)
                {
                    try
                    {
                        stalled.CancelAfter(_hardwareCountProgressTimeout);
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }

            var progressTask = ReadHardwareProgressAsync(process.StandardOutput, RenewDeadline, readers.Token);
            var stderrTask = ReadBoundedStderrAsync(process.StandardError, readers.Token);

            int? count;
            bool hasStderr;
            int exitCode;
            try
            {
                await process.WaitForExitAsync(stalled.Token).ConfigureAwait(false);
                await Task.WhenAll(progressTask, stderrTask).WaitAsync(stalled.Token).ConfigureAwait(false);
                count = await progressTask.ConfigureAwait(false);
                hasStderr = await stderrTask.ConfigureAwait(false);
                exitCode = process.ExitCode;
                trace.Completed(exitCode);
            }
            catch (OperationCanceledException)
            {
                await StopProcessAsync(process, readers, progressTask, stderrTask).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return null;
            }
            catch
            {
                await StopProcessAsync(process, readers, progressTask, stderrTask).ConfigureAwait(false);
                throw;
            }

            return exitCode == 0 && !hasStderr && count is > 0 ? count : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException
            && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private static Process CreateProcess(string executable, IReadOnlyList<string> arguments)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        return process;
    }

    private static async Task<int?> ReadHardwareProgressAsync(
        StreamReader reader,
        Action onProgress,
        CancellationToken cancellationToken)
    {
        var tracker = new HardwareCountProgressTracker();
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (tracker.Observe(line))
            {
                onProgress();
            }
        }

        return tracker.FinalCount;
    }

    // Drain stderr in fixed-size chunks so a noisy decoder cannot exhaust memory or block on a
    // full pipe buffer, while still detecting any non-whitespace error output at -v error.
    private static async Task<bool> ReadBoundedStderrAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var hasNonWhitespace = false;
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (!hasNonWhitespace && !buffer.AsSpan(0, read).IsWhiteSpace())
            {
                hasNonWhitespace = true;
            }
        }

        return hasNonWhitespace;
    }

    private static async Task StopProcessAsync(
        Process process,
        CancellationTokenSource readers,
        params Task[] drains)
    {
        KillQuietly(process);
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(cleanup.Token).ConfigureAwait(false);
            await Task.WhenAll(drains).WaitAsync(cleanup.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            // Readers outlive the watchdog so killed children can close both pipes normally.
            // Cancel any remaining read only after the bounded reap/drain attempt.
            await readers.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(drains).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }

    internal static IReadOnlyList<string> Arguments(string path, string streamSpecifier, bool generateMissingPts) =>
    [
        .. generateMissingPts ? new[] { "-fflags", "+genpts" } : [],
        "-v", "error", "-select_streams", streamSpecifier,
        "-show_entries", "packet=pts_time,dts_time,duration_time", "-of", "csv=p=0", path
    ];

    private async Task<TimestampCheckResult> CheckAsync(
        string path,
        string streamSpecifier,
        bool generateMissingPts,
        bool collectPresentationTimestamps,
        CancellationToken cancellationToken) =>
        (await CheckWithDetailsAsync(
            path,
            streamSpecifier,
            generateMissingPts,
            collectPresentationTimestamps,
            cancellationToken)).Result;

    private async Task<(TimestampCheckResult Result, bool HasMissingPresentationTimestamp)> CheckWithDetailsAsync(
        string path,
        string streamSpecifier,
        bool generateMissingPts,
        bool collectPresentationTimestamps,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (TimestampCheckResult.NotMeasured, false);
        }

        TimestampIntegrity integrity;
        int exitCode;

        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = _ffprobe,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in Arguments(path, streamSpecifier, generateMissingPts))
                process.StartInfo.ArgumentList.Add(argument);

            using var trace = ToolTrace.Start(process.StartInfo);
            process.Start();

            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            try
            {
                integrity = await PacketTimestampParser.ParseAsync(
                    process.StandardOutput,
                    cancellationToken,
                    collectPresentationTimestamps);
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                KillQuietly(process);
                throw;
            }

            exitCode = process.ExitCode;
            trace.Completed(exitCode, await stderrTask);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (TimestampCheckResult.NotMeasured, false);
        }

        // No readable timestamps (probe failed or the stream carries none) means we have
        // no evidence to judge, so abstain rather than fail the output.
        if (exitCode != 0 || integrity.TimestampCount == 0)
        {
            return (TimestampCheckResult.NotMeasured, exitCode == 0 && integrity.HasMissingPresentationTimestamp);
        }

        var result = new TimestampCheckResult(
            true,
            integrity.NonMonotonicCount,
            integrity.FirstRegressionDetail,
            integrity.LastPresentationSeconds,
            integrity.TimestampCount,
            integrity.FirstPresentationSeconds)
        {
            SortedPresentationTimestamps = integrity.SortedPresentationTimestamps
        };
        return (result, integrity.HasMissingPresentationTimestamp);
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
