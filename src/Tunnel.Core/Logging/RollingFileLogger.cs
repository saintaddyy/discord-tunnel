using Microsoft.Extensions.Logging;

namespace Tunnel.Core.Logging;

/// <summary>Logger for one category; all output goes through the owning <see cref="RollingFileLoggerProvider"/>.</summary>
internal sealed class RollingFileLogger(RollingFileLoggerProvider provider, string category) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;
        ArgumentNullException.ThrowIfNull(formatter);
        var message = formatter(state, exception) ?? string.Empty;
        if (message.Length == 0 && exception is null)
            return;
        provider.Write(logLevel, category, message, exception);
    }
}
