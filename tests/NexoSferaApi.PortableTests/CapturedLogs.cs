using System.Collections.Concurrent;

namespace NexoSferaApi.PortableTests;

/// <summary>Keeps every log entry with its exception and the scope values active when it was written.</summary>
internal sealed class CapturedLogs : ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public ConcurrentQueue<Entry> Entries { get; } = new();

    public Entry Error => Entries.Single(entry => entry.Exception != null);

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    internal sealed record Entry(string Text, Exception? Exception, IReadOnlyDictionary<string, object?> Scope);

    private sealed class Logger(CapturedLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var scope = new Dictionary<string, object?>();
            owner._scopes.ForEachScope((values, into) =>
            {
                foreach (var (key, value) in values as IEnumerable<KeyValuePair<string, object?>> ?? [])
                {
                    into[key] = value;
                }
            }, scope);
            owner.Entries.Enqueue(new Entry(formatter(state, exception), exception, scope));
        }
    }
}
