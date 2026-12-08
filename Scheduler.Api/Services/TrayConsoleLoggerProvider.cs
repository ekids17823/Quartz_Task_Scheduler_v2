using Microsoft.Extensions.Logging;

namespace Scheduler.Api.Services;

public sealed class TrayConsoleLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName)
    {
        return new TrayConsoleLogger(categoryName);
    }

    public void Dispose()
    {
    }

    private sealed class TrayConsoleLogger : ILogger
    {
        private readonly string _categoryName;

        public TrayConsoleLogger(string categoryName)
        {
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Information;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            try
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

                var level = logLevel switch
                {
                    LogLevel.Trace => "TRC",
                    LogLevel.Debug => "DBG",
                    LogLevel.Information => "INF",
                    LogLevel.Warning => "WRN",
                    LogLevel.Error => "ERR",
                    LogLevel.Critical => "CRT",
                    _ => logLevel.ToString()
                };

                TrayConsoleOutput.WriteLine($"[{DateTime.Now:yyyy/MM/dd HH:mm:ss}] {level} {_categoryName}: {message}");

                if (exception != null)
                {
                    TrayConsoleOutput.WriteLine(exception.ToString());
                }
            }
            catch
            {
                // Logger 永不可拋出例外影響排程或主程序。
            }
        }
    }
}
