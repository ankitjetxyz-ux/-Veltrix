namespace Veltrix.Service.Hosting;

using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

internal sealed class AgentLogger : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new LocalLogger(categoryName);
    public void Dispose() { }

    private sealed class LocalLogger(string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && exception is not null)
                LocalDiagnosticLog.Write("agent-diagnostics.log", $"{logLevel} {categoryName} {eventId.Id}", exception);
        }
    }
}
