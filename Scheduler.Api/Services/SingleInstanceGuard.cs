using System.Security.Cryptography;
using System.Text;

namespace Scheduler.Api.Services;

public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private bool _ownsMutex;

    private SingleInstanceGuard(Mutex mutex, bool ownsMutex)
    {
        _mutex = mutex;
        _ownsMutex = ownsMutex;
    }

    public static string BuildMutexName(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath)));
        return $@"Global\QuartzTaskSchedulerApi_{hash}";
    }

    public static SingleInstanceGuard? TryAcquire(string dbPath, string logDirectory)
    {
        var mutexName = BuildMutexName(dbPath);
        var mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
        if (createdNew)
        {
            return new SingleInstanceGuard(mutex, ownsMutex: true);
        }

        // 亦檢查是否為前一個已異常終止行程留下的 AbandonedMutex
        try
        {
            if (mutex.WaitOne(0, false))
            {
                return new SingleInstanceGuard(mutex, ownsMutex: true);
            }
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstanceGuard(mutex, ownsMutex: true);
        }

        mutex.Dispose();
        WriteRejectionLogSafe(logDirectory, dbPath);
        return null;
    }

    private static void WriteRejectionLogSafe(string logDirectory, string dbPath)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            var path = Path.Combine(logDirectory, $"schedule-execution-{DateTime.Now:yyyyMMdd}.log");
            var content = $"[{DateTimeOffset.Now:yyyy/MM/dd HH:mm:ss.fff zzz}] WRN Scheduler.Api.SingleInstanceGuard{Environment.NewLine}"
                + $"已有執行個體在執行：Time={DateTimeOffset.Now:yyyy/MM/dd HH:mm:ss}, PID={Environment.ProcessId}, DbPath={dbPath}{Environment.NewLine}{Environment.NewLine}";
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(content);
            writer.Flush();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_ownsMutex)
        {
            _ownsMutex = false;
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
            }
        }

        _mutex.Dispose();
    }
}
