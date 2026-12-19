using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;

namespace Optimisarr.Sidecar.Core.Session;

/// <param name="Lines">Each one a finished JSON object, as it will be sent.</param>
public sealed record JobLogBatch(Guid LeaseId, IReadOnlyList<string> Lines, long EndsAt);

/// <summary>
/// This worker's part of its jobs' logs, kept on disk until the server confirms it has them. A lost
/// connection or a restart therefore delays lines rather than losing them. The server ignores a line
/// it already has, so after a restart a file is simply offered again from the start.
///
/// Logging never holds up or fails a job: anything that goes wrong here costs log lines only.
/// </summary>
/// <param name="directory">Null keeps no log at all.</param>
public sealed class JobLogSpool(string? directory = null, TimeProvider? clock = null)
{
    public const long MaximumBytes = 10L * 1024 * 1024;
    private const long ReservedForSteps = 1L * 1024 * 1024;
    private const int MaximumTextLength = 16 * 1024;
    private const int LinesPerBatch = 200;
    private const int BytesPerBatch = 160 * 1024;

    /// <summary>The server takes lines for a day after a job leaves this worker.</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Claim> _claims = [];
    private bool _loaded;
    private volatile string? _level;

    internal sealed class Claim(Guid leaseId, string path)
    {
        public readonly Guid LeaseId = leaseId;
        public readonly string Path = path;
        public long Sequence;
        public long Written;
        public long Sent;
        public bool Open;
        public bool DetailStopped;
        public bool Full;
        public bool Dropped;
    }

    /// <summary>False until a server has said which level it wants, so an older one is sent nothing.</summary>
    public bool Wanted => directory is not null && _level is not null;

    internal bool Verbose => string.Equals(_level, nameof(LogDetail.Verbose), StringComparison.OrdinalIgnoreCase);

    /// <param name="level">What the server's latest reply asked for, or null when it did not say.</param>
    public void ServerWants(string? level) => _level = level;

    /// <summary>Starts the log of a claim. Its lines can be written until the writer is disposed.</summary>
    public JobLogWriter Open(Guid leaseId, string? credential)
    {
        if (directory is null) return new JobLogWriter(this, null, credential);
        lock (_gate)
        {
            Load();
            var claim = new Claim(leaseId, Path.Combine(directory, $"{leaseId:N}.jsonl")) { Open = true };
            _claims[leaseId] = claim;
            return new JobLogWriter(this, claim, credential);
        }
    }

    internal void Write(Claim claim, JobLogLevel level, JobLogKind kind, string code, string text, IReadOnlyDictionary<string, string>? values)
    {
        lock (_gate)
        {
            if (!Wanted || !claim.Open || claim.Dropped || claim.Full) return;
            var isDetail = kind is JobLogKind.Command or JobLogKind.Output;
            if (isDetail && claim.DetailStopped) return;
            if (text.Length > MaximumTextLength)
                text = TruncateKeepingEnds(text, MaximumTextLength);
            var textBytes = Encoding.UTF8.GetByteCount(text);
            if (isDetail && claim.Written + textBytes > MaximumBytes - ReservedForSteps)
            {
                claim.DetailStopped = true;
                (level, kind, code, text, values) = (JobLogLevel.Info, JobLogKind.Step, "worker.detailStopped",
                    "This worker's part of the log is nearly full. Commands and tool output are left out from here.", null);
            }
            else if (claim.Written + textBytes > MaximumBytes)
            {
                claim.Full = true;
                (level, kind, code, text, values) = (JobLogLevel.Info, JobLogKind.Step, "worker.logFull",
                    "This worker's part of the log is full. Nothing more is recorded for it.", null);
            }

            var line = JsonSerializer.SerializeToUtf8Bytes(new
            {
                sequence = claim.Sequence + 1, time = _clock.GetUtcNow(), level = level.ToString(), kind = kind.ToString(), code, text, values
            }, Json);
            var before = claim.Written;
            try
            {
                Directory.CreateDirectory(directory!);
                var options = new FileStreamOptions
                {
                    Mode = FileMode.Append,
                    Access = FileAccess.Write,
                    Share = FileShare.Read,
                    BufferSize = 1
                };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var file = new FileStream(claim.Path, options);
                before = file.Length;
                file.Write([.. line, (byte)'\n']);
                file.Flush();
                claim.Sequence++;
                claim.Written = before + line.Length + 1;
            }
            catch (Exception error) when (IsFileError(error))
            {
                // Cut back any partial line written before the error (e.g. ENOSPC) so the next write
                // never joins onto a half-written JSON object.
                TryTruncate(claim.Path, before);
            }
        }
    }

    internal void Close(Claim claim)
    {
        lock (_gate)
        {
            claim.Open = false;
            if (claim.Sent >= claim.Written) Remove(claim);
        }
    }

    /// <summary>The next lines to send, oldest claim first, or null when the server has them all.</summary>
    /// <param name="leaseId">Only this claim's, when given.</param>
    public JobLogBatch? Next(Guid? leaseId = null)
    {
        if (!Wanted) return null;
        lock (_gate)
        {
            Load();
            foreach (var claim in _claims.Values.Where(claim => leaseId is null || claim.LeaseId == leaseId).ToList())
            {
                if (claim.Sent < claim.Written)
                {
                    var result = Read(claim);
                    if (result.ReadError) continue;
                    if (result.Batch is { Lines.Count: > 0 } batch) return batch;
                    // Advance past any skipped corrupt lines so we do not re-scan them.
                    if (result.Batch is { } empty) claim.Sent = Math.Max(claim.Sent, empty.EndsAt);
                }
                // Nothing left that can be read, such as a last line cut short by a power cut.
                if (!claim.Open) Remove(claim);
            }
            return null;
        }
    }

    public void Sent(JobLogBatch batch)
    {
        lock (_gate)
        {
            if (!_claims.TryGetValue(batch.LeaseId, out var claim)) return;
            claim.Sent = Math.Max(claim.Sent, batch.EndsAt);
            if (!claim.Open && claim.Sent >= claim.Written) Remove(claim);
        }
    }

    /// <summary>The server will never take this claim's lines, so there is no reason to keep them.</summary>
    public void Discard(Guid leaseId)
    {
        lock (_gate)
            if (_claims.TryGetValue(leaseId, out var claim)) Remove(claim);
    }

    /// <summary>Forgets everything waiting. Paired again, this worker may be talking to another server.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            Load();
            foreach (var claim in _claims.Values.ToList()) Remove(claim);
        }
    }

    private void Remove(Claim claim)
    {
        claim.Dropped = true;
        _claims.Remove(claim.LeaseId);
        try { File.Delete(claim.Path); }
        catch (Exception error) when (IsFileError(error)) { }
    }

    /// <summary>Picks up what an earlier run left behind.</summary>
    private void Load()
    {
        if (_loaded || directory is null) return;
        _loaded = true;
        try
        {
            // Kept by versions before 0.2.31, which had a separate diagnostic journal.
            if (Path.GetDirectoryName(directory) is { } parent) File.Delete(Path.Combine(parent, "diagnostic-events.json"));
            if (!Directory.Exists(directory)) return;
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.jsonl").OrderBy(file => file.LastWriteTimeUtc).ToList())
            {
                if (file.LinkTarget is not null || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var leaseId)) continue;
                var claim = new Claim(leaseId, file.FullName) { Written = file.Length };
                if (_clock.GetUtcNow() - file.LastWriteTimeUtc > Keep) Remove(claim);
                else _claims.TryAdd(leaseId, claim);
            }
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private readonly record struct ReadOutcome(JobLogBatch? Batch, bool ReadError);

    private static ReadOutcome Read(Claim claim)
    {
        try
        {
            using var file = new FileStream(claim.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(claim.Sent, SeekOrigin.Begin);
            var lines = new List<string>();
            var end = claim.Sent;
            var line = new List<byte>();
            // Buffered by the stream itself, so this is not one read per byte.
            for (int value; lines.Count < LinesPerBatch && (value = file.ReadByte()) >= 0;)
            {
                if (value != '\n') { line.Add((byte)value); continue; }
                if (lines.Count > 0 && end - claim.Sent + line.Count > BytesPerBatch) break;
                var raw = Encoding.UTF8.GetString([.. line]);
                end += line.Count + 1;
                line.Clear();
                if (IsValidJsonObject(raw)) lines.Add(raw);
            }
            return new ReadOutcome(new JobLogBatch(claim.LeaseId, lines, end), false);
        }
        catch (FileNotFoundException)
        {
            return new ReadOutcome(new JobLogBatch(claim.LeaseId, [], claim.Written), false);
        }
        catch (Exception error) when (IsFileError(error)) { return new ReadOutcome(null, true); }
    }

    private static bool IsValidJsonObject(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    private static void TryTruncate(string path, long length)
    {
        try
        {
            if (!File.Exists(path)) return;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            if (file.Length > length) file.SetLength(length);
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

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

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or NotSupportedException;
}

/// <summary>One claim's log. The work a job does reaches it without passing it along.</summary>
public sealed class JobLogWriter : IDisposable
{
    private static readonly AsyncLocal<JobLogWriter?> Current = new();

    private readonly JobLogSpool _spool;
    private readonly JobLogSpool.Claim? _claim;
    private readonly LogSecretFilter _secrets;
    private readonly JobLogWriter? _outer;
    private readonly IDisposable _trace;

    internal JobLogWriter(JobLogSpool spool, JobLogSpool.Claim? claim, string? credential)
    {
        (_spool, _claim, _secrets) = (spool, claim, new([credential]));
        (_outer, Current.Value) = (Current.Value, this);
        _trace = ToolTrace.Use(new ToolRunLog(() => _spool.Verbose, (kind, code, text, values) => Write(JobLogLevel.Info, kind, code, text, values)));
    }

    /// <summary>Adds a line to the log of the job this work is being done for, if there is one.</summary>
    public static void Say(string code, string text, JobLogLevel level = JobLogLevel.Info) =>
        Current.Value?.Write(level, JobLogKind.Step, "worker." + code, text, null);

    private void Write(JobLogLevel level, JobLogKind kind, string code, string text, IReadOnlyDictionary<string, string>? values)
    {
        if (_claim is not null && _spool.Wanted) _spool.Write(_claim, level, kind, code, _secrets.Clean(text), values);
    }

    public void Dispose()
    {
        _trace.Dispose();
        Current.Value = _outer;
        if (_claim is not null) _spool.Close(_claim);
    }
}
