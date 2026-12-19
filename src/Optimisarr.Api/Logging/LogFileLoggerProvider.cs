using System.Text.RegularExpressions;
using Optimisarr.Core.Logging;

namespace Optimisarr.Api.Logging;

/// <summary>
/// Sends the server's own log messages to files as well as the container log: to a job's log when
/// the message names a job or was logged while working on one, otherwise to the server log.
/// </summary>
[ProviderAlias("OptimisarrFiles")]
public sealed partial class LogFileLoggerProvider(LoggingSettings settings) : ILoggerProvider
{
    private volatile JobLogStore? _store;

    /// <summary>Set once the store exists. The store logs its own problems, so neither can create the other.</summary>
    public void WriteTo(JobLogStore store) => _store = store;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    private sealed class FileLogger(LogFileLoggerProvider provider, string category) : ILogger
    {
        private readonly bool _own = category.StartsWith("Optimisarr", StringComparison.Ordinal);
        // A line about a line that could not be written must not become another line to write.
        private readonly bool _ignored = category == typeof(JobLogStore).FullName;
        private readonly string _source = category[(category.LastIndexOf('.') + 1)..];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => !_ignored && level != LogLevel.None
            && (level >= LogLevel.Information || _own && level >= LogLevel.Debug && provider.Settings.Current.Verbose);

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level) || provider._store is not { } store) return;
            var jobId = NamedJob(state) ?? JobLogScope.JobId;
            var text = formatter(state, exception);
            var severity = level switch
            {
                >= LogLevel.Error => JobLogLevel.Error,
                LogLevel.Warning => JobLogLevel.Warning,
                _ => JobLogLevel.Info
            };
            if (jobId is not { } id)
            {
                store.AppendServer(new(DateTimeOffset.UtcNow, 0, _source, severity, JobLogKind.Step, "server." + level,
                    exception is null ? text : $"{text}\n{exception}"));
                return;
            }

            text = JobPrefix().Replace(text, "");
            if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text[1..];
            if (exception is not null && !text.Contains(exception.Message, StringComparison.Ordinal)) text += $": {exception.Message}";
            store.Append(id, new(DateTimeOffset.UtcNow, JobLogStore.CurrentAttempt, JobLogEntry.ServerSource, severity, JobLogKind.Step, "server." + level, text));
            if (exception is not null && provider.Settings.Current.Verbose)
                store.Append(id, new(DateTimeOffset.UtcNow, JobLogStore.CurrentAttempt, JobLogEntry.ServerSource, JobLogLevel.Info, JobLogKind.Output, "server.exception", exception.ToString()));
        }

        private static int? NamedJob<TState>(TState state) =>
            (state as IEnumerable<KeyValuePair<string, object?>>)?.FirstOrDefault(value => value.Key == "JobId").Value is int id ? id : null;
    }

    private LoggingSettings Settings => settings;

    // Every line in the file is about this job, so its number would only be noise.
    [GeneratedRegex(@"\AJob [0-9]+(?: attempt [0-9]+)?:?\s+", RegexOptions.CultureInvariant)]
    private static partial Regex JobPrefix();
}
