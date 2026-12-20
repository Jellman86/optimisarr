using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Optimisarr.Core.Logging;

namespace Optimisarr.Sidecar.Core.Session;

/// <param name="SessionId">Identifies the sidecar run these lines came from.</param>
/// <param name="Lines">Each one a finished JSON object ready to send.</param>
public sealed record DeviceLogBatch(string SessionId, IReadOnlyList<string> Lines, long EndsAt);

/// <summary>
/// On-device operational logs for a sidecar (startup, pairing, capability checks, storage and
/// runtime warnings), spooled on disk until the main container acknowledges them. Mirrors the
/// main container's server log so every machine can be diagnosed from one place.
///
/// Logging never holds up or fails a check-in or job: disk errors cost log lines only.
/// </summary>
/// <param name="directory">Null disables device log spooling.</param>
public sealed class DeviceLogSpool(string? directory = null, TimeProvider? clock = null)
{
    public const long MaximumBytes = 2L * 1024 * 1024;
    private const long CompactThresholdBytes = 64 * 1024;
    private const int MaximumTextLength = 16 * 1024;
    private const int LinesPerBatch = 200;
    private const int BytesPerBatch = 160 * 1024;

    private static readonly TimeSpan KeepPreviousRuns = TimeSpan.FromHours(24);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly string _currentSession = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, RunFile> _runs = [];
    private bool _loaded;
    private volatile bool _unsupported;
    private volatile string? _level;

    private sealed class RunFile(string sessionId, string path, bool current)
    {
        public readonly string SessionId = sessionId;
        public readonly string Path = path;
        public readonly bool Current = current;
        public long Sequence;
        public long Written;
        public long Sent;
        public bool Full;
    }

    /// <summary>False until a server has advertised a log level, or if the server does not support device logs.</summary>
    public bool Wanted => directory is not null && _level is not null && !_unsupported;

    public bool Verbose => string.Equals(_level, nameof(LogDetail.Verbose), StringComparison.OrdinalIgnoreCase);

    /// <param name="level">What the server's latest reply asked for, or null when it did not say.</param>
    public void ServerWants(string? level) => _level = level;

    /// <summary>Stops sending to an older server that does not expose <c>/api/workers/log</c>.</summary>
    public void MarkUnsupported()
    {
        lock (_gate) _unsupported = true;
    }

    public void Write(JobLogLevel level, string category, string code, string text, bool verboseOnly = false)
    {
        if (directory is null || string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            if (_unsupported) return;
            if (verboseOnly && !Verbose) return;
            Load();
            var run = CurrentRun();
            if (run.Full) return;

            var cleanText = text.Trim();
            if (cleanText.Length > MaximumTextLength)
                cleanText = JobLogSpool.TruncateKeepingEnds(cleanText, MaximumTextLength);
            var cleanCategory = string.IsNullOrWhiteSpace(category) ? "sidecar" : category.Trim();
            var cleanCode = string.IsNullOrWhiteSpace(code) ? "sidecar.note" : code.Trim();

            var bytesNeeded = Encoding.UTF8.GetByteCount(cleanText) + 128;
            if (run.Written + bytesNeeded > MaximumBytes)
            {
                run.Full = true;
                (level, cleanCode, cleanText) = (JobLogLevel.Warning, "sidecar.logFull",
                    "Local device log spool is full while waiting for the server. New lines pause until the backlog is delivered.");
            }

            var line = JsonSerializer.SerializeToUtf8Bytes(new
            {
                sequence = run.Sequence + 1,
                time = _clock.GetUtcNow(),
                level = level.ToString(),
                kind = nameof(JobLogKind.Step),
                code = cleanCode,
                text = cleanText,
                values = new Dictionary<string, string> { ["category"] = cleanCategory }
            }, Json);

            var before = run.Written;
            try
            {
                Directory.CreateDirectory(directory);
                if (IsLink(new DirectoryInfo(directory)) || IsLink(new FileInfo(run.Path))) return;
                var options = new FileStreamOptions
                {
                    Mode = FileMode.Append,
                    Access = FileAccess.Write,
                    Share = FileShare.Read,
                    BufferSize = 1
                };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var file = new FileStream(run.Path, options);
                before = file.Length;
                if (before < run.Sent) run.Sent = before;
                file.Write([.. line, (byte)'\n']);
                file.Flush();
                run.Sequence++;
                run.Written = before + line.Length + 1;
            }
            catch (Exception error) when (IsFileError(error))
            {
                TryTruncate(run.Path, before);
            }
        }
    }

    public DeviceLogBatch? Next()
    {
        if (!Wanted) return null;
        lock (_gate)
        {
            Load();
            foreach (var run in _runs.Values.OrderBy(r => r.Current).ToList())
            {
                if (run.Sent < run.Written)
                {
                    var result = Read(run);
                    if (result.ReadError) continue;
                    if (result.Batch is { Lines.Count: > 0 } batch) return batch;
                    if (result.Batch is { } empty) run.Sent = Math.Max(run.Sent, empty.EndsAt);
                }
                if (!run.Current) Remove(run);
            }
            return null;
        }
    }

    public void Sent(DeviceLogBatch batch)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(batch.SessionId, out var run)) return;
            run.Sent = Math.Max(run.Sent, batch.EndsAt);
            if (!run.Current && run.Sent >= run.Written)
            {
                Remove(run);
            }
            else if (run.Current && run.Sent >= run.Written && (run.Full || run.Written >= CompactThresholdBytes))
            {
                // Everything in the current run file is acknowledged: truncate it so disk stays small
                // while preserving the monotonic sequence counter for this session. Only reset offsets
                // if truncation actually succeeded so a transient lock never replays or miscounts bytes.
                if (TryTruncate(run.Path, 0))
                {
                    run.Written = 0;
                    run.Sent = 0;
                    run.Full = false;
                }
            }
        }
    }

    /// <summary>Forgets queued device logs when re-pairing with a server.</summary>
    public void Clear()
    {
        if (directory is null) return;
        lock (_gate)
        {
            Load();
            foreach (var run in _runs.Values.ToList()) Remove(run);
            _unsupported = false;
        }
    }

    private RunFile CurrentRun()
    {
        if (_runs.TryGetValue(_currentSession, out var existing)) return existing;
        var run = new RunFile(_currentSession, Path.Combine(directory!, $"device-{_currentSession}.jsonl"), current: true);
        _runs[_currentSession] = run;
        return run;
    }

    private void Load()
    {
        if (_loaded || directory is null) return;
        _loaded = true;
        try
        {
            var dirInfo = new DirectoryInfo(directory);
            if (!dirInfo.Exists || IsLink(dirInfo)) return;
            var cutoff = _clock.GetUtcNow().UtcDateTime - KeepPreviousRuns;
            foreach (var info in dirInfo.EnumerateFiles("device-*.jsonl").OrderBy(file => file.LastWriteTimeUtc))
            {
                if (IsLink(info)) continue;
                var name = Path.GetFileNameWithoutExtension(info.Name);
                if (!name.StartsWith("device-", StringComparison.Ordinal)) continue;
                var sessionId = name["device-".Length..];
                if (!Guid.TryParseExact(sessionId, "N", out var parsed)) continue;
                sessionId = parsed.ToString("N");
                if (sessionId == _currentSession) continue;
                if (info.LastWriteTimeUtc < cutoff || info.Length == 0 || info.Length > MaximumBytes * 2)
                {
                    TryDelete(info.FullName);
                    continue;
                }
                _runs[sessionId] = new RunFile(sessionId, info.FullName, current: false) { Written = info.Length };
            }
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private (DeviceLogBatch? Batch, bool ReadError) Read(RunFile run)
    {
        var lines = new List<string>();
        var bytes = 0;
        var position = run.Sent;
        try
        {
            if (IsLink(new FileInfo(run.Path))) return (new DeviceLogBatch(run.SessionId, [], run.Written), ReadError: false);
            using var file = new FileStream(run.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(run.Sent, SeekOrigin.Begin);
            var buffer = new List<byte>();
            int value;
            while ((value = file.ReadByte()) != -1)
            {
                if (value != '\n')
                {
                    if (buffer.Count < BytesPerBatch) buffer.Add((byte)value);
                    continue;
                }
                var lineBytes = buffer.Count;
                var line = Encoding.UTF8.GetString(buffer.ToArray());
                buffer.Clear();
                if (!ValidLine(line))
                {
                    position = file.Position;
                    continue;
                }
                if (lines.Count > 0 && (lines.Count >= LinesPerBatch || bytes + lineBytes > BytesPerBatch)) break;
                lines.Add(line);
                bytes += lineBytes;
                position = file.Position;
            }
        }
        catch (FileNotFoundException)
        {
            return (new DeviceLogBatch(run.SessionId, [], run.Written), ReadError: false);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return (null, ReadError: true);
        }
        return (new DeviceLogBatch(run.SessionId, lines, position), ReadError: false);
    }

    private void Remove(RunFile run)
    {
        _runs.Remove(run.SessionId);
        TryDelete(run.Path);
    }

    private static bool ValidLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    private static bool IsLink(FileSystemInfo item) =>
        item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0;

    private static void TryDelete(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && !IsLink(info) && (info.Directory is null || !IsLink(info.Directory))) info.Delete();
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private static bool TryTruncate(string path, long length)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || IsLink(info) || info.Directory is not null && IsLink(info.Directory)) return false;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            if (file.Length > length) file.SetLength(length);
            return true;
        }
        catch (Exception error) when (IsFileError(error)) { return false; }
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
