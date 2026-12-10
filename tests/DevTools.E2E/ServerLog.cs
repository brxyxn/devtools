using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace DevTools.E2E;

/// <summary>
/// Keeps the app's own log messages (categories under <c>DevTools.</c>) in memory, so a failing test can put the
/// server's side of the story in its failure message. Console output is interleaved with every other test's.
/// </summary>
// DEV NOTE: ILoggerProvider is the plug-in point of Microsoft.Extensions.Logging, like a custom slog.Handler in Go or a
// winston transport in Node: the app keeps calling logger.LogDebug(...), and every registered provider gets a copy.
public sealed class ServerLog : ILoggerProvider
{
    private readonly ConcurrentQueue<(DateTime At, string Text)> _lines = new();

    /// <summary>The lines logged at or after <paramref name="since"/> (UTC), oldest first.</summary>
    public IReadOnlyList<string> Since(DateTime since) => [.. _lines.Where(l => l.At >= since).Select(l => l.Text)];

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private void Add(string category, LogLevel level, string message)
    {
        var now = DateTime.UtcNow;
        _lines.Enqueue((now, $"{now:HH:mm:ss.fff} {level} {category}: {message}"));
        // A long run logs a lot; the last few thousand lines are enough to explain a failure.
        while (_lines.Count > 5000 && _lines.TryDequeue(out _))
        {
        }
    }

    private sealed class Logger(ServerLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            log.Add(category, logLevel, exception is null ? message : $"{message} ({exception.GetType().Name}: {exception.Message})");
        }
    }
}
