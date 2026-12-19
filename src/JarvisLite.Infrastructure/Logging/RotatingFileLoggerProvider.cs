using System.Collections.Concurrent;
using System.Text;
using JarvisLite.Core.Models;
using Microsoft.Extensions.Logging;

namespace JarvisLite.Infrastructure.Logging;

/// <summary>
/// Zero-dependency rotating file logger writing structured diagnostic lines locally.
/// Automatically rotates by file size and removes old log files beyond configured retention.
/// </summary>
public sealed class RotatingFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly long _maxFileSizeBytes;
    private readonly int _maxRetainedFiles;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, RotatingFileLogger> _loggers = new(StringComparer.Ordinal);
    private string? _activeFilePath;

    public RotatingFileLoggerProvider(string logDirectory, AuditLoggingOptions options)
    {
        _logDirectory = Path.GetFullPath(logDirectory);
        _maxFileSizeBytes = Math.Max(64 * 1024, options.MaxLogFileSizeBytes);
        _maxRetainedFiles = Math.Clamp(options.MaxRetainedLogFiles, 1, 30);

        Directory.CreateDirectory(_logDirectory);
        RotateIfNeeded();
    }

    public ILogger CreateLogger(string categoryName) =>
        _loggers.GetOrAdd(categoryName, name => new RotatingFileLogger(name, WriteLine));

    public void Dispose()
    {
        _loggers.Clear();
    }

    private void WriteLine(string line)
    {
        lock (_writeLock)
        {
            try
            {
                RotateIfNeeded();
                File.AppendAllText(_activeFilePath!, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Never crash the app due to diagnostic log file I/O issues.
            }
        }
    }

    private void RotateIfNeeded()
    {
        string todayName = $"jarvislite-{DateTime.UtcNow:yyyyMMdd}.log";
        string expectedPath = Path.Combine(_logDirectory, todayName);

        if (!string.Equals(_activeFilePath, expectedPath, StringComparison.OrdinalIgnoreCase))
        {
            _activeFilePath = expectedPath;
        }

        if (File.Exists(_activeFilePath))
        {
            var info = new FileInfo(_activeFilePath);
            if (info.Length >= _maxFileSizeBytes)
            {
                string rotatedName = $"jarvislite-{DateTime.UtcNow:yyyyMMdd-HHmmss}.log";
                string rotatedPath = Path.Combine(_logDirectory, rotatedName);
                try
                {
                    File.Move(_activeFilePath, rotatedPath, overwrite: true);
                }
                catch
                {
                    // Continue appending if file could not be moved.
                }
            }
        }

        PruneOldLogFiles();
    }

    private void PruneOldLogFiles()
    {
        try
        {
            var files = new DirectoryInfo(_logDirectory)
                .GetFiles("jarvislite-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(_maxRetainedFiles)
                .ToList();

            foreach (var oldFile in files)
            {
                try { oldFile.Delete(); } catch { /* ignore */ }
            }
        }
        catch
        {
            // Ignore pruning errors.
        }
    }

    private sealed class RotatingFileLogger(string category, Action<string> writeLine) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            string message = formatter(state, exception);
            string safeMessage = message.Replace('\r', ' ').Replace('\n', ' ');
            string line = $"{DateTimeOffset.UtcNow:O} [{logLevel}] {category}: {safeMessage}";
            if (exception is not null)
            {
                line += $" | ExceptionType={exception.GetType().Name}";
            }

            writeLine(line);
        }
    }
}
