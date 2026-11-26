using System.IO;
using Microsoft.Extensions.Logging;

namespace SoundForge.App.Diagnostics;

public sealed class LocalFileLoggerProvider(string filePath) : ILoggerProvider
{
    private readonly object _gate = new();
    private readonly StreamWriter _writer = Open(filePath);

    public ILogger CreateLogger(string categoryName) => new LocalFileLogger(categoryName, this);

    public void Dispose()
    {
        lock (_gate) _writer.Dispose();
    }

    private static StreamWriter Open(string filePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        return new StreamWriter(new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite,
            bufferSize: 4096, FileOptions.SequentialScan)) { AutoFlush = true };
    }

    private void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception)
    {
        lock (_gate)
        {
            _writer.WriteLine($"{DateTimeOffset.Now:O} [{level}] [{category}] [{eventId.Id}] {message}");
            if (exception is not null) _writer.WriteLine(exception.ToString());
        }
    }

    private sealed class LocalFileLogger(string category, LocalFileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            provider.Write(category, logLevel, eventId, formatter(state, exception), exception);
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();
        public void Dispose() { }
    }
}
