using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// Collects the unhandled exceptions ExceptionMiddleware logs. The middleware turns ArgumentException and
/// InvalidOperationException into 400, so a server bug can look like a client error in the status code alone.
/// </summary>
public sealed class CapturedErrors : ILoggerProvider
{
    private const string MiddlewareCategory = "HrSystem.API.Middleware.ExceptionMiddleware";

    private readonly ConcurrentQueue<string> _errors = new();

    public IReadOnlyList<string> Drain()
    {
        var list = new List<string>();
        while (_errors.TryDequeue(out var e))
        {
            list.Add(e);
        }

        return list;
    }

    public ILogger CreateLogger(string categoryName) =>
        categoryName == MiddlewareCategory ? new Capture(_errors) : NullLoggerInstance;

    public void Dispose()
    {
    }

    private static readonly ILogger NullLoggerInstance = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private sealed class Capture(ConcurrentQueue<string> errors) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                errors.Enqueue(exception is null ? formatter(state, exception) : $"{exception.GetType().Name}: {exception.Message}");
            }
        }
    }
}
