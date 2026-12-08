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

    [Fact]
    public void R01_StartupTaskScripts_ExistAndContainRequiredSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var registerScript = Path.Combine(dir!.FullName, "scripts", "register-startup-task.ps1");
        var unregisterScript = Path.Combine(dir.FullName, "scripts", "unregister-startup-task.ps1");
        Assert.True(File.Exists(registerScript));
        Assert.True(File.Exists(unregisterScript));

        var content = File.ReadAllText(registerScript);
        Assert.Contains("Register-ScheduledTask", content);
        Assert.Contains("-AtLogOn", content);
        Assert.Contains("-MultipleInstances IgnoreNew", content);
        Assert.Contains("-ExecutionTimeLimit ([TimeSpan]::Zero)", content);
        Assert.Contains("-LogonType Interactive", content);
        Assert.Contains("-AllowStartIfOnBatteries", content);
        Assert.Contains("-DontStopIfGoingOnBatteries", content);
        Assert.Contains("-RestartCount 3", content);
    }
}
