using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Scheduler.Api.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void c4b_HostReleasesFileLogger()
    {
        string path;
        using (var host = new JobsApiIntegrationFixture())
        {
            path = Directory.GetCurrentDirectory();
            var logger = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<ILoggerFactory>(host.Services).CreateLogger("Scheduler.Tests.Shutdown");
            logger.LogError("shutdown probe");
            Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(path, "schedule-execution-*.log",
                SearchOption.AllDirectories).Length > 0, TimeSpan.FromSeconds(5)));
        }
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.GetFiles(path, "schedule-execution-*.log", SearchOption.AllDirectories))
        {
            Assert.True(SpinWait.SpinUntil(() =>
            {
                try
                {
                    using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                catch (FileNotFoundException) { return true; }
                catch (IOException) { return false; }
            }, TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void N01_SingleInstanceMutex_SecondAcquireFailsAndWritesLog()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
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
        Assert.Contains("New-ScheduledTaskTrigger -AtLogOn -User $UserId", content);
        Assert.Contains("-Trigger @($triggerLogon, $triggerKeepAlive)", content);
        Assert.Contains("-Once", content);
        Assert.Contains("-RepetitionInterval (New-TimeSpan -Minutes 5)", content);
        Assert.Contains("-StartWhenAvailable", content);
        Assert.Contains("-MultipleInstances IgnoreNew", content);
        Assert.Contains("-ExecutionTimeLimit ([TimeSpan]::Zero)", content);
        Assert.Contains("-LogonType Interactive", content);
        Assert.Contains("-AllowStartIfOnBatteries", content);
        Assert.Contains("-DontStopIfGoingOnBatteries", content);
        Assert.Contains("-RestartCount 3", content);
    }

    [Fact]
    public void B5_SecondInstance_WritesRejectionLogWhilePrimaryLoggerHoldsFileOpen()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"QuartzTaskSchedulerTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "quartz.db");
        var logDir = Path.Combine(dir, "logs", "schedules");

        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ScheduleExecutionFileLog:Directory"] = "logs/schedules"
                })
                .Build();

            using var primaryLoggerProvider = new ScheduleExecutionFileLoggerProvider(config, dir);
            var logger = primaryLoggerProvider.CreateLogger("Scheduler.Api.Lifecycle");
            logger.LogInformation("主程式開啟檔案鎖定中");

            // 等待背景 channel 開啟並持有當日 log 檔案句柄（FileShare.ReadWrite）
            var expectedPath = Path.Combine(logDir, $"schedule-execution-{DateTime.Now:yyyyMMdd}.log");
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !File.Exists(expectedPath))
            {
                Thread.Sleep(25);
            }
            Assert.True(File.Exists(expectedPath));

            using var first = SingleInstanceGuard.TryAcquire(dbPath, logDir);
            Assert.NotNull(first);

            SingleInstanceGuard? second = null;
            var thread = new Thread(() =>
            {
                second = SingleInstanceGuard.TryAcquire(dbPath, logDir);
            });
            thread.Start();
            thread.Join();

            Assert.Null(second);

            using var readStream = new FileStream(expectedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(readStream, Encoding.UTF8);
            var content = reader.ReadToEnd();
            Assert.Contains("已有執行個體在執行", content);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
            }
        }
    }
}
