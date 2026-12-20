using Microsoft.Extensions.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Service;

/// <summary>
/// Mirrors this Windows sidecar's operational log messages to <see cref="DeviceLogSpool"/> so the
/// main container shows them alongside its own server log.
/// </summary>
internal sealed class WorkerDeviceLoggerProvider(DeviceLogSpool spool) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new DeviceLogger(spool, categoryName);

    public void Dispose() { }

    private sealed class DeviceLogger(DeviceLogSpool spool, string category) : ILogger
    {
        private readonly string _source = category[(category.LastIndexOf('.') + 1)..];
        private readonly bool _own = category.StartsWith("Optimisarr", StringComparison.Ordinal);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel level) => level != LogLevel.None
            && (level >= LogLevel.Information || _own && level >= LogLevel.Debug && spool.Verbose);

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            var text = formatter(state, exception);
            if (string.IsNullOrWhiteSpace(text) && exception is null) return;
            var severity = level switch
            {
                >= LogLevel.Error => JobLogLevel.Error,
                LogLevel.Warning => JobLogLevel.Warning,
                _ => JobLogLevel.Info
            };
            var fullText = exception is null ? text : $"{text}\n{exception}";
            spool.Write(severity, _source, "sidecar." + level, fullText, verboseOnly: level < LogLevel.Information);
        }
    }
}
