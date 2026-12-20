using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Optimisarr.Core.Logging;

namespace Optimisarr.Api.Logging;

/// <param name="Folder">Where new logs are being written.</param>
/// <param name="UsingFallback">The chosen folder cannot be used, so the default one is.</param>
/// <param name="Unavailable">Neither folder can be used; steps go to the container log only.</param>
public sealed record LogStorageStatus(string Folder, bool UsingFallback, bool Unavailable, long UsedBytes);

/// <summary>
/// Writes every job's log, and the server's own. Callers hand over a line and carry on: a bounded
/// queue and one background writer do the file work, so a slow, full or missing disk can cost log
/// lines but never hold up, fail or change a job.
/// </summary>
public sealed class JobLogStore(LoggingSettings settings, LogPaths paths, LogSecrets secrets, TimeProvider clock, ILogger<JobLogStore> logger)
    : IAsyncDisposable
{
    /// <summary>An entry with this attempt belongs to whichever attempt the job is on.</summary>
    public const int CurrentAttempt = -1;

    internal const int QueueCapacity = 4096;
    internal const int MaximumTextLength = 32 * 1024;
    private const int DetailRefusedAbove = QueueCapacity * 3 / 4;
    private const int MaximumServerFiles = 5;
    private const int MaximumWorkerFiles = 3;

    /// <summary>One job's share of the disk. Commands and output stop first, leaving the rest for steps and problems.</summary>
    internal long MaximumJobBytes { get; init; } = 10L * 1024 * 1024;
    internal long ReservedForSteps { get; init; } = 1L * 1024 * 1024;
    internal long MaximumServerFileBytes { get; init; } = 10L * 1024 * 1024;
    internal long MaximumWorkerFileBytes { get; init; } = 5L * 1024 * 1024;

    private abstract record Item;
    private sealed record Line(int JobId, JobLogEntry Entry) : Item;
    private sealed record ServerLine(JobLogEntry Entry) : Item;
    private sealed record Identify(int JobId, DateTimeOffset EnqueuedAt, bool IsNew) : Item;
    private sealed record Remove(int JobId) : Item;
    private sealed record RemoveWorker(int WorkerId) : Item;
    private sealed record Flush(TaskCompletionSource Done) : Item;
    private sealed record WorkerLines(int JobId, DateTimeOffset EnqueuedAt, IReadOnlyList<JobLogEntry> Entries, TaskCompletionSource<bool> Stored) : Item;
    private sealed record WorkerDeviceLines(int WorkerId, IReadOnlyList<JobLogEntry> Entries, TaskCompletionSource<bool> Stored) : Item;

    private sealed class WorkerState
    {
        public string? FilePath;
        public bool Loaded;
        /// <summary>The newest line kept from each sidecar run/session, so retried batches are written once.</summary>
        public readonly Dictionary<string, long> Received = [];
    }

    private sealed class JobState
    {
        public int Attempt;
        public bool Loaded;
        public bool DetailStopped;
        public bool Full;
        public DateTimeOffset? EnqueuedAt;
        /// <summary>The last step written, so a check that repeats every few seconds is recorded once.</summary>
        public string? LastStep;
        /// <summary>The folder this job's file is in. A running job finishes where it began.</summary>
        public string? Folder;
        /// <summary>The newest line kept from each worker claim, so a batch sent twice is written once.</summary>
        public readonly Dictionary<string, long> Received = [];
    }

    private readonly Channel<Item> _queue = Channel.CreateBounded<Item>(new BoundedChannelOptions(QueueCapacity) { SingleReader = true });
    private readonly ConcurrentDictionary<int, int> _dropped = new();
    // Remembered outside _jobs so a fallback or folder recheck never forgets which job owns a file,
    // and a full queue can never make a new job append to an older job's log after a DB restore.
    private readonly ConcurrentDictionary<int, DateTimeOffset> _knownEnqueuedAt = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _pendingResets = new();
    private readonly Dictionary<int, JobState> _jobs = [];
    private readonly Dictionary<int, WorkerState> _workers = [];
    // Held for every change to a log file, so the writer, the tidy-up and a move never overlap.
    private readonly SemaphoreSlim _files = new(1, 1);
    private readonly Lock _startLock = new();
    private Task? _writer;
    private volatile bool _usingFallback;
    private volatile bool _unavailable;
    private string? _serverFile;
    private volatile IReadOnlyList<string> _otherFolders = [];

    /// <summary>Folders used before the current one that may still hold logs.</summary>
    public IReadOnlyList<string> OtherFolders { get => _otherFolders; set => _otherFolders = value; }

    private string Configured => settings.Current.Folder.Value;
    private string Folder => _usingFallback ? paths.DefaultFolder : Configured;

    /// <summary>
    /// Until disposed, commands run and messages logged by this asynchronous work go to the job's log.
    /// </summary>
    public IDisposable EnterJob(int jobId) => JobLogScope.Enter(this, settings, jobId);

    /// <summary>Starts writing. Lines offered earlier wait in the queue until the known secrets are loaded.</summary>
    public void Start()
    {
        lock (_startLock)
        {
            if (_writer is not null) return;
            _usingFallback = !LogFiles.CanWrite(Configured);
            _unavailable = _usingFallback && !LogFiles.CanWrite(paths.DefaultFolder);
            if (_usingFallback) WarnAboutFolder();
            _writer = Task.Run(WriteQueueAsync);
        }
    }

    public void Append(int jobId, JobLogEntry entry)
    {
        if (entry.IsDetail && _queue.Reader.Count > DetailRefusedAbove || !_queue.Writer.TryWrite(new Line(jobId, Bounded(entry))))
            _dropped.AddOrUpdate(jobId, 1, (_, count) => count + 1);
    }

    /// <summary>
    /// Writes lines a worker sent, leaving out any it has sent before. True only once they are in the
    /// file: the worker deletes its own copy on the strength of that.
    /// </summary>
    public async Task<bool> AppendFromWorkerAsync(int jobId, DateTimeOffset enqueuedAt, IReadOnlyList<JobLogEntry> entries, TimeSpan timeout)
    {
        RememberEnqueuedAt(jobId, enqueuedAt);
        var item = new WorkerLines(jobId, enqueuedAt, entries.Select(Bounded).ToList(), new(TaskCreationOptions.RunContinuationsAsynchronously));
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await _queue.Writer.WriteAsync(item, deadline.Token);
            return await item.Stored.Task.WaitAsync(deadline.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException) { return false; }
    }

    /// <summary>
    /// Writes operational log lines a worker sent, leaving out any sequence already stored for that
    /// worker session. True only once persisted on disk so the worker can discard its local spool.
    /// </summary>
    public async Task<bool> AppendWorkerDeviceLogsAsync(int workerId, IReadOnlyList<JobLogEntry> entries, TimeSpan timeout)
    {
        var item = new WorkerDeviceLines(workerId, entries.Select(Bounded).ToList(), new(TaskCreationOptions.RunContinuationsAsynchronously));
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await _queue.Writer.WriteAsync(item, deadline.Token);
            return await item.Stored.Task.WaitAsync(deadline.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException) { return false; }
    }

    /// <summary>A server line lost to a full queue is still in the container log.</summary>
    public void AppendServer(JobLogEntry entry) => _queue.Writer.TryWrite(new ServerLine(Bounded(entry)));

    /// <summary>
    /// Ties the job's file to this job. A new job never continues an existing file: after a restored
    /// backup, that file describes another job that once had the same number.
    /// </summary>
    public void Begin(int jobId, DateTimeOffset enqueuedAt, bool isNew)
    {
        RememberEnqueuedAt(jobId, enqueuedAt);
        if (isNew) _pendingResets[jobId] = enqueuedAt;
        _queue.Writer.TryWrite(new Identify(jobId, enqueuedAt, isNew));
    }

    /// <summary>Removes a deleted job's log, after anything already queued for it. The hourly tidy-up catches any it misses.</summary>
    public void Forget(int jobId) => _queue.Writer.TryWrite(new Remove(jobId));

    /// <summary>Removes a forgotten worker's operational logs, after anything already queued for it.</summary>
    public void ForgetWorker(int workerId) => _queue.Writer.TryWrite(new RemoveWorker(workerId));

    /// <summary>Waits until everything offered so far has been written, for at most <paramref name="timeout"/>.</summary>
    public async Task<bool> FlushAsync(TimeSpan timeout)
    {
        var flush = new Flush(new(TaskCreationOptions.RunContinuationsAsynchronously));
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await _queue.Writer.WriteAsync(flush, deadline.Token);
            await flush.Done.Task.WaitAsync(deadline.Token);
            return true;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException) { return false; }
    }

    public bool UsingFallback => _usingFallback;

    public bool Unavailable => _unavailable;

    public LogStorageStatus Status() => new(Folder, _usingFallback, _unavailable,
        LogFiles.JobLogs(Folder).Sum(file => file.SizeBytes)
        + LogFiles.ServerLogs(Folder).Sum(Length)
        + LogFiles.AllWorkerLogs(Folder).Sum(item => Length(item.File)));

    /// <summary>The job's file, wherever it is while a folder change is being carried out. Null when there is none.</summary>
    public string? FindJobFile(int jobId, DateTimeOffset enqueuedAt)
    {
        foreach (var folder in AllFolders())
        {
            var path = LogFiles.JobFile(folder, jobId);
            if (ReadHeader(path) is { } header && Matches(header, jobId, enqueuedAt)) return path;
        }
        return null;
    }

    private IEnumerable<string> AllFolders() =>
        _otherFolders.Prepend(paths.DefaultFolder).Prepend(Configured).Prepend(Folder).Distinct(StringComparer.Ordinal);

    public IReadOnlyList<string> ServerFiles() => LogFiles.ServerLogs(Folder).Select(file => file.FullName).ToList();

    public IReadOnlyList<string> WorkerFiles(int workerId) => LogFiles.WorkerLogs(Folder, workerId).Select(file => file.FullName).ToList();

    public async Task DeleteAsync(IReadOnlyCollection<int> jobIds, CancellationToken cancellationToken)
    {
        if (jobIds.Count == 0) return;
        await _files.WaitAsync(cancellationToken);
        try
        {
            foreach (var jobId in jobIds) RemoveFiles(jobId);
        }
        finally { _files.Release(); }
    }

    /// <summary>
    /// Tries the chosen folder again after a failure, or a newly chosen one for the first time.
    /// </summary>
    public async Task RecheckFolderAsync(CancellationToken cancellationToken)
    {
        await _files.WaitAsync(cancellationToken);
        try
        {
            var wasUsingFallback = _usingFallback;
            _usingFallback = !LogFiles.CanWrite(Configured);
            _unavailable = _usingFallback && !LogFiles.CanWrite(paths.DefaultFolder);
            _serverFile = null;
            _workers.Clear();
            ResetJobStates(forceFolder: _usingFallback ? paths.DefaultFolder : null);
            if (_usingFallback && !wasUsingFallback) WarnAboutFolder();
        }
        finally { _files.Release(); }
    }

    /// <summary>
    /// Moves logs left in other folders into the current one. Running jobs finish where they began.
    /// Returns the folders that still hold logs.
    /// </summary>
    public async Task<IReadOnlyList<string>> MoveFromAsync(IEnumerable<string> folders, IReadOnlySet<int> activeJobIds, CancellationToken cancellationToken)
    {
        var remaining = new List<string>();
        foreach (var folder in folders.Where(folder => !string.Equals(folder, Folder, StringComparison.Ordinal)).Distinct())
        {
            foreach (var log in LogFiles.JobLogs(folder).Where(log => !activeJobIds.Contains(log.JobId)))
            {
                await _files.WaitAsync(cancellationToken);
                try { if (!_unavailable) MoveJobFile(folder, Folder, log.JobId); }
                catch (Exception ex) when (LogFiles.IsFileError(ex)) { logger.LogWarning("Could not move a job log to the new log folder: {Reason}", ex.Message); }
                finally { _files.Release(); }
            }
            foreach (var log in LogFiles.ServerLogs(folder))
            {
                await _files.WaitAsync(cancellationToken);
                try { if (!_unavailable) MoveFile(log.FullName, Path.Combine(LogFiles.ServerDirectory(Folder), log.Name)); }
                catch (Exception ex) when (LogFiles.IsFileError(ex)) { logger.LogWarning("Could not move a server log to the new log folder: {Reason}", ex.Message); }
                finally { _files.Release(); }
            }
            foreach (var (_, log) in LogFiles.AllWorkerLogs(folder))
            {
                await _files.WaitAsync(cancellationToken);
                try { if (!_unavailable) MoveFile(log.FullName, Path.Combine(LogFiles.WorkerDirectory(Folder), log.Name)); }
                catch (Exception ex) when (LogFiles.IsFileError(ex)) { logger.LogWarning("Could not move a worker log to the new log folder: {Reason}", ex.Message); }
                finally { _files.Release(); }
            }
            if (LogFiles.JobLogs(folder).Count > 0 || LogFiles.ServerLogs(folder).Count > 0 || LogFiles.AllWorkerLogs(folder).Count > 0) remaining.Add(folder);
        }
        return remaining;
    }

    /// <summary>Keeps at most five server files, and none older than the age limit.</summary>
    public async Task TrimServerLogsAsync(DateTimeOffset? olderThan, CancellationToken cancellationToken)
    {
        await _files.WaitAsync(cancellationToken);
        try
        {
            var files = LogFiles.ServerLogs(Folder);
            foreach (var file in files.Where((file, index) => index < files.Count - MaximumServerFiles
                || index < files.Count - 1 && olderThan is { } limit && file.LastWriteTimeUtc < limit.UtcDateTime))
                LogFiles.TryDelete(file.FullName);
        }
        finally { _files.Release(); }
    }

    /// <summary>Keeps at most three operational log files per known worker, removes logs for forgotten workers, and trims older files past the age limit.</summary>
    public async Task TrimWorkerLogsAsync(DateTimeOffset? olderThan, IReadOnlySet<int>? existingWorkerIds, CancellationToken cancellationToken)
    {
        await _files.WaitAsync(cancellationToken);
        try
        {
            foreach (var group in LogFiles.AllWorkerLogs(Folder).GroupBy(item => item.WorkerId))
            {
                var files = group.Select(item => item.File).OrderBy(file => file.Name, StringComparer.Ordinal).ToList();
                if (existingWorkerIds is not null && !existingWorkerIds.Contains(group.Key))
                {
                    foreach (var file in files) LogFiles.TryDelete(file.FullName);
                    _workers.Remove(group.Key);
                    continue;
                }
                foreach (var file in files.Where((file, index) => index < files.Count - MaximumWorkerFiles
                    || index < files.Count - 1 && olderThan is { } limit && file.LastWriteTimeUtc < limit.UtcDateTime))
                    LogFiles.TryDelete(file.FullName);
            }
        }
        finally { _files.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        Task? writer;
        lock (_startLock) writer = _writer;
        if (writer is null) return;
        try { await writer.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
    }

    private async Task WriteQueueAsync()
    {
        try
        {
            while (await _queue.Reader.WaitToReadAsync())
            {
                var flushed = new List<TaskCompletionSource>();
                var received = new List<(TaskCompletionSource<bool> Stored, bool Ok)>();
                await _files.WaitAsync();
                try
                {
                    using var output = new OpenLog();
                    for (var count = 0; count < 512 && _queue.Reader.TryRead(out var item); count++)
                    {
                        // One bad line, or a disk that fails in a new way, must not end the writer.
                        try
                        {
                            if (item is Flush flush) flushed.Add(flush.Done);
                            else Write(item, output);
                            if (item is WorkerLines batch) received.Add((batch.Stored, !_unavailable));
                            else if (item is WorkerDeviceLines deviceBatch) received.Add((deviceBatch.Stored, !_unavailable));
                        }
                        catch (Exception ex)
                        {
                            output.Close();
                            if (item is WorkerLines batch) received.Add((batch.Stored, false));
                            else if (item is WorkerDeviceLines deviceBatch) received.Add((deviceBatch.Stored, false));
                            logger.LogWarning("A log line could not be written: {Reason}", ex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Writing a batch of log lines failed: {Reason}", ex.Message);
                }
                finally { _files.Release(); }
                foreach (var done in flushed) done.TrySetResult();
                foreach (var (stored, ok) in received) stored.TrySetResult(ok);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The background log writer stopped unexpectedly");
        }
    }

    private void Write(Item item, OpenLog output)
    {
        if (item is Remove removed)
        {
            output.Close();
            RemoveFiles(removed.JobId);
            return;
        }
        if (item is RemoveWorker removedWorker)
        {
            output.Close();
            RemoveWorkerFiles(removedWorker.WorkerId);
            return;
        }
        if (item is Identify identify)
        {
            var state = State(identify.JobId);
            state.EnqueuedAt = identify.EnqueuedAt;
            if (identify.IsNew)
            {
                _pendingResets.TryRemove(identify.JobId, out _);
                output.Close();
                RemoveFiles(identify.JobId, keepKnownIdentity: true);
                _jobs[identify.JobId] = new JobState { EnqueuedAt = identify.EnqueuedAt, Loaded = true, Folder = Folder };
            }
            return;
        }

        if (_unavailable)
        {
            ToContainerLog(item);
            return;
        }
        try { WriteToFolder(item, output); }
        catch (Exception ex) when (LogFiles.IsFileError(ex))
        {
            output.Close();
            if (JobOf(item) is { } jobId && State(jobId) is { Folder: { } started } state && started != Folder)
            {
                // The folder this job began in has gone. The rest of its log goes to the current one.
                _jobs[jobId] = new JobState { Attempt = state.Attempt, EnqueuedAt = state.EnqueuedAt ?? KnownEnqueuedAt(jobId), Folder = Folder };
                try { WriteToFolder(item, output); return; }
                catch (Exception movedEx) when (LogFiles.IsFileError(movedEx)) { output.Close(); ex = movedEx; }
            }
            // One line can be the problem; a disk-full error or a folder that fails a fresh write test
            // means this folder cannot be trusted right now.
            if (!IsDiskFull(ex) && LogFiles.CanWrite(Folder)) throw;
            _serverFile = null;
            _workers.Clear();
            if (!_usingFallback && Configured != paths.DefaultFolder && LogFiles.CanWrite(paths.DefaultFolder))
            {
                _usingFallback = true;
                // Keep each job's attempt and identity, and steer writes to the fallback folder even
                // when the job's earlier file is still readable on the full configured disk.
                ResetJobStates(forceFolder: paths.DefaultFolder);
                WarnAboutFolder();
                try
                {
                    WriteToFolder(item, output);
                    return;
                }
                catch (Exception fallbackEx) when (LogFiles.IsFileError(fallbackEx))
                {
                    output.Close();
                }
            }
            _usingFallback = true;
            _unavailable = true;
            ResetJobStates(forceFolder: null);
            WarnAboutFolder();
            ToContainerLog(item);
        }
    }

    private void RemoveFiles(int jobId, bool keepKnownIdentity = false)
    {
        foreach (var folder in AllFolders()) LogFiles.TryDelete(LogFiles.JobFile(folder, jobId));
        _jobs.Remove(jobId);
        _dropped.TryRemove(jobId, out _);
        if (!keepKnownIdentity)
        {
            _knownEnqueuedAt.TryRemove(jobId, out _);
            _pendingResets.TryRemove(jobId, out _);
        }
    }

    private void RemoveWorkerFiles(int workerId)
    {
        foreach (var folder in AllFolders())
            foreach (var file in LogFiles.WorkerLogs(folder, workerId))
                LogFiles.TryDelete(file.FullName);
        _workers.Remove(workerId);
    }

    private void WriteToFolder(Item item, OpenLog output)
    {
        if (item is ServerLine server) WriteServerLine(server.Entry, output);
        else if (item is Line line) WriteJobLine(line.JobId, line.Entry, output);
        else if (item is WorkerLines batch)
        {
            State(batch.JobId).EnqueuedAt ??= batch.EnqueuedAt;
            foreach (var entry in batch.Entries) WriteJobLine(batch.JobId, entry, output);
        }
        else if (item is WorkerDeviceLines deviceBatch)
        {
            foreach (var entry in deviceBatch.Entries) WriteWorkerDeviceLine(deviceBatch.WorkerId, entry, output);
        }
    }

    private static int? JobOf(Item item) => item switch { Line line => line.JobId, WorkerLines batch => batch.JobId, _ => null };

    private void WriteJobLine(int jobId, JobLogEntry entry, OpenLog output)
    {
        if (_pendingResets.TryRemove(jobId, out var resetAt))
        {
            output.Close();
            RemoveFiles(jobId, keepKnownIdentity: true);
            _jobs[jobId] = new JobState { EnqueuedAt = resetAt, Loaded = true, Folder = Folder };
        }
        var state = State(jobId);
        state.Folder ??= _usingFallback
            ? Folder
            : AllFolders().FirstOrDefault(folder => Continues(LogFiles.JobFile(folder, jobId), jobId, state.EnqueuedAt)) ?? Folder;
        var path = LogFiles.JobFile(state.Folder, jobId);
        if (!state.Loaded) Load(jobId, path, state, output);

        var attempt = entry.Attempt == CurrentAttempt ? state.Attempt : entry.Attempt;
        entry = Clean(entry) with { Attempt = attempt };
        if (entry is { Lease: { } lease, Sequence: { } sequence })
        {
            // A worker may still be catching up on an attempt the job has moved on from, so its
            // lines say nothing about which attempt is current.
            if (sequence <= state.Received.GetValueOrDefault(lease)) return;
            WriteWithinLimits(jobId, attempt, entry, state, path, output);
            // Counted even when there was no room for it, or the worker would offer it forever.
            state.Received[lease] = sequence;
            return;
        }
        if (!entry.IsDetail)
        {
            if (entry.Text == state.LastStep && attempt == state.Attempt) return;
            state.LastStep = entry.Text;
        }
        state.Attempt = attempt;
        WriteWithinLimits(jobId, attempt, entry, state, path, output);
    }

    private void WriteWithinLimits(int jobId, int attempt, JobLogEntry entry, JobState state, string path, OpenLog output)
    {
        var stream = output.Open(path);
        if (stream.Length == 0) Put(stream, JobLogFormat.Header(jobId, state.EnqueuedAt));
        if (_dropped.TryRemove(jobId, out var dropped))
            Put(stream, JobLogFormat.Serialize(Notice(attempt, "log.dropped", $"{dropped} log lines were left out because the log could not keep up.")));

        var line = JobLogFormat.Serialize(entry);
        var after = stream.Length + Encoding.UTF8.GetByteCount(line) + 1;
        if (entry.IsDetail && (state.DetailStopped || after > MaximumJobBytes - ReservedForSteps))
        {
            if (state.DetailStopped) return;
            state.DetailStopped = true;
            Put(stream, JobLogFormat.Serialize(Notice(attempt, "log.detailStopped",
                "This log is nearly full. Commands and tool output are left out from here; steps and problems continue.")));
            return;
        }
        if (after > MaximumJobBytes)
        {
            if (state.Full) return;
            state.Full = true;
            Put(stream, JobLogFormat.Serialize(Notice(attempt, "log.full", "This log is full. Nothing more is recorded for this job.")));
            return;
        }
        Put(stream, line);
    }

    /// <summary>Picks up where an existing file left off: which attempt it was on, and whether its last line was cut short.</summary>
    private void Load(int jobId, string path, JobState state, OpenLog output)
    {
        state.Loaded = true;
        if (!File.Exists(path)) return;
        output.Close();
        if (!Continues(path, jobId, state.EnqueuedAt))
        {
            LogFiles.TryDelete(path);
            return;
        }
        if (state.EnqueuedAt is null && ReadHeader(path) is { EnqueuedAtMilliseconds: { } enqueuedMs })
        {
            var enqueuedAt = DateTimeOffset.FromUnixTimeMilliseconds(enqueuedMs);
            state.EnqueuedAt = enqueuedAt;
            RememberEnqueuedAt(jobId, enqueuedAt);
        }

        foreach (var line in File.ReadLines(path))
        {
            if (!JobLogFormat.TryParse(line, out var entry)) continue;
            if (entry is { Lease: { } lease, Sequence: { } sequence })
            {
                state.Received[lease] = Math.Max(sequence, state.Received.GetValueOrDefault(lease));
                continue;
            }
            state.Attempt = Math.Max(state.Attempt, entry!.Attempt);
            state.DetailStopped |= entry.Code == "log.detailStopped";
            state.Full |= entry.Code == "log.full";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
        }
    }

    private void WriteWorkerDeviceLine(int workerId, JobLogEntry entry, OpenLog output)
    {
        if (!_workers.TryGetValue(workerId, out var state))
            _workers[workerId] = state = new WorkerState();
        if (!state.Loaded)
        {
            state.Loaded = true;
            var existing = LogFiles.WorkerLogs(Folder, workerId);
            if (existing.LastOrDefault() is { } latest)
            {
                state.FilePath = latest.FullName;
                try
                {
                    foreach (var line in File.ReadLines(latest.FullName))
                    {
                        if (JobLogFormat.TryParse(line, out var parsed) && parsed is { Lease: { } session, Sequence: { } seq })
                            state.Received[session] = Math.Max(seq, state.Received.GetValueOrDefault(session));
                    }
                }
                catch (Exception ex) when (LogFiles.IsFileError(ex)) { }
            }
        }
        if (entry is { Lease: { } sessionId, Sequence: { } sequence }
            && sequence <= state.Received.GetValueOrDefault(sessionId))
            return;
        state.FilePath ??= LogFiles.WorkerFile(Folder, workerId, clock.GetUtcNow());
        var stream = output.Open(state.FilePath);
        if (stream.Length >= MaximumWorkerFileBytes)
        {
            state.FilePath = LogFiles.WorkerFile(Folder, workerId, clock.GetUtcNow());
            stream = output.Open(state.FilePath);
            var files = LogFiles.WorkerLogs(Folder, workerId);
            foreach (var old in files.Take(Math.Max(0, files.Count - MaximumWorkerFiles))) LogFiles.TryDelete(old.FullName);
        }
        Put(stream, JobLogFormat.Serialize(Clean(entry) with { Attempt = 0 }));
        if (entry is { Lease: { } savedSession, Sequence: { } savedSequence })
            state.Received[savedSession] = savedSequence;
    }

    private void WriteServerLine(JobLogEntry entry, OpenLog output)
    {
        _serverFile ??= LogFiles.ServerLogs(Folder).LastOrDefault()?.FullName ?? LogFiles.ServerFile(Folder, clock.GetUtcNow());
        var stream = output.Open(_serverFile);
        if (stream.Length >= MaximumServerFileBytes)
        {
            _serverFile = LogFiles.ServerFile(Folder, clock.GetUtcNow());
            stream = output.Open(_serverFile);
            var files = LogFiles.ServerLogs(Folder);
            foreach (var old in files.Take(Math.Max(0, files.Count - MaximumServerFiles))) LogFiles.TryDelete(old.FullName);
        }
        Put(stream, JobLogFormat.Serialize(Clean(entry) with { Attempt = 0 }));
    }

    private JobLogEntry Clean(JobLogEntry entry)
    {
        var filter = secrets.Filter;
        return entry with
        {
            Source = filter.Clean(entry.Source),
            Text = filter.Clean(entry.Text),
            Values = entry.Values?.ToDictionary(pair => pair.Key, pair => filter.Clean(pair.Value))
        };
    }

    private void ToContainerLog(Item item)
    {
        if (item is Line { Entry.IsDetail: false } line)
            logger.LogInformation("Job {JobId} log: {Text}", line.JobId, Clean(line.Entry).Text);
    }

    private void WarnAboutFolder()
    {
        if (_unavailable) logger.LogWarning("The log folder {Folder} and the default folder cannot be written to. Jobs continue; their steps are only in this log.", Configured);
        else logger.LogWarning("The log folder {Folder} cannot be written to. Using {Fallback} until it can.", Configured, paths.DefaultFolder);
    }

    private JobLogEntry Notice(int attempt, string code, string text) =>
        new(clock.GetUtcNow(), attempt, JobLogEntry.ServerSource, JobLogLevel.Info, JobLogKind.Step, code, text);

    private void RememberEnqueuedAt(int jobId, DateTimeOffset enqueuedAt)
    {
        if (_knownEnqueuedAt.Count > 10_000 && !_knownEnqueuedAt.ContainsKey(jobId)) _knownEnqueuedAt.Clear();
        _knownEnqueuedAt[jobId] = enqueuedAt;
    }

    private DateTimeOffset? KnownEnqueuedAt(int jobId) =>
        _knownEnqueuedAt.TryGetValue(jobId, out var enqueuedAt) ? enqueuedAt : null;

    private void ResetJobStates(string? forceFolder)
    {
        var preserved = _jobs.Select(pair => (pair.Key, pair.Value.Attempt, EnqueuedAt: pair.Value.EnqueuedAt ?? KnownEnqueuedAt(pair.Key))).ToList();
        _jobs.Clear();
        foreach (var (jobId, attempt, enqueuedAt) in preserved)
            _jobs[jobId] = new JobState { Attempt = attempt, EnqueuedAt = enqueuedAt, Folder = forceFolder };
    }

    private JobState State(int jobId)
    {
        if (_jobs.TryGetValue(jobId, out var state))
        {
            state.EnqueuedAt ??= KnownEnqueuedAt(jobId);
            return state;
        }
        // Finished jobs are read back from their file if they are ever written to again.
        if (_jobs.Count > 2000) _jobs.Clear();
        return _jobs[jobId] = new JobState { EnqueuedAt = KnownEnqueuedAt(jobId) };
    }

    internal static JobLogEntry Bounded(JobLogEntry entry) => entry.Text.Length <= MaximumTextLength ? entry
        : entry with { Text = TruncateKeepingEnds(entry.Text, MaximumTextLength) };

    /// <summary>
    /// Keeps both the start (command banner and stream list) and the end (where FFmpeg prints the
    /// failure reason) when a single tool output block exceeds the per-line limit.
    /// </summary>
    internal static string TruncateKeepingEnds(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        var head = maxLength / 3;
        var tail = maxLength - head;
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
        var tailStart = text.Length - tail;
        if (tailStart < text.Length && char.IsLowSurrogate(text[tailStart])) tailStart++;
        var omitted = Math.Max(0, tailStart - head);
        return $"{text[..head]}\n… {omitted} characters in the middle left out …\n{text[tailStart..]}";
    }

    private static void Put(FileStream stream, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        var before = stream.Length;
        try
        {
            // One write per line on an unbuffered stream, followed by Flush, so ENOSPC surfaces
            // here inside the per-item try rather than during Dispose.
            stream.Write(bytes);
            stream.Flush();
        }
        catch
        {
            try { stream.SetLength(before); } catch { }
            throw;
        }
    }

    private static bool IsDiskFull(Exception ex)
    {
        if (ex is not IOException) return false;
        const int Win32DiskFull = unchecked((int)0x80070070);
        const int Win32HandleDiskFull = unchecked((int)0x80070027);
        const int PosixNoSpace = 28;
        var code = ex.HResult;
        return code is Win32DiskFull or Win32HandleDiskFull or PosixNoSpace
            || (code & 0xFFFF) is 0x0070 or 0x0027 or PosixNoSpace
            || ex.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("not enough space", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Continues(string path, int jobId, DateTimeOffset? enqueuedAt) =>
        ReadHeader(path) is { } header && header.JobId == jobId && (enqueuedAt is not { } time || Matches(header, jobId, time));

    private static bool Matches(JobLogHeader header, int jobId, DateTimeOffset enqueuedAt) =>
        header.JobId == jobId && (header.EnqueuedAtMilliseconds is null || header.EnqueuedAtMilliseconds == enqueuedAt.ToUnixTimeMilliseconds());

    private static bool HeadersCompatibleForMerge(JobLogHeader first, JobLogHeader second, int jobId) =>
        first.JobId == jobId && second.JobId == jobId
        && (first.EnqueuedAtMilliseconds == second.EnqueuedAtMilliseconds
            || first.EnqueuedAtMilliseconds is null
            || second.EnqueuedAtMilliseconds is null);

    private static JobLogHeader? ReadHeader(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || LogFiles.IsLink(file) || LogFiles.IsLink(file.Directory!)) return null;
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadLine() is { } line && JobLogFormat.TryParseHeader(line, out var header) ? header : null;
        }
        catch (Exception ex) when (LogFiles.IsFileError(ex)) { return null; }
    }

    private void MoveJobFile(string from, string to, int jobId)
    {
        var source = LogFiles.JobFile(from, jobId);
        var target = LogFiles.JobFile(to, jobId);
        if (File.Exists(target))
        {
            // Both folders hold part of this log, because one was unavailable for a while.
            var old = ReadHeader(source);
            var current = ReadHeader(target);
            if (old is not null && current is null && IsEmptyOrHeaderless(target))
            {
                // The disk filled right after creating an empty or headerless target file; replace it
                // with the valid fallback copy rather than blocking recovery.
                LogFiles.TryDelete(target);
                MoveFile(source, target);
            }
            else if (old is not null && current is not null)
            {
                if (HeadersCompatibleForMerge(old, current, jobId))
                {
                    var chosenHeader = current.EnqueuedAtMilliseconds is not null ? current : old;
                    WriteMerged(source, target, chosenHeader);
                    LogFiles.TryDelete(source);
                }
                else if (old.EnqueuedAtMilliseconds is { } oldMs && current.EnqueuedAtMilliseconds is { } currentMs && currentMs > oldMs)
                {
                    // Target belongs to a newer job that reused the ID; the older folder's log is obsolete.
                    LogFiles.TryDelete(source);
                }
                // Otherwise leave source intact so nothing is silently discarded.
            }
        }
        else MoveFile(source, target);
        _jobs.Remove(jobId);
    }

    private static bool IsEmptyOrHeaderless(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || LogFiles.IsLink(file) || LogFiles.IsLink(file.Directory!)) return false;
            if (file.Length == 0) return true;
            foreach (var line in File.ReadLines(path))
            {
                if (JobLogFormat.TryParseHeader(line, out _) || JobLogFormat.TryParse(line, out _)) return false;
            }
            return true;
        }
        catch (Exception ex) when (LogFiles.IsFileError(ex)) { return false; }
    }

    private static void WriteMerged(string older, string newer, JobLogHeader header)
    {
        var seenWorkerLines = new HashSet<(string Lease, long Sequence)>();
        var entries = new List<JobLogEntry>();
        foreach (var line in File.ReadLines(older).Concat(File.ReadLines(newer)))
        {
            if (!JobLogFormat.TryParse(line, out var entry) || entry is null) continue;
            if (entry is { Lease: { } lease, Sequence: { } seq } && !seenWorkerLines.Add((lease, seq))) continue;
            entries.Add(entry);
        }
        var headerLine = JobLogFormat.Header(header.JobId,
            header.EnqueuedAtMilliseconds is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
        var part = newer + ".part";
        File.WriteAllLines(part, entries.OrderBy(entry => entry.Time).Select(JobLogFormat.Serialize).Prepend(headerLine));
        File.Move(part, newer, overwrite: true);
    }

    private static void MoveFile(string source, string target)
    {
        var part = target + ".part";
        File.Copy(source, part, overwrite: true);
        if (new FileInfo(part).Length != new FileInfo(source).Length || !SameBytes(source, part))
        {
            File.Delete(part);
            throw new IOException("The copy did not match the original log.");
        }
        File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(source));
        File.Move(part, target, overwrite: false);
        LogFiles.TryDelete(source);
    }

    private static bool SameBytes(string first, string second) =>
        File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));

    private static long Length(FileInfo file)
    {
        try { return file.Length; }
        catch (Exception ex) when (LogFiles.IsFileError(ex)) { return 0; }
    }

    /// <summary>Keeps the file being written open while a batch has more lines for it.</summary>
    private sealed class OpenLog : IDisposable
    {
        private string? _path;
        private FileStream? _stream;

        public FileStream Open(string path)
        {
            if (_path == path && _stream is not null) return _stream;
            Close();
            if (LogFiles.IsLink(new FileInfo(path)) || LogFiles.IsLink(new FileInfo(path).Directory!))
                throw new IOException("The log file is a link, so it is not written to.");
            // bufferSize: 1 disables managed buffering so disk-full errors are thrown on Write rather than Dispose.
            _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            _path = path;
            return _stream;
        }

        public void Close()
        {
            var stream = _stream;
            _stream = null;
            _path = null;
            if (stream is null) return;
            try { stream.Dispose(); }
            catch (Exception ex) when (LogFiles.IsFileError(ex)) { }
        }

        public void Dispose() => Close();
    }
}
