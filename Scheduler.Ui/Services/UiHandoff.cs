using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Threading;

namespace Scheduler.Ui.Services;

internal sealed class UiHandoff : IDisposable
{
    private const int TimeoutMs = 2000;
    private const int MaxBytes = 65536;
    private readonly string _name;
    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _stop = new();
    internal bool IsPrimary => _mutex != null;

    internal UiHandoff(string? name = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        _name = name ?? $"QuartzScheduler.Ui-{identity.User!.Value}-{process.SessionId}";
        // Keep only the primary handle alive so closing the last window releases the name.
        var mutex = new Mutex(false, @"Local\" + _name, out bool created);
        if (created) _mutex = mutex;
        else mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    internal async Task<bool> ForwardAsync(string url)
    {
        if (ConnectionWindows.Normalize(url) is not string address) return false;
        var bytes = Encoding.UTF8.GetBytes(address);
        if (bytes.Length > MaxBytes) return false;
        using var timeout = new CancellationTokenSource(TimeoutMs);
        var token = timeout.Token;
        var deadline = Environment.TickCount64 + TimeoutMs;
        try
        {
            using var pipe = new NamedPipeClientStream(".", _name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(TimeoutMs, token).ConfigureAwait(false);
            byte[] reply = new byte[4];
            await pipe.ReadExactlyAsync(reply, token).ConfigureAwait(false);
            AllowSetForegroundWindow(BitConverter.ToInt32(reply));
            await pipe.WriteAsync(BitConverter.GetBytes(deadline), token).ConfigureAwait(false);
            await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
            await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(reply.AsMemory(0, 1), token).ConfigureAwait(false);
            return reply[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal void Listen(Dispatcher dispatcher, Action<string> open)
    {
        var stop = _stop.Token;
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(stop);
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    request.CancelAfter(TimeoutMs);
                    var token = request.Token;
                    await pipe.WriteAsync(BitConverter.GetBytes(Environment.ProcessId), token);
                    byte[] header = new byte[12];
                    await pipe.ReadExactlyAsync(header, token);
                    long deadline = BitConverter.ToInt64(header);
                    int length = BitConverter.ToInt32(header, 8);
                    if (length is <= 0 or > MaxBytes) continue;
                    byte[] bytes = new byte[length];
                    await pipe.ReadExactlyAsync(bytes, token);
                    if (ConnectionWindows.Normalize(Encoding.UTF8.GetString(bytes)) is not string address) continue;
                    bool accepted = await dispatcher.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested || dispatcher.HasShutdownStarted ||
                            Environment.TickCount64 >= deadline) return false;
                        open(address);
                        return true;
                    }, DispatcherPriority.Normal, token);
                    if (accepted) await pipe.WriteAsync(new byte[] { 1 }, token);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (stop.IsCancellationRequested) return;
                    if (ex is not IOException) App.RecordUnhandledException("UiHandoff", ex);
                    await Task.Delay(100);
                }
            }
        });
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _mutex?.Dispose();
        _stop.Dispose();
    }
}
