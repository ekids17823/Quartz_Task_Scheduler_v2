using Scheduler.Api.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void N01_SingleInstanceMutex_SecondAcquireFailsAndWritesLog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "quartz.db");
        var logDir = Path.Combine(dir, "logs", "schedules");

        try
        {
            using var first = SingleInstanceGuard.TryAcquire(dbPath, logDir);
            Assert.NotNull(first);

            // Mutex 具有執行緒親和性，跨執行緒驗證第二個執行個體應被擋下並寫 log
            SingleInstanceGuard? second = null;
            var thread = new Thread(() =>
            {
                second = SingleInstanceGuard.TryAcquire(dbPath, logDir);
            });
            thread.Start();
            thread.Join();

            Assert.Null(second);
            var logFile = Assert.Single(Directory.GetFiles(logDir, "schedule-execution-*.log"));
            var content = File.ReadAllText(logFile);
            Assert.Contains("已有執行個體在執行", content);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
