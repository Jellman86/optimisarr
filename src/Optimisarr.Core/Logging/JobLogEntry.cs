namespace Optimisarr.Core.Logging;

/// <summary>How much a log records. Both levels write the file; Verbose adds commands and tool output.</summary>
public enum LogDetail { Normal, Verbose }

public enum JobLogLevel { Info, Warning, Error }

/// <summary>What a line is. Commands and output are the bulky kinds, and give way first when space runs short.</summary>
public enum JobLogKind { Step, Result, Command, Output }

/// <summary>
/// One line of a job's log. <see cref="Text"/> is plain English and may hold several lines of tool
/// output. <see cref="Lease"/> and <see cref="Sequence"/> are set on lines a worker sent, so a
/// batch it repeats after a dropped connection is recognised.
/// </summary>
public sealed record JobLogEntry(
    DateTimeOffset Time,
    int Attempt,
    string Source,
    JobLogLevel Level,
    JobLogKind Kind,
    string Code,
    string Text,
    IReadOnlyDictionary<string, string>? Values = null,
    string? Lease = null,
    long? Sequence = null)
{
    public const string ServerSource = "Server";

    public bool IsProblem => Level is not JobLogLevel.Info;

    public bool IsDetail => Kind is JobLogKind.Command or JobLogKind.Output;
}

/// <summary>The first line of a file. A restored database can reuse a job number; the time it was queued tells them apart.</summary>
public sealed record JobLogHeader(int JobId, long? EnqueuedAtMilliseconds);
