using Microsoft.Extensions.Logging;

namespace LightningArc.Data.ADO.Tests.Mocks;

public sealed record LogEntry(
    LogLevel Level,
    EventId EventId,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> Values
);

public sealed class CapturingLogger<T> : ILogger<T>
{
    public List<LogEntry> Entries { get; } = [];

    public IEnumerable<string> EventNames =>
        Entries.Select(entry => entry.EventId.Name ?? string.Empty);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        var values =
            state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToDictionary(pair => pair.Key, pair => pair.Value)
                : [];

        Entries.Add(new LogEntry(logLevel, eventId, exception, values));
    }
}
