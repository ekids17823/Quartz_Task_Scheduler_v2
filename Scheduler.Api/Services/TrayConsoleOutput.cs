using System.Text;

namespace Scheduler.Api.Services;

public static class TrayConsoleOutput
{
    private const int MaxBufferedLines = 1000;
    private static readonly object Sync = new();
    private static readonly Queue<string> BufferedLines = new();
    private static bool _isReady;

    public static void Initialize()
    {
        lock (Sync)
        {
            SetConsoleOutputCP(65001);
            SetConsoleCP(65001);
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;

            var output = new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true };
            var error = new StreamWriter(Console.OpenStandardError(), Encoding.UTF8) { AutoFlush = true };
            Console.SetOut(output);
            Console.SetError(error);

            _isReady = true;
            while (BufferedLines.Count > 0)
            {
                Console.WriteLine(BufferedLines.Dequeue());
            }
        }
    }

    public static void WriteLine(string line)
    {
        lock (Sync)
        {
            if (_isReady)
            {
                Console.WriteLine(line);
                return;
            }

            BufferedLines.Enqueue(line);
            while (BufferedLines.Count > MaxBufferedLines)
            {
                BufferedLines.Dequeue();
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleOutputCP(uint wCodePageID);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetConsoleCP(uint wCodePageID);
}
