using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.IO;

namespace Scheduler.Ui.Services;

public sealed class ConnectionDiagnosticsLog : IAsyncDisposable
{
    public const long DefaultMaxTotalBytes = 200L * 1024 * 1024;

    private readonly Channel<string> _entries = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writerTask;
    private readonly string _directory;
    private readonly long _maxTotalBytes;
    private readonly object _summaryLock = new();

    private DateTime _currentHourUtc = DateTime.MinValue;
    private int _probeCount;
    private int _successCount;
    private int _failureCount;
    private long _totalDurationMs;
    private long _maxDurationMs;
    private int _jobsRefreshSuccessCount;
    private int _jobsRefreshFailureCount;

    public ConnectionDiagnosticsLog(string? directoryOverride = null, long maxTotalBytes = DefaultMaxTotalBytes)
    {
        _directory = string.IsNullOrWhiteSpace(directoryOverride)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QuartzTaskScheduler",
                "logs",
                "connections")
            : directoryOverride;
        _maxTotalBytes = Math.Max(1, maxTotalBytes);
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void Write(object entry)
    {
        try
        {
            _entries.Writer.TryWrite(JsonSerializer.Serialize(entry));
        }
        catch
        {
        }
    }

    public void RecordHealthProbe(bool success, long durationMs, DateTime? nowUtc = null)
    {
        object? summaryToEmit = null;
        var utc = nowUtc ?? DateTime.UtcNow;
        var hourBucket = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);

        lock (_summaryLock)
        {
            if (_currentHourUtc != DateTime.MinValue && _currentHourUtc != hourBucket && _probeCount > 0)
            {
                summaryToEmit = BuildSummarySnapshot(utc);
                ResetSummaryCounters();
            }

            _currentHourUtc = hourBucket;
            _probeCount++;
            if (success) _successCount++;
            else _failureCount++;
            _totalDurationMs += Math.Max(0, durationMs);
            if (durationMs > _maxDurationMs) _maxDurationMs = durationMs;
        }

        if (summaryToEmit != null)
        {
            Write(summaryToEmit);
        }
    }

    public void RecordJobsRefresh(bool success)
    {
        lock (_summaryLock)
        {
            if (_currentHourUtc == DateTime.MinValue)
            {
                var utc = DateTime.UtcNow;
                _currentHourUtc = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
            }

            if (success) _jobsRefreshSuccessCount++;
            else _jobsRefreshFailureCount++;
        }
    }

    private object BuildSummarySnapshot(DateTime loggedAtUtc)
    {
        double avgMs = _probeCount > 0 ? Math.Round((double)_totalDurationMs / _probeCount, 2) : 0;
        return new
        {
            Event = "ConnectionHourlySummary",
            HourUtc = _currentHourUtc,
            ProbeCount = _probeCount,
            SuccessCount = _successCount,
            FailureCount = _failureCount,
            AvgDurationMs = avgMs,
            MaxDurationMs = _maxDurationMs,
            JobsRefreshSuccessCount = _jobsRefreshSuccessCount,
            JobsRefreshFailureCount = _jobsRefreshFailureCount,
            LoggedAtUtc = loggedAtUtc
        };
    }

    private void ResetSummaryCounters()
    {
        _probeCount = 0;
        _successCount = 0;
        _failureCount = 0;
        _totalDurationMs = 0;
        _maxDurationMs = 0;
        _jobsRefreshSuccessCount = 0;
        _jobsRefreshFailureCount = 0;
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            DeleteExpiredAndOversizedLogs(string.Empty);
            string lastCleanupDay = string.Empty;

            await foreach (var entry in _entries.Reader.ReadAllAsync(_stop.Token))
            {
                var todayTag = DateTime.Now.ToString("yyyyMMdd");
                var path = Path.Combine(_directory, $"ui-connection-{todayTag}.jsonl");
                if (lastCleanupDay != todayTag)
                {
                    DeleteExpiredAndOversizedLogs(path);
                    lastCleanupDay = todayTag;
                }

                await File.AppendAllTextAsync(path, entry + Environment.NewLine, Encoding.UTF8, _stop.Token);
                EnforceMaxTotalSize(path);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        object? finalSummary = null;
        lock (_summaryLock)
        {
            if (_probeCount > 0 || _jobsRefreshSuccessCount > 0 || _jobsRefreshFailureCount > 0)
            {
                finalSummary = BuildSummarySnapshot(DateTime.UtcNow);
                ResetSummaryCounters();
            }
        }

        if (finalSummary != null)
        {
            Write(finalSummary);
        }

        _entries.Writer.TryComplete();
        try
        {
            await _writerTask.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            _stop.Cancel();
            try
            {
                await _writerTask;
            }
            catch
            {
            }
        }
        finally
        {
            _stop.Dispose();
        }
    }

    private void DeleteExpiredAndOversizedLogs(string activePath)
    {
        var cutoffUtc = DateTime.UtcNow.AddDays(-30);
        foreach (var path in Directory.EnumerateFiles(_directory, "ui-connection-*.jsonl"))
        {
            if (!string.IsNullOrEmpty(activePath) && string.Equals(Path.GetFullPath(path), Path.GetFullPath(activePath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (File.GetLastWriteTimeUtc(path) < cutoffUtc)
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }

        EnforceMaxTotalSize(activePath);
    }

    private void EnforceMaxTotalSize(string activePath)
    {
        try
        {
            var files = Directory.EnumerateFiles(_directory, "ui-connection-*.jsonl")
                .Select(p => new FileInfo(p))
                .OrderBy(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

            long total = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                if (total <= _maxTotalBytes)
                {
                    break;
                }

                if (!string.IsNullOrEmpty(activePath) && string.Equals(file.FullName, Path.GetFullPath(activePath), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    long len = file.Length;
                    file.Delete();
                    total -= len;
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
}
