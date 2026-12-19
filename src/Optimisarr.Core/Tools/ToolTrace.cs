using System.Diagnostics;

namespace Optimisarr.Core.Tools;

/// <summary>Receives the commands run on behalf of one piece of work.</summary>
public interface IToolTrace
{
    ToolRun Begin(string tool, IReadOnlyList<string> arguments);
}

/// <summary>One command being watched. The base class watches nothing, so callers never need to check.</summary>
public class ToolRun : IDisposable
{
    internal static readonly ToolRun Unwatched = new();

    /// <summary>A line of output as it arrives, for a command that runs for a long time.</summary>
    public virtual void Line(string line) { }

    /// <summary>The command ended. A run disposed without this was stopped before it finished.</summary>
    /// <param name="output">What the tool said on stderr, unless it was already given line by line.</param>
    /// <param name="result">What the tool reported on stdout, where that is worth reading.</param>
    public virtual void Completed(int exitCode, string? output = null, string? result = null) { }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing) { }
}

/// <summary>
/// Lets a caller see the commands run inside its own asynchronous work without every probe and
/// check having to pass a log along. It only observes: a trace can never change or fail a command.
/// </summary>
public static class ToolTrace
{
    private static readonly AsyncLocal<IToolTrace?> Current = new();

    public static IDisposable Use(IToolTrace trace)
    {
        var previous = Current.Value;
        Current.Value = trace;
        return new Restore(previous);
    }

    public static ToolRun Start(ProcessStartInfo command) =>
        Current.Value?.Begin(Path.GetFileNameWithoutExtension(command.FileName), [.. command.ArgumentList]) ?? ToolRun.Unwatched;

    private sealed class Restore(IToolTrace? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
