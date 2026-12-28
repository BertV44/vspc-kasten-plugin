namespace VspcKastenPlugin.Hosting;

/// <summary>Daily log files, kept 30 days. Kept minimal to avoid a logging dependency.</summary>
public sealed class FileLoggerProvider(string directory, TimeProvider time) : ILoggerProvider
{
    private readonly Lock _lock = new();

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"plugin-{now:yyyy-MM-dd}.log");
                if (!File.Exists(path))
                {
                    DeleteOldFiles(now.UtcDateTime.AddDays(-30));
                }

                File.AppendAllText(path, $"{now:O} {line}{Environment.NewLine}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot write the log file: {error.Message}");
            }
        }
    }

    private void DeleteOldFiles(DateTime limit)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "plugin-*.log"))
        {
            if (File.GetLastWriteTimeUtc(file) < limit)
            {
                File.Delete(file);
            }
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                var error = exception == null ? string.Empty : $"{Environment.NewLine}{exception}";
                provider.Write($"{logLevel} {category}: {formatter(state, exception)}{error}");
            }
        }
    }
}
