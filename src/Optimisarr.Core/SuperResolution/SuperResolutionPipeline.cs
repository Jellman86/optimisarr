using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Tools;

namespace Optimisarr.Core.SuperResolution;

/// <summary>Outcome of a bounded super-resolution pipeline execution.</summary>
public sealed record SuperResolutionRunResult(int ExitCode, string? Error, string? Log)
{
    /// <summary>The attempt failed with its working space used up, which says nothing about the source.</summary>
    public bool OutOfSpace { get; init; }
}

/// <summary>Everything one super-resolution attempt runs, fixed before the first process starts.</summary>
/// <param name="FramesPerBatch">The most pictures whose source and upscale may be on disk at once.</param>
/// <param name="WorstCaseBatchBytes">The most space those pictures may take.</param>
public sealed record SuperResolutionRunRequest(
    string FfmpegPath,
    string EnginePath,
    IReadOnlyList<string> DecoderArguments,
    IReadOnlyList<string> EncoderArguments,
    Func<string, string, IReadOnlyList<string>> EngineArguments,
    string Workspace,
    PictureSize ExpectedUpscaled,
    int? ExpectedFrames,
    int FramesPerBatch,
    long WorstCaseBatchBytes,
    long ReserveBytes,
    TimeSpan StallLimit)
{
    /// <summary>The copy that adds the source's attachments once the encode succeeds.</summary>
    public SuperResolutionFinish? Finish { get; init; }
}

/// <summary>
/// A stream copy into the candidate that adds what the encode cannot carry without mistiming the
/// audio: the source's attachments. FFmpeg reads the whole source before it writes the candidate,
/// so the copy may run silent for <see cref="ReadAllowance"/> on top of the stall limit.
/// </summary>
public sealed record SuperResolutionFinish(IReadOnlyList<string> Arguments, string CandidatePath, TimeSpan ReadAllowance)
{
    /// <summary>A pessimistic read rate for a busy pool, a USB disk or a network share.</summary>
    public const long SlowReadBytesPerSecond = 20L * 1024 * 1024;

    public static TimeSpan AllowanceFor(long sourceBytes) => TimeSpan.FromSeconds((double)Math.Max(0, sourceBytes) / SlowReadBytesPerSecond);
}

/// <summary>Host hooks: free space, pause state, process registration, progress and cleanup.</summary>
/// <param name="ReportProgress">The share of pictures upscaled so far.</param>
/// <param name="ReportBatchCompleted">A batch has been encoded. Called beside <paramref name="ReportProgress"/>, never beside itself.</param>
public sealed record SuperResolutionRunHooks(
    Func<long?> FreeBytes,
    Func<bool> IsPaused,
    Func<int, IDisposable?> TrackProcess,
    Func<double, Task> ReportProgress,
    Func<int, IDisposable?>? TrackEncoder = null,
    Func<string, bool>? TryReportEngineOutput = null,
    Action<int, int, int?>? ReportBatchCompleted = null,
    Action<string>? DeleteDirectory = null);

/// <summary>
/// The super-resolution pipeline as a bounded stream, shared by the server and Windows/Linux
/// sidecar workers. The decoder writes PNG pictures to a pipe that is read one batch at a time;
/// the engine upscales that batch directory to directory; the upscaled pictures are written in
/// order to a single encoder's stdin; then the batch is deleted. The three run side by side on
/// neighbouring batches, each half the size the attempt was allowed, so the pictures on disk never
/// need more than that allowance, whatever the video's length. Every process is owned: it is
/// killed and awaited before scratch is removed, its log is bounded, and one pause-aware watchdog
/// stops the attempt when nothing advances.
/// </summary>
public static class SuperResolutionPipeline
{
    /// <summary>
    /// How long an attempt may go without a new picture or a growing file before it is stopped. The
    /// slowest supported GPU still finishes a picture well inside it.
    /// </summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(1);

    public static async Task<SuperResolutionRunResult> RunAsync(
        SuperResolutionRunRequest request, SuperResolutionRunHooks hooks, CancellationToken cancellationToken)
    {
        if (SuperResolutionScratch.PrepareAttempt(request.Workspace) is { } refusal)
            return new SuperResolutionRunResult(-1, refusal, null);
        using var stalled = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stalled.Token);
        var token = linked.Token;
        using var stages = new SuperResolutionStages(token);
        var clock = new ProgressClock();
        var processes = new List<OwnedProcess>();
        string? stallReason = null;
        var watchdog = WatchAsync(clock, request.StallLimit, hooks.IsPaused, reason => { stallReason = reason; stalled.Cancel(); }, token);
        try
        {
            var decoder = Start(processes, request.FfmpegPath, request.DecoderArguments, hooks, readStdout: true, writeStdin: false);
            var encoder = Start(processes, request.FfmpegPath, request.EncoderArguments, hooks, readStdout: false, writeStdin: true, isEncoder: true);
            // Two halves of the allowance: the engine works on one while the pictures after it are read
            // and those before it are encoded, so the GPU never waits for either.
            var overlaps = request.FramesPerBatch >= 2 * SuperResolutionBatchPlan.MinimumFrames;
            var batchFrames = overlaps ? request.FramesPerBatch / 2 : request.FramesPerBatch;
            var upscaled = 0;
            Task<int>? encoding = null;
            var batch = await stages.Start(() => ReadBatchAsync(request, hooks, decoder, 0, batchFrames, clock, stages.Token));
            while (batch is { } current)
            {
                var following = overlaps ? stages.Start(ReadFollowing) : null;
                if (await RunEngineAsync(request, hooks, processes, current.Input, current.Output, upscaled, reportDevice: current.Number == 0, clock, stages.Token) is { } failed)
                {
                    return failed with { OutOfSpace = SpaceIsUsedUp() };
                }
                var encodedBefore = upscaled;
                upscaled += current.Frames;
                if (request.ExpectedFrames is > 0 and var expected)
                {
                    await hooks.ReportProgress(Math.Min(1.0, (double)upscaled / expected));
                }

                // These pictures take the place of the ones before them, which must be gone first.
                if (encoding is not null) await encoding;
                DeleteQuietly(current.Input, hooks.DeleteDirectory);
                encoding = stages.Start(() => EncodeBatchAsync(request, hooks, encoder, current, encodedBefore, clock, stages.Token));
                if (!overlaps) await encoding;
                batch = await (following ?? stages.Start(ReadFollowing));

                Task<Batch?> ReadFollowing() => ReadBatchAsync(request, hooks, decoder, current.Number + 1, batchFrames, clock, stages.Token);
            }
            if (encoding is not null) await encoding;

            await encoder.Stdin!.FlushAsync(token);
            encoder.Stdin.Close();
            await decoder.WaitAsync(token);
            if (decoder.ExitCode != 0)
            {
                return Failed($"Frame decoding failed with exit code {decoder.ExitCode}.");
            }
            await encoder.WaitAsync(token);
            if (encoder.ExitCode != 0)
            {
                return Failed($"Encoding the upscaled pictures failed with exit code {encoder.ExitCode}.");
            }
            if (request.Finish is { } finish)
            {
                // Both have exited; disposing them now releases a hardware encoder's slot for the
                // copy, and their logs stay readable.
                await decoder.DisposeAsync();
                await encoder.DisposeAsync();
                var copy = Start(processes, request.FfmpegPath, finish.Arguments, hooks, readStdout: false, writeStdin: false);
                await WaitForCopyAsync(copy, finish, clock, token);
                if (copy.ExitCode != 0)
                {
                    TryDeleteFile(finish.CandidatePath);
                    return Failed($"Adding the source's attachments, such as subtitle fonts, failed with exit code {copy.ExitCode}.");
                }
            }
            return new SuperResolutionRunResult(0, null, Logs(processes));
        }
        catch (Exception error)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Stopping one stage ends the others too, so only the first failure says what went wrong.
            var cause = stages.FirstFailure ?? error;
            if (stalled.IsCancellationRequested)
            {
                return Failed(stallReason ?? "Super-resolution stopped making progress.");
            }
            switch (cause)
            {
                case OutOfRoomException:
                    return Failed(cause.Message) with { OutOfSpace = true };
                case InvalidDataException:
                    return Failed(cause.Message);
                case IOException:
                    // A pipe closed under us: one of the processes ended early. Its own log says why.
                    return Failed($"A super-resolution process ended unexpectedly: {cause.Message}");
                default:
                    ExceptionDispatchInfo.Throw(cause);
                    throw;
            }
        }
        finally
        {
            linked.Cancel();
            foreach (var process in processes)
            {
                await process.DisposeAsync();
            }
            await stages.SettleAsync();
            try { await watchdog; } catch (OperationCanceledException) { }
            if (SuperResolutionScratch.MayRemoveAttempt(request.Workspace))
                DeleteQuietly(request.Workspace, hooks.DeleteDirectory);
        }

        SuperResolutionRunResult Failed(string error) => new(-1, error, Logs(processes)) { OutOfSpace = SpaceIsUsedUp() };

        // Asked before the workspace is removed: a process that failed on a full disk rarely says so.
        bool SpaceIsUsedUp() => hooks.FreeBytes() is { } left && left < request.ReserveBytes;
    }

    public static string FrameName(int index) => "f" + index.ToString("D8", CultureInfo.InvariantCulture) + ".png";

    /// <summary>One batch of pictures in scratch: the source's, and where the engine puts their upscales.</summary>
    private sealed record Batch(int Number, string Input, string Output, int Frames);

    /// <summary>The disk cannot hold the next batch above the free-space reserve.</summary>
    private sealed class OutOfRoomException(string message) : Exception(message);

    /// <summary>Reads the decoder's next pictures into scratch, or returns null at the end of the video.</summary>
    private static async Task<Batch?> ReadBatchAsync(SuperResolutionRunRequest request, SuperResolutionRunHooks hooks,
        OwnedProcess decoder, int number, int maximumFrames, ProgressClock clock, CancellationToken token)
    {
        // Only another picture needs room: the end of the video must not be refused for space a batch
        // that will never be read would have used.
        if (await PngStreamReader.ReadNextAsync(decoder.Stdout!, token) is not { } first)
        {
            return null;
        }
        if (RoomForPictures(request.Workspace, hooks.FreeBytes) is { } room && room - request.WorstCaseBatchBytes < request.ReserveBytes)
        {
            throw new OutOfRoomException($"Super-resolution stopped: the next batch needs up to {Gib(request.WorstCaseBatchBytes)} GiB " +
                $"of working space above the {Gib(request.ReserveBytes)} GiB reserve, and only {Gib(room)} GiB is free.");
        }

        var input = Path.Combine(request.Workspace, $"in-{number:D6}");
        var output = Path.Combine(request.Workspace, $"out-{number:D6}");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        await File.WriteAllBytesAsync(Path.Combine(input, FrameName(0)), first, token);
        var frames = 1;
        clock.Touch();
        while (frames < maximumFrames && await PngStreamReader.ReadNextAsync(decoder.Stdout!, token) is { } picture)
        {
            await File.WriteAllBytesAsync(Path.Combine(input, FrameName(frames)), picture, token);
            frames++;
            clock.Touch();
        }
        return new Batch(number, input, output, frames);
    }

    /// <summary>Hands a batch's upscaled pictures to the encoder in order, removes them, and returns how many there were.</summary>
    private static async Task<int> EncodeBatchAsync(SuperResolutionRunRequest request, SuperResolutionRunHooks hooks,
        OwnedProcess encoder, Batch batch, int encodedBefore, ProgressClock clock, CancellationToken token)
    {
        for (var index = 0; index < batch.Frames; index++)
        {
            var path = Path.Combine(batch.Output, FrameName(index));
            if (!File.Exists(path))
            {
                throw new InvalidDataException($"The engine did not produce picture {encodedBefore + index + 1}; reassembling would drop a frame.");
            }
            var upscaled = await File.ReadAllBytesAsync(path, token);
            var size = PngStreamReader.Dimensions(upscaled);
            if (size != request.ExpectedUpscaled)
            {
                throw new InvalidDataException($"The engine produced a {size.Width}x{size.Height} picture where " +
                    $"{request.ExpectedUpscaled.Width}x{request.ExpectedUpscaled.Height} was expected.");
            }
            await encoder.Stdin!.WriteAsync(upscaled, token);
            clock.Touch();
        }
        DeleteQuietly(batch.Output, hooks.DeleteDirectory);
        hooks.ReportBatchCompleted?.Invoke(batch.Number + 1, encodedBefore + batch.Frames, request.ExpectedFrames);
        return batch.Frames;
    }

    /// <summary>
    /// The free space plus what this attempt's pictures already use, since they are part of its
    /// allowance. The other stages add and delete pictures meanwhile, so they are counted before and
    /// after the disk is asked: one that was there when it answered is then in at least one count.
    /// </summary>
    private static long? RoomForPictures(string workspace, Func<long?> freeBytes)
    {
        var pictures = new Dictionary<string, long>();
        CountPictures();
        var free = freeBytes();
        CountPictures();
        return free + pictures.Values.Sum();

        void CountPictures()
        {
            foreach (var batch in new DirectoryInfo(workspace).EnumerateDirectories())
            {
                // Another stage may have finished with this batch and be deleting it, picture by picture.
                try
                {
                    foreach (var picture in batch.EnumerateFiles("*.png"))
                    {
                        try { pictures[picture.FullName] = picture.Length; }
                        catch (FileNotFoundException) { }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task<SuperResolutionRunResult?> RunEngineAsync(
        SuperResolutionRunRequest request, SuperResolutionRunHooks hooks, List<OwnedProcess> processes,
        string input, string output, int writtenBefore, bool reportDevice, ProgressClock clock, CancellationToken token)
    {
        var engine = Start(processes, request.EnginePath, request.EngineArguments(input, output), hooks, readStdout: false, writeStdin: false);
        var produced = 0;
        var deviceReported = !reportDevice || hooks.TryReportEngineOutput is null;
        while (!engine.HasExited)
        {
            await Task.WhenAny(engine.WaitAsync(token), Task.Delay(WatchdogInterval, token));
            token.ThrowIfCancellationRequested();
            if (!deviceReported)
            {
                deviceReported = hooks.TryReportEngineOutput!.Invoke(engine.Log);
            }
            var count = Directory.EnumerateFiles(output, "*.png").Count();
            if (count > produced)
            {
                produced = count;
                clock.Touch();
                // A batch of a slow model can run for over an hour, so the bar moves with each picture.
                if (request.ExpectedFrames is > 0 and var expected)
                {
                    await hooks.ReportProgress(Math.Min(1.0, (double)(writtenBefore + produced) / expected));
                }
            }
        }
        await engine.WaitAsync(token);
        processes.Remove(engine);
        await engine.DisposeAsync();
        if (!deviceReported)
        {
            hooks.TryReportEngineOutput!.Invoke(engine.Log);
        }
        return engine.ExitCode == 0 ? null
            : new SuperResolutionRunResult(engine.ExitCode, $"The super-resolution engine exited with code {engine.ExitCode}.", engine.Log);
    }

    /// <summary>
    /// A copy has no pictures to count. It reads the whole source before writing, so it counts as
    /// progressing for its read allowance; after that, a growing candidate is its sign of progress.
    /// </summary>
    private static async Task WaitForCopyAsync(OwnedProcess process, SuperResolutionFinish finish, ProgressClock clock, CancellationToken token)
    {
        var started = Stopwatch.StartNew();
        var length = 0L;
        clock.Touch();
        while (!process.HasExited)
        {
            await Task.WhenAny(process.WaitAsync(token), Task.Delay(WatchdogInterval, token));
            token.ThrowIfCancellationRequested();
            var now = File.Exists(finish.CandidatePath) ? new FileInfo(finish.CandidatePath).Length : 0;
            if (now > length || started.Elapsed < finish.ReadAllowance)
            {
                length = Math.Max(length, now);
                clock.Touch();
            }
        }
        await process.WaitAsync(token);
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static OwnedProcess Start(List<OwnedProcess> processes, string path, IReadOnlyList<string> arguments,
        SuperResolutionRunHooks hooks, bool readStdout, bool writeStdin, bool isEncoder = false)
    {
        var track = isEncoder ? hooks.TrackEncoder ?? hooks.TrackProcess : hooks.TrackProcess;
        var process = OwnedProcess.Start(path, arguments, readStdout, writeStdin, track);
        processes.Add(process);
        return process;
    }

    private static async Task WatchAsync(ProgressClock clock, TimeSpan limit, Func<bool> isPaused, Action<string> stop, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(WatchdogInterval, token);
            if (isPaused())
            {
                // A paused queue or worker suspends progress on purpose; silence is not a stall.
                clock.Touch();
            }
            else if (clock.Idle > limit)
            {
                stop($"Super-resolution made no progress for {limit.TotalMinutes:0.#} minutes and was stopped.");
                return;
            }
        }
    }

    private static string Logs(List<OwnedProcess> processes) =>
        string.Join(Environment.NewLine, processes.Select(process => process.Log).Where(log => log.Length > 0));

    private static string Gib(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", CultureInfo.InvariantCulture);

    private static void DeleteQuietly(string directory, Action<string>? customDelete)
    {
        try
        {
            if (customDelete is not null)
            {
                customDelete(directory);
            }
            else if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Startup recovery clears the super-resolution scratch root before any new attempt.
        }
    }

    /// <summary>Monotonic time since anything last advanced.</summary>
    private sealed class ProgressClock
    {
        private long _last = Stopwatch.GetTimestamp();
        public void Touch() => Interlocked.Exchange(ref _last, Stopwatch.GetTimestamp());
        public TimeSpan Idle => Stopwatch.GetElapsedTime(Interlocked.Read(ref _last));
    }
}

/// <summary>
/// A child process this attempt owns: argument array, captured and bounded stderr, and disposal
/// that kills the whole tree and waits for it to exit, so scratch is never removed under it.
/// </summary>
internal sealed class OwnedProcess : IAsyncDisposable
{
    private const int MaximumLogCharacters = 32 * 1024;
    private readonly Process _process;
    private readonly IDisposable? _registration;
    private readonly StringBuilder _log = new();
    private readonly Task _stderr;
    private readonly ToolRun _trace;

    private OwnedProcess(Process process, IDisposable? registration, ToolRun trace)
    {
        _process = process;
        _trace = trace;
        _registration = registration;
        _stderr = Task.Run(async () =>
        {
            var buffer = new char[4096];
            int read;
            while ((read = await process.StandardError.ReadAsync(buffer)) > 0)
            {
                lock (_log)
                {
                    _log.Append(buffer, 0, read);
                    if (_log.Length > MaximumLogCharacters)
                    {
                        _log.Remove(0, _log.Length - MaximumLogCharacters);
                    }
                }
            }
        });
    }

    public Stream? Stdout { get; private init; }
    public Stream? Stdin { get; private init; }
    private int? _exitCode;
    public bool HasExited => _exitCode is not null || _process.HasExited;
    /// <summary>The exit code, still readable after disposal.</summary>
    public int ExitCode => _exitCode ?? _process.ExitCode;
    public string Log { get { lock (_log) return _log.ToString(); } }

    public static OwnedProcess Start(string path, IReadOnlyList<string> arguments, bool readStdout, bool writeStdin,
        Func<int, IDisposable?> track)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(path)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = readStdout,
                RedirectStandardInput = writeStdin,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        var trace = ToolTrace.Start(process.StartInfo);
        process.Start();
        IDisposable? registration;
        try
        {
            registration = track(process.Id);
        }
        catch
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            process.Dispose();
            trace.Dispose();
            throw;
        }
        return new OwnedProcess(process, registration, trace)
        {
            Stdout = readStdout ? process.StandardOutput.BaseStream : null,
            Stdin = writeStdin ? process.StandardInput.BaseStream : null,
        };
    }

    public async Task WaitAsync(CancellationToken token)
    {
        await _process.WaitForExitAsync(token);
        // Drain captured stderr before callers inspect Log on exit; WaitForExitAsync returns
        // before the background reader task finishes appending the final pipe buffer.
        try { await _stderr.WaitAsync(token); } catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private bool _disposed;

    public async ValueTask DisposeAsync()
    {
        // A finished process may be disposed early, before the pipeline's final sweep.
        if (_disposed) return;
        _disposed = true;
        var stopped = false;
        // A stop that failed is asked for again: scratch must never be removed under a live process.
        while (!_process.HasExited)
        {
            stopped = true;
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                // It ended meanwhile, or Windows refused because it is already ending.
            }
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await _process.WaitForExitAsync(grace.Token); }
            catch (OperationCanceledException) { }
        }
        await _process.WaitForExitAsync(CancellationToken.None);
        _exitCode = _process.ExitCode;
        try { await _stderr; } catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        if (!stopped) _trace.Completed(_exitCode.Value, Log);
        _trace.Dispose();
        _registration?.Dispose();
        _process.Dispose();
    }
}
