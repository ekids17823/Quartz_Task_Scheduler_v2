using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Scheduler.Api.Services;

public sealed class ScheduleExecutionFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly int _retentionDays;
    private readonly LogLevel _minimumLevel;
    private readonly Func<string, StreamWriter> _writerFactory;
    private readonly Channel<string> _entries;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writerTask;

    private DateTime _currentDate = DateTime.MinValue;
    private StreamWriter? _currentWriter;
    private DateTime _lastCleanupDate = DateTime.MinValue;
    private int _disposed;

    public ScheduleExecutionFileLoggerProvider(
        IConfiguration configuration,
        string contentRootPath,
        Func<string, StreamWriter>? writerFactory = null)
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
        _writerFactory = writerFactory ?? CreateDefaultWriter;

        try
        {
            Directory.CreateDirectory(_logDirectory);
        }
        catch
        {
        }

        _entries = Channel.CreateBounded<string>(new BoundedChannelOptions(10000)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _writerTask = Task.Run(WriteLoopAsync);
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new ScheduleExecutionFileLogger(this, categoryName);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _entries.Writer.TryComplete();
            if (!_writerTask.Wait(TimeSpan.FromSeconds(5)))
            {
                _stop.Cancel();
                try
                {
                    _writerTask.Wait(TimeSpan.FromSeconds(1));
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        finally
        {
            CloseCurrentWriter();
            _stop.Dispose();
        }
    }

    private bool ShouldLog(string categoryName, LogLevel logLevel)
    {
        return logLevel >= _minimumLevel && categoryName.StartsWith("Scheduler.", StringComparison.Ordinal);
    }

    private void Enqueue(
        string categoryName,
        LogLevel logLevel,
        EventId eventId,
        string message,
        Exception? exception)
    {
        try
        {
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
            _entries.Writer.TryWrite(builder.ToString());
        }
        catch
        {
            // Logger 永不可拋出例外。
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await _entries.Reader.WaitToReadAsync(_stop.Token))
            {
                while (_entries.Reader.TryRead(out var entry))
                {
                    WriteEntrySafe(entry);
                }

                FlushCurrentWriterSafe();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            while (_entries.Reader.TryRead(out var entry))
            {
                WriteEntrySafe(entry);
            }

            FlushCurrentWriterSafe();
            CloseCurrentWriter();
        }
    }

    private void WriteEntrySafe(string entry)
    {
        try
        {
            var today = DateTime.Today;
            if (_currentWriter == null || _currentDate != today)
            {
                CloseCurrentWriter();
                Directory.CreateDirectory(_logDirectory);
                CleanupExpiredLogs(today);
                var path = Path.Combine(_logDirectory, $"schedule-execution-{today:yyyyMMdd}.log");
                _currentWriter = _writerFactory(path);
                _currentDate = today;
            }

            _currentWriter.Write(entry);
        }
        catch
        {
            CloseCurrentWriter();
        }
    }

    private void FlushCurrentWriterSafe()
    {
        try
        {
            _currentWriter?.Flush();
        }
        catch
        {
            CloseCurrentWriter();
        }
    }

    private void CloseCurrentWriter()
    {
        try
        {
            _currentWriter?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _currentWriter = null;
        }
    }

    private static StreamWriter CreateDefaultWriter(string path)
    {
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void CleanupExpiredLogs(DateTime today)
    {
        if (_lastCleanupDate == today)
        {
            return;
        }

        _lastCleanupDate = today;
        var cutoffUtc = DateTime.UtcNow.AddDays(-_retentionDays);

        try
        {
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
                }
            }
        }
        catch
        {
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

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            try
            {
                return _provider.ShouldLog(_categoryName, logLevel);
            }
            catch
            {
                return false;
            }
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

                _provider.Enqueue(_categoryName, logLevel, eventId, message, exception);
            }
            catch
            {
            }
        }
    }
}
