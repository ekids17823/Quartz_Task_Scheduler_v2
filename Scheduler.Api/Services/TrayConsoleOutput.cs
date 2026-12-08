using System.Text;
using System.Threading.Channels;

namespace Scheduler.Api.Services;

public static class TrayConsoleOutput
{
    private const int MaxBufferedLines = 1000;
    private const int ChannelCapacity = 5000;
    private static readonly object Sync = new();
    private static readonly Queue<string> BufferedLines = new();
    private static Channel<string>? _channel;
    private static Task? _writerTask;
    private static Action<string>? _sink;
    private static bool _isReady;

    public static void Initialize(Action<string>? sinkForTest = null)
    {
        lock (Sync)
        {
            if (sinkForTest == null)
            {
                try
                {
                    SetConsoleOutputCP(65001);
                    SetConsoleCP(65001);
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.InputEncoding = Encoding.UTF8;

                    var output = new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true };
                    var error = new StreamWriter(Console.OpenStandardError(), Encoding.UTF8) { AutoFlush = true };
                    Console.SetOut(output);
                    Console.SetError(error);
                }
                catch
                {
                }
            }

            _sink = sinkForTest ?? Console.WriteLine;
            _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(ChannelCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest
            });

            while (BufferedLines.Count > 0)
            {
                _channel.Writer.TryWrite(BufferedLines.Dequeue());
            }

            var reader = _channel.Reader;
            var sink = _sink;
            _writerTask = Task.Run(async () =>
            {
                await foreach (var line in reader.ReadAllAsync())
                {
                    try
                    {
                        sink(line);
                    }
                    catch
                    {
                    }
                }
            });

            _isReady = true;
        }
    }

    public static void WriteLine(string line)
    {
        Channel<string>? targetChannel = null;
        lock (Sync)
        {
            if (_isReady && _channel != null)
            {
                targetChannel = _channel;
            }
            else
            {
                BufferedLines.Enqueue(line);
                while (BufferedLines.Count > MaxBufferedLines)
                {
                    BufferedLines.Dequeue();
                }

                return;
            }
        }

        targetChannel.Writer.TryWrite(line);
    }

    public static async Task ShutdownForTestAsync()
    {
        Task? task;
        lock (Sync)
        {
            _isReady = false;
            _channel?.Writer.TryComplete();
            task = _writerTask;
            _channel = null;
            _writerTask = null;
            BufferedLines.Clear();
        }

        if (task != null)
        {
            await task.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleOutputCP(uint wCodePageID);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleCP(uint wCodePageID);
}
