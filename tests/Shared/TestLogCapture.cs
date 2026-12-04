using Microsoft.Extensions.Logging;

namespace CardControl.Api.Tests.Shared;

/// <param name="StateValues">What the log call passed as structured values, one <c>name=value</c> each. A value can be in
/// here and not in <paramref name="Message"/>, when the template has no place for it.</param>
public sealed record LogEntry(
    string Category, LogLevel Level, EventId EventId, string Message, Exception? Exception, IReadOnlyList<string>? StateValues = null)
{
    /// <summary>Everything the entry holds: the message, the structured values and the whole exception with its inner exceptions and stack.</summary>
    public string Everything => string.Join('\n', [Message, .. StateValues ?? [], Exception?.ToString() ?? ""]);
}

/// <summary>
/// Records what the API logs so a test can check it, for example that a failure is logged and that a PAN isn't.
/// The integration tests' <c>ApiFactory</c> adds one at Information and above, whatever the console level is, and
/// another at Trace for <see cref="LeakScan"/>.
/// </summary>
public sealed class TestLogCapture : ILoggerProvider
{
    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
                return [.. _entries];
        }
    }

    /// <summary>Forgets what was logged so far, for a test that shares a host with others and checks "what this request logged".</summary>
    public void Clear()
    {
        lock (_gate)
            _entries.Clear();
    }

    public ILogger CreateLogger(string categoryName) => new CaptureLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Add(LogEntry entry)
    {
        lock (_gate)
            _entries.Add(entry);
    }

    private sealed class CaptureLogger(TestLogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Add(new LogEntry(category, logLevel, eventId, formatter(state, exception), exception, ValuesOf(state)));

        private static string[] ValuesOf<TState>(TState state) =>
            state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? [.. pairs.Select(pair => $"{pair.Key}={pair.Value}")]
                : [state?.ToString() ?? ""];
    }
}
