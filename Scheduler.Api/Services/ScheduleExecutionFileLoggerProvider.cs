using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Scheduler.Api.Services;

public sealed class ScheduleExecutionFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly int _retentionDays;
    private readonly long _maxFileBytes;
    private readonly long _maxTotalBytes;
    private readonly LogLevel _minimumLevel;
    private readonly Func<string, StreamWriter> _writerFactory;
    private readonly Channel<string> _entries;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writerTask;

    private DateTime _currentDate = DateTime.MinValue;
    private string? _currentFilePath;
    private long _currentFileBytes;
    private int _currentRollIndex;
    private StreamWriter? _currentWriter;
    private DateTime _lastCleanupDate = DateTime.MinValue;
    private int _disposed;

    public ScheduleExecutionFileLoggerProvider(
        IConfiguration configuration,
        string contentRootPath,
        Func<string, StreamWriter>? writerFactory = null,
        long? maxFileBytesOverride = null,
        long? maxTotalBytesOverride = null)
    {
        var section = configuration.GetSection("ScheduleExecutionFileLog");
        var configuredDirectory = section["Directory"];
        _logDirectory = Path.GetFullPath(Path.Combine(
            contentRootPath,
            string.IsNullOrWhiteSpace(configuredDirectory) ? "logs/schedules" : configuredDirectory));
        _retentionDays = Math.Max(1, section.GetValue("RetentionDays", 30));
        var maxFileMb = Math.Max(1, section.GetValue("MaxFileSizeMB", 100));
        var maxTotalMb = Math.Max(1, section.GetValue("MaxTotalSizeMB", 2048));
        _maxTotalBytes = maxTotalBytesOverride ?? maxTotalMb * 1024L * 1024L;
        _maxFileBytes = Math.Min(maxFileBytesOverride ?? maxFileMb * 1024L * 1024L, _maxTotalBytes);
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
        return logLevel >= _minimumLevel && (categoryName.StartsWith("Scheduler.", StringComparison.Ordinal)
            || (categoryName == "Microsoft.Extensions.Hosting.Internal.Host" && logLevel >= LogLevel.Error));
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
            int entryBytes = Encoding.UTF8.GetByteCount(entry);

            if (_currentWriter == null || _currentDate != today)
            {
                OpenLogFileForDate(today, advanceRoll: false);
            }
            if (_currentFileBytes > 0 && _currentFileBytes + entryBytes > _maxFileBytes)
            {
                OpenLogFileForDate(today, advanceRoll: true);
            }

            _currentWriter!.Write(entry);
            _currentFileBytes += entryBytes;
        }
        catch
        {
            CloseCurrentWriter();
        }
    }

    private void OpenLogFileForDate(DateTime today, bool advanceRoll)
    {
        CloseCurrentWriter();
        Directory.CreateDirectory(_logDirectory);

        if (_currentDate != today)
        {
            _currentDate = today;
            _currentRollIndex = 0;
        }
        else if (advanceRoll)
        {
            _currentRollIndex++;
        }

        string path = BuildFilePath(today, _currentRollIndex);
        while (File.Exists(path) && new FileInfo(path).Length >= _maxFileBytes)
        {
            _currentRollIndex++;
            path = BuildFilePath(today, _currentRollIndex);
        }

        _currentFilePath = Path.GetFullPath(path);
        _currentFileBytes = File.Exists(_currentFilePath) ? new FileInfo(_currentFilePath).Length : 0;
        _currentWriter = _writerFactory(_currentFilePath);

        CleanupExpiredLogs(today);
        EnforceTotalSizeLimit();
    }

    private string BuildFilePath(DateTime date, int rollIndex)
    {
        var name = rollIndex == 0
            ? $"schedule-execution-{date:yyyyMMdd}.log"
            : $"schedule-execution-{date:yyyyMMdd}_{rollIndex:D3}.log";
        return Path.Combine(_logDirectory, name);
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
                if (IsActiveFile(path))
                {
                    continue;
                }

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

    private void EnforceTotalSizeLimit()
    {
        try
        {
            var files = Directory.EnumerateFiles(_logDirectory, "schedule-execution-*.log")
                .Select(p => new FileInfo(p))
                .OrderBy(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

            // Reserve the active file's remaining capacity until the next roll.
            // This keeps writes within the budget without scanning on every entry.
            long totalBytes = files.Sum(f => f.Length) + Math.Max(0, _maxFileBytes - _currentFileBytes);
            foreach (var file in files)
            {
                if (totalBytes <= _maxTotalBytes)
                {
                    break;
                }

                if (IsActiveFile(file.FullName))
                {
                    continue;
                }

                try
                {
                    long len = file.Length;
                    file.Delete();
                    totalBytes -= len;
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

    private bool IsActiveFile(string path)
    {
        return _currentFilePath != null
            && string.Equals(Path.GetFullPath(path), _currentFilePath, StringComparison.OrdinalIgnoreCase);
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
