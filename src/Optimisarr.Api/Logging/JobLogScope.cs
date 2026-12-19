using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;

namespace Optimisarr.Api.Logging;

/// <summary>
/// Marks asynchronous work as being done for one job, so the commands it runs and the messages it
/// logs reach that job's log without every method passing the job along.
/// </summary>
public static class JobLogScope
{
    private static readonly AsyncLocal<int?> Current = new();

    public static int? JobId => Current.Value;

    internal static IDisposable Enter(JobLogStore store, LoggingSettings settings, int jobId)
    {
        var previous = Current.Value;
        Current.Value = jobId;
        var trace = new ToolRunLog(() => settings.Current.Verbose, (kind, code, text, values) => store.Append(jobId,
            new(DateTimeOffset.UtcNow, JobLogStore.CurrentAttempt, JobLogEntry.ServerSource, JobLogLevel.Info, kind, code, text, values)));
        return new Leave(ToolTrace.Use(trace), previous);
    }

    private sealed class Leave(IDisposable trace, int? previous) : IDisposable
    {
        public void Dispose()
        {
            trace.Dispose();
            Current.Value = previous;
        }
    }
}
