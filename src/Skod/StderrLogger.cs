using Microsoft.Extensions.Logging;

namespace Skod.Cli;

/// <summary>Minimal logger for the CLI: warnings (e.g. scrape problems) always, request traces with --verbose.</summary>
sealed class StderrLogger(bool verbose) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= (verbose ? LogLevel.Debug : LogLevel.Warning);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        Console.Error.WriteLine((logLevel >= LogLevel.Warning ? "warning: " : "  ") + formatter(state, exception));
    }
}
