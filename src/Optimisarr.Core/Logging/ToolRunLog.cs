using System.Diagnostics;
using System.Globalization;
using System.Text;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Tools;

namespace Optimisarr.Core.Logging;

/// <summary>
/// Writes a job's commands to its log. Verbose records each one as it happens. Normal stays quiet
/// unless a command fails, when its command line and output are what explain the failure.
/// </summary>
/// <param name="verbose">Read for every line, so a change of level applies to a command already running.</param>
public sealed class ToolRunLog(Func<bool> verbose, ToolRunLog.Writer write) : IToolTrace
{
    public delegate void Writer(JobLogKind kind, string code, string text, IReadOnlyDictionary<string, string> values);

    private static long _lastRun;

    public ToolRun Begin(string tool, IReadOnlyList<string> arguments) =>
        new Run(verbose, write, tool, arguments, Interlocked.Increment(ref _lastRun));

    private sealed class Run : ToolRun
    {
        private const int LinesPerEntry = 40;
        private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);

        private readonly Func<bool> _verbose;
        private readonly Writer _write;
        private readonly string _tool;
        private readonly IReadOnlyList<string> _arguments;
        private readonly IReadOnlyDictionary<string, string> _values;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly Lock _lock = new();
        /// <summary>Output seen while the level was Normal, kept in case the command fails.</summary>
        private FfmpegLogBuffer _held = new();
        private readonly List<string> _waiting = [];
        private TimeSpan _lastWrite;
        private bool _commandWritten;
        private bool _ended;

        public Run(Func<bool> verbose, Writer write, string tool, IReadOnlyList<string> arguments, long number)
        {
            (_verbose, _write, _tool, _arguments) = (verbose, write, tool, arguments);
            _values = new Dictionary<string, string> { ["tool"] = tool, ["run"] = number.ToString(CultureInfo.InvariantCulture) };
            if (_verbose()) WriteCommand();
        }

        public override void Line(string line)
        {
            lock (_lock)
            {
                if (!_verbose())
                {
                    WriteWaiting();
                    _held.Append(line);
                    return;
                }
                WriteHeld();
                _waiting.Add(line);
                if (_waiting.Count >= LinesPerEntry || _elapsed.Elapsed - _lastWrite > LongestWait) WriteWaiting();
            }
        }

        public override void Completed(int exitCode, string? output = null, string? result = null)
        {
            lock (_lock)
            {
                if (_ended) return;
                _ended = true;
                var verbose = _verbose();
                if (!verbose && exitCode == 0 && !_commandWritten) return;
                WriteCommand();
                WriteHeld();
                WriteWaiting();
                if (Trimmed(output) is { } said) Write(JobLogKind.Output, "tool.output", said);
                if (verbose && Trimmed(result) is { } reported) Write(JobLogKind.Output, "tool.result", reported);
                Write(JobLogKind.Command, "tool.finished", exitCode == 0
                    ? $"{_tool} finished in {Seconds()}" : $"{_tool} exited with code {exitCode} after {Seconds()}");
            }
        }

        protected override void Dispose(bool disposing)
        {
            lock (_lock)
            {
                if (_ended) return;
                _ended = true;
                WriteWaiting();
                if (_commandWritten) Write(JobLogKind.Command, "tool.stopped", $"{_tool} was stopped after {Seconds()}");
            }
        }

        private void WriteCommand()
        {
            if (_commandWritten) return;
            _commandWritten = true;
            Write(JobLogKind.Command, "tool.started", CommandLine());
        }

        private void WriteHeld()
        {
            if (_held.ToLog() is not { } held) return;
            _held = new();
            WriteCommand();
            Write(JobLogKind.Output, "tool.output", held);
        }

        private void WriteWaiting()
        {
            _lastWrite = _elapsed.Elapsed;
            if (_waiting.Count == 0) return;
            WriteCommand();
            Write(JobLogKind.Output, "tool.output", string.Join('\n', _waiting));
            _waiting.Clear();
        }

        private void Write(JobLogKind kind, string code, string text) => _write(kind, code, text, _values);

        private string Seconds() => string.Create(CultureInfo.InvariantCulture, $"{_elapsed.Elapsed.TotalSeconds:0.0} s");

        private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.TrimEnd();

        /// <summary>Quoted so it can be pasted into a shell. It is only ever shown, never run from here.</summary>
        private string CommandLine()
        {
            var line = new StringBuilder(_tool);
            foreach (var argument in _arguments)
                line.Append(' ').Append(argument.Length > 0 && argument.All(c => char.IsLetterOrDigit(c) || "-_./:=,+@%".Contains(c))
                    ? argument : "'" + argument.Replace("'", "'\\''", StringComparison.Ordinal) + "'");
            return line.ToString();
        }
    }
}
