using System.Text;
using Microsoft.Extensions.Logging;

namespace Scheduler.Api.Services;

public sealed class ScheduleExecutionFileLoggerProvider : ILoggerProvider
{
    private readonly object _sync = new();
    private readonly string _logDirectory;
    private readonly int _retentionDays;
    private readonly LogLevel _minimumLevel;
    private DateTime _lastCleanupDate = DateTime.MinValue;

    public ScheduleExecutionFileLoggerProvider(IConfiguration configuration, string contentRootPath)
    {
        var section = configuration.GetSection("ScheduleExecutionFileLog");
        var configuredDirectory = section["Directory"];
        _logDirectory = Path.GetFullPath(Path.Combine(
            contentRootPath,
            string.IsNullOrWhiteSpace(configuredDirectory) ? "logs/schedules" : configuredDirectory));
        _retentionDays = Math.Max(1, section.GetValue("RetentionDays", 30));
        _minimumLevel = Enum.TryParse<LogLevel>(section["MinimumLevel"], ignoreCase: true, out var level)
            ? level
            : LogLevel.Information;

        Directory.CreateDirectory(_logDirectory);
        CleanupExpiredLogs();
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new ScheduleExecutionFileLogger(this, categoryName);
    }

    public void Dispose()
    {
    }

    private bool ShouldLog(string categoryName, LogLevel logLevel)
    {
        return logLevel >= _minimumLevel && categoryName.StartsWith("Scheduler.", StringComparison.Ordinal);
    }

    private void Write(
        string categoryName,
        LogLevel logLevel,
        EventId eventId,
        string message,
        Exception? exception)
    {
        lock (_sync)
        {
            CleanupExpiredLogs();

            var path = Path.Combine(_logDirectory, $"schedule-execution-{DateTime.Now:yyyyMMdd}.log");
            var builder = new StringBuilder();
            builder
                .Append('[').Append(DateTimeOffset.Now.ToString("yyyy/MM/dd HH:mm:ss.fff zzz")).Append("] ")
                .Append(ToLevelText(logLevel)).Append(' ')
                .Append(categoryName);

            if (eventId.Id != 0 || !string.IsNullOrWhiteSpace(eventId.Name))
            {
                builder.Append(" EventId=").Append(eventId.Id);
                if (!string.IsNullOrWhiteSpace(eventId.Name))
                {
                    builder.Append('/').Append(eventId.Name);
                }
            }

            builder.AppendLine();
            if (!string.IsNullOrWhiteSpace(message))
            {
                builder.AppendLine(message);
            }

            if (exception != null)
            {
                builder.AppendLine(exception.ToString());
            }

            builder.AppendLine();
            File.AppendAllText(path, builder.ToString(), Encoding.UTF8);
        }
    }

    private void CleanupExpiredLogs()
    {
        var today = DateTime.Today;
        if (_lastCleanupDate == today)
        {
            return;
        }

        _lastCleanupDate = today;
        var cutoffUtc = DateTime.UtcNow.AddDays(-_retentionDays);

        foreach (var path in Directory.EnumerateFiles(_logDirectory, "schedule-execution-*.log"))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.LastWriteTimeUtc < cutoffUtc)
                {
                    info.Delete();
                }
            }
            catch
            {
                // Log cleanup is best-effort; logging must keep working even if a file is locked.
            }
        }
    }

    private static string ToLevelText(LogLevel logLevel)
    {
        return logLevel switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => logLevel.ToString()
        };
    }

    private sealed class ScheduleExecutionFileLogger : ILogger
    {
        private readonly ScheduleExecutionFileLoggerProvider _provider;
        private readonly string _categoryName;

        public ScheduleExecutionFileLogger(ScheduleExecutionFileLoggerProvider provider, string categoryName)
        {
            _provider = provider;
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return _provider.ShouldLog(_categoryName, logLevel);
        }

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

            var message = formatter(state, exception);
            if (string.IsNullOrWhiteSpace(message) && exception == null)
            {
                return;
            }

            _provider.Write(_categoryName, logLevel, eventId, message, exception);
        }
    }
}
