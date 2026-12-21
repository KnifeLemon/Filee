// Minimal file logger: %APPDATA%\Verto\logs\verto-yyyyMMdd.log, keeps the last 14 days. Reporters often answer a
// request for the log more than a week later (issue #767), so a week was too short.

using Microsoft.Extensions.Logging;

namespace Filee.App.Services;

public sealed class FileLoggerProvider : ILoggerProvider
{
    // Shared by every provider: Program's early logger and AppHost's write to the same file.
    private static readonly Lock WriteLock = new();
    private readonly string _directory;

    public FileLoggerProvider(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        // verto-*.log now; filee-*.log from before the rename is cleaned up on the same schedule.
        foreach (var old in Directory.EnumerateFiles(directory, "verto-*.log")
                     .Concat(Directory.EnumerateFiles(directory, "filee-*.log"))
                     .Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)))
        {
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    private void Write(string line)
    {
        lock (WriteLock)
        {
            try
            {
                File.AppendAllText(Path.Combine(_directory, "verto-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var shortCategory = category[(category.LastIndexOf('.') + 1)..];
            var line = $"{DateTime.Now:HH:mm:ss.fff} {logLevel.ToString()[..4].ToUpperInvariant()} {shortCategory}: {formatter(state, exception)}";
            if (exception is not null)
                line += Environment.NewLine + exception;
            provider.Write(line);
        }
    }
}
