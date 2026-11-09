using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace TreeckoRemote.Agent.Services;

/// <summary>
/// Minimal structured file logger: one line per entry, daily file, plus an in-memory ring
/// buffer the Diagnostics window and API show. Messages are written as given; callers must
/// not log secrets, tokens, typed text, or screenshots.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _folder;
    private readonly BlockingCollection<string> _queue = new(new ConcurrentQueue<string>(), 10_000);
    private readonly ConcurrentQueue<string> _recent = new();
    private readonly Thread _writer;

    public FileLoggerProvider(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "log writer" };
        _writer.Start();
    }

    public LogLevel MinimumLevel { get; set; } = LogLevel.Information;

    public IReadOnlyList<string> Recent(int count = 200) => _recent.Reverse().Take(count).Reverse().ToList();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Write(string line)
    {
        _recent.Enqueue(line);
        while (_recent.Count > 1000 && _recent.TryDequeue(out _)) { }
        _queue.TryAdd(line);
    }

    private void WriteLoop()
    {
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var file = Path.Combine(_folder, $"agent-{DateTime.Now:yyyyMMdd}.log");
                var sb = new StringBuilder(line).AppendLine();
                while (_queue.TryTake(out var more)) sb.AppendLine(more);
                File.AppendAllText(file, sb.ToString());
            }
            catch (IOException) { /* logging must never crash the agent */ }
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(1000);
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        private readonly string _short = category.Contains('.') ? category[(category.LastIndexOf('.') + 1)..] : category;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner.MinimumLevel && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var level = logLevel switch
            {
                LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF",
                LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "CRT",
            };
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {_short}: {formatter(state, exception)}";
            if (exception is not null) line += $" | {exception.GetType().Name}: {exception.Message}";
            owner.Write(line);
        }
    }
}
