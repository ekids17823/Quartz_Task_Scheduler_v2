using System.Text.Json;
using System.Threading.Channels;
using System.IO;

namespace Scheduler.Ui.Services;

public sealed class ConnectionDiagnosticsLog : IAsyncDisposable
{
    private readonly Channel<string> _entries = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writerTask;
    private readonly string _directory;

    public ConnectionDiagnosticsLog()
    {
        _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuartzTaskScheduler",
            "logs",
            "connections");
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void Write(object entry)
    {
        try
        {
            // Serialization and enqueueing are memory-only. Disk I/O stays on the dedicated writer task.
            _entries.Writer.TryWrite(JsonSerializer.Serialize(entry));
        }
        catch
        {
            // Diagnostics must never delay or break the connection monitor.
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            DeleteExpiredLogs();
            await foreach (var entry in _entries.Reader.ReadAllAsync(_stop.Token))
            {
                var path = Path.Combine(_directory, $"ui-connection-{DateTime.Now:yyyyMMdd}.jsonl");
                await File.AppendAllTextAsync(path, entry + Environment.NewLine, _stop.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // A logging failure must not affect UI state updates.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _entries.Writer.TryComplete();
        try
        {
            await _writerTask.WaitAsync(TimeSpan.FromSeconds(1));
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

    private void DeleteExpiredLogs()
    {
        var cutoffUtc = DateTime.UtcNow.AddDays(-30);
        foreach (var path in Directory.EnumerateFiles(_directory, "ui-connection-*.jsonl"))
        {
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
    }
}
