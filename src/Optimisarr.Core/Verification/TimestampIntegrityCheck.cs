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
    private readonly string _ffprobe;
    private readonly string? _ffmpeg;

    /// <param name="ffmpegCommand">An ffmpeg that can decode on the server's GPU, used only to count frames.</param>
    public TimestampIntegrityCheck(string? ffprobeCommand = null, string? ffmpegCommand = null)
    {
        _ffprobe = string.IsNullOrWhiteSpace(ffprobeCommand) ? "ffprobe" : ffprobeCommand;
        _ffmpeg = string.IsNullOrWhiteSpace(ffmpegCommand) ? null : ffmpegCommand;
    }

    public async Task<TimestampCheckResult> CheckAsync(string path, CancellationToken cancellationToken)
        => await CheckAsync(path, MovingPictureStreamSpecifier, false, cancellationToken);

    /// <summary>Matches the encoder's source demuxing for inputs, such as VC-1, carrying only DTS.</summary>
    public async Task<TimestampCheckResult> CheckSourceAsync(string path, CancellationToken cancellationToken)
        => await CheckAsync(path, MovingPictureStreamSpecifier, true, cancellationToken);

    /// <summary>
    /// Reads the primary audio packet endpoint. This deliberately excludes subtitles and secondary
    /// audio tracks so an unusually long ancillary stream cannot make a complete picture look
    /// truncated.
    /// </summary>
    public async Task<TimestampCheckResult> CheckPrimaryAudioAsync(
        string path,
        CancellationToken cancellationToken)
        => await CheckAsync(path, "a:0", false, cancellationToken);

    /// <summary>
    /// Counts the source's and the candidate's decoded pictures at the same time. The source is always
    /// counted on the CPU: it is the independent reference for picture retention, and a GPU decoder that
    /// dropped pictures during the encode could drop the same ones while counting, so equal counts would
    /// hide the loss. Only the candidate uses the job's GPU, where a short count fails the gate.
    /// </summary>
    public async Task<(int? Source, int? Candidate)> CountSourceAndCandidateAsync(
        string source, string candidate, VmafAcceleration acceleration, CancellationToken cancellationToken)
    {
        var sourceCount = CountDecodedFramesAsync(source, cancellationToken);
        var candidateCount = CountDecodedFramesAsync(candidate, cancellationToken, acceleration);
        await Task.WhenAll(sourceCount, candidateCount);
        return (await sourceCount, await candidateCount);
    }

    /// <summary>
    /// Counts decoded pictures on the GPU when given the job's hardware path and an ffmpeg to use it,
    /// and on the CPU with ffprobe otherwise or when that fails. Never pass a hardware path for a
    /// source; see <see cref="CountSourceAndCandidateAsync"/>.
    /// </summary>
    public async Task<int?> CountDecodedFramesAsync(
        string path, CancellationToken cancellationToken, VmafAcceleration acceleration = VmafAcceleration.None)
    {
        if (_ffmpeg is not null && FramePairing.HardwareCountArguments(path, acceleration) is { } hardware
            && await RunCountAsync(_ffmpeg, hardware, FramePairing.ParseProgressCount, cancellationToken) is { } counted)
            return counted;
        return await RunCountAsync(_ffprobe, FramePairing.CountArguments(path), FramePairing.ParseCount, cancellationToken);
    }

    private static async Task<int?> RunCountAsync(
        string tool, IReadOnlyList<string> arguments, Func<string, int?> parse, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process { StartInfo = new ProcessStartInfo(tool)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            } };
            foreach (var argument in arguments)
                process.StartInfo.ArgumentList.Add(argument);
            process.Start();
            using var stop = cancellationToken.Register(() => KillQuietly(process));
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await Task.WhenAll(output, error, process.WaitForExitAsync(cancellationToken));
            return process.ExitCode == 0 ? parse(await output) : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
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
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return TimestampCheckResult.NotMeasured;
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

            process.Start();

            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            try
            {
                integrity = await PacketTimestampParser.ParseAsync(process.StandardOutput, cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                KillQuietly(process);
                throw;
            }

            await stderrTask;
            exitCode = process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return TimestampCheckResult.NotMeasured;
        }

        // No readable timestamps (probe failed or the stream carries none) means we have
        // no evidence to judge, so abstain rather than fail the output.
        if (exitCode != 0 || integrity.TimestampCount == 0)
        {
            return TimestampCheckResult.NotMeasured;
        }

        return new TimestampCheckResult(
            true,
            integrity.NonMonotonicCount,
            integrity.FirstRegressionDetail,
            integrity.LastPresentationSeconds,
            integrity.TimestampCount,
            integrity.FirstPresentationSeconds);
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
