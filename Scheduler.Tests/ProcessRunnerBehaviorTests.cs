using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class ProcessRunnerBehaviorTests
{
    private sealed record RecordedLog(
        int EventId,
        string JobName,
        bool IsSuccess,
        int? ExitCode,
        string? StdOut,
        string? StdErr,
        string? ErrorMessage);

    private sealed class CapturingLogService : IJobExecutionLogService
    {
        public ConcurrentQueue<RecordedLog> Logs { get; } = new();
        public Func<Task>? BeforeLaunch { get; set; }

        public Task SaveAsync(
            int eventId,
            string correlation,
            string name,
            string group,
            DateTime fireTime,
            long runTime,
            bool isSuccess,
            int? exitCode,
            string? stdOut,
            string? stdErr,
            string? error)
        {
            Logs.Enqueue(new RecordedLog(eventId, name, isSuccess, exitCode, stdOut, stdErr, error));
            if (eventId == SchedulerEventIds.ProcessCreated && BeforeLaunch != null) return BeforeLaunch();
            return Task.CompletedTask;
        }

        public Task DeleteSummaryAsync(string group, string name) => Task.CompletedTask;
    }

    private static ServiceProvider BuildSchedulerProvider(CapturingLogService logService)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJobExecutionLogService>(logService);
        services.AddSingleton<JobConcurrencyGate>();
        services.AddSingleton<MisfireOriginalTimeStore>();
        services.AddSingleton<MisfireRecorderListener>();
        services.AddSingleton(TimeProvider.System);
        services.AddQuartz(q =>
        {
            q.SchedulerId = $"ProcBehavInst_{Guid.NewGuid():N}";
            q.SchedulerName = $"ProcBehavSched_{Guid.NewGuid():N}";
            q.UseInMemoryStore();
            q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 4);
        });

        var provider = services.BuildServiceProvider();
        Quartz.Logging.LogContext.SetCurrentLogProvider(provider.GetRequiredService<ILoggerFactory>());
        return provider;
    }

    private static async Task<RecordedLog> RunJobOnceViaQuartzAsync(
        CapturingLogService logService,
        string jobName,
        string fileName,
        string arguments = "",
        string workingDirectory = "",
        bool isHidden = true,
        TimeSpan? timeout = null,
        int maxSeconds = 0,
        bool interruptBeforeLaunch = false)
    {
        await using var provider = BuildSchedulerProvider(logService);
        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();
        if (interruptBeforeLaunch)
            logService.BeforeLaunch = () => scheduler.Interrupt(new JobKey(jobName, "BehaviorGroup"));

        try
        {
            var job = JobBuilder.Create<ProcessRunnerJob>()
                .WithIdentity(jobName, "BehaviorGroup")
                .UsingJobData("FileName", fileName)
                .UsingJobData("Arguments", arguments)
                .UsingJobData("WorkingDirectory", workingDirectory)
                .UsingJobData("IsHidden", isHidden.ToString())
                .UsingJobData("OutputEncoding", "UTF8")
                .UsingJobData("MaxRunTimeSeconds", maxSeconds.ToString())
                .UsingJobData("SuccessExitCodes", "0")
                .Build();

            var trigger = TriggerBuilder.Create()
                .WithIdentity($"{jobName}_Trigger", "BehaviorGroup")
                .StartNow()
                .Build();

            await scheduler.ScheduleJob(job, trigger);

            var limit = timeout ?? TimeSpan.FromSeconds(5);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < limit)
            {
                var terminal = logService.Logs.FirstOrDefault(l =>
                    l.JobName == jobName &&
                    l.EventId is SchedulerEventIds.ActionCompleted or SchedulerEventIds.ActionFailed or SchedulerEventIds.ActionStopped);
                if (terminal != null)
                {
                    return terminal;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"排程 {jobName} 未在 {limit.TotalSeconds:F1} 秒內完成。");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
        }
    }

    [Fact]
    public async Task b1a_ExitedParentDoesNotWaitForInheritedOutputPipes()
    {
        var result = await RunJobOnceViaQuartzAsync(new CapturingLogService(), "Inherited",
            "cmd.exe", "/d /c start \"\" /b ping.exe -n 7 127.0.0.1 & echo PARENT_DONE",
            timeout: TimeSpan.FromSeconds(4));
        Assert.Equal(SchedulerEventIds.ActionCompleted, result.EventId);
        Assert.Contains("PARENT_DONE", result.StdOut);
    }

    [Fact]
    public async Task b1a_LongUnterminatedLinesKeepBothTails()
    {
        var result = await RunJobOnceViaQuartzAsync(new CapturingLogService(), "LongLine",
            "powershell.exe", "-NoProfile -Command \"[Console]::Write(('x'*2000000)+'OUT'); [Console]::Error.Write(('y'*2000000)+'ERR')\"",
            timeout: TimeSpan.FromSeconds(15));
        Assert.Equal(SchedulerEventIds.ActionCompleted, result.EventId);
        Assert.Contains("已截斷", result.StdOut);
        Assert.EndsWith("OUT", result.StdOut?.TrimEnd());
        Assert.EndsWith("ERR", result.StdErr?.TrimEnd());
    }

    [Fact]
    public async Task b1b_LongRuntimeLimitAllowsNormalExit()
    {
        var result = await RunJobOnceViaQuartzAsync(new CapturingLogService(), "LongLimit",
            "cmd.exe", "/d /c exit 0", maxSeconds: 60 * 86400);
        Assert.Equal(SchedulerEventIds.ActionCompleted, result.EventId);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task b1b_TimeoutStopsTreeOnce()
    {
        var logs = new CapturingLogService();
        var result = await RunJobOnceViaQuartzAsync(logs, "Timeout",
            "cmd.exe", "/d /c ping.exe -n 10 127.0.0.1", maxSeconds: 1);
        Assert.Equal(SchedulerEventIds.ActionStopped, result.EventId);
        Assert.Single(logs.Logs, l => l.EventId is 201 or 203 or 328);
    }

    [Fact]
    public async Task b1c_MissingWorkingDirectoryIsFailureRegardlessOfPathText()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"強制中斷_{Guid.NewGuid():N}");
        var result = await RunJobOnceViaQuartzAsync(new CapturingLogService(), "BadDir",
            "cmd.exe", "/d /c exit 0", workingDirectory: missing);
        Assert.Equal(SchedulerEventIds.ActionFailed, result.EventId);
        Assert.Null(result.ExitCode);
    }

    [Fact]
    public async Task b1e_InterruptBeforeLaunchDoesNotStartAction()
    {
        var logs = new CapturingLogService();
        var result = await RunJobOnceViaQuartzAsync(logs, "Interrupted", "cmd.exe", "/d /c echo unwanted",
            interruptBeforeLaunch: true);
        Assert.DoesNotContain(logs.Logs, l => l.EventId is 100 or 200);
        Assert.Equal(SchedulerEventIds.ActionStopped, result.EventId);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("找不到專案根目錄。");
    }

    private static string ResolveSimulatorExePath()
    {
        var root = FindRepoRoot();
        var binDir = Path.Combine(root, "Scheduler.Simulator", "bin");
        if (Directory.Exists(binDir))
        {
            var candidate = Directory.EnumerateFiles(binDir, "Scheduler.Simulator.exe", SearchOption.AllDirectories)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (candidate != null)
            {
                return candidate.FullName;
            }
        }

        throw new FileNotFoundException("找不到已建置的 Scheduler.Simulator.exe。");
    }

    [Fact]
    public async Task B15_HiddenMode_PauseBatch_CompletesWithin5SecondsWithExitCode0()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B15_Pause_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var batPath = Path.Combine(tempDir, "pause_test.bat");
            await File.WriteAllTextAsync(batPath, "@echo off\r\npause\r\necho AFTER_PAUSE\r\n");

            var logService = new CapturingLogService();
            var terminal = await RunJobOnceViaQuartzAsync(
                logService,
                "B15_Pause",
                "cmd.exe",
                $"/c \"{batPath}\"",
                tempDir,
                isHidden: true,
                timeout: TimeSpan.FromSeconds(5));

            Assert.Equal(SchedulerEventIds.ActionCompleted, terminal.EventId);
            Assert.Equal(0, terminal.ExitCode);
            Assert.Contains("AFTER_PAUSE", terminal.StdOut ?? string.Empty);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B15_HiddenMode_SetPBatch_CompletesWithin5Seconds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B15_SetP_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var batPath = Path.Combine(tempDir, "setp_test.bat");
            await File.WriteAllTextAsync(batPath, "@echo off\r\nset /p X=Input:\r\necho AFTER_SETP\r\n");

            var logService = new CapturingLogService();
            var terminal = await RunJobOnceViaQuartzAsync(
                logService,
                "B15_SetP",
                "cmd.exe",
                $"/c \"{batPath}\"",
                tempDir,
                isHidden: true,
                timeout: TimeSpan.FromSeconds(5));

            Assert.True(terminal.EventId is SchedulerEventIds.ActionCompleted or SchedulerEventIds.ActionFailed);
            Assert.Contains("AFTER_SETP", terminal.StdOut ?? string.Empty);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B15_HiddenMode_ConsoleReadLine_ReturnsNullWithin5Seconds()
    {
        var simExe = ResolveSimulatorExePath();
        var logService = new CapturingLogService();
        var terminal = await RunJobOnceViaQuartzAsync(
            logService,
            "B15_ReadLine",
            simExe,
            "--read-line",
            Path.GetDirectoryName(simExe)!,
            isHidden: true,
            timeout: TimeSpan.FromSeconds(5));

        Assert.Equal(SchedulerEventIds.ActionCompleted, terminal.EventId);
        Assert.Equal(0, terminal.ExitCode);
        Assert.Contains("READLINE_NULL", terminal.StdOut ?? string.Empty);
    }

    [Fact]
    public async Task A6_EmptyWorkingDirectory_WithFullPathExe_UsesExeDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A6_FullPath_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var batPath = Path.Combine(tempDir, "pwd_check.bat");
            await File.WriteAllTextAsync(batPath, "@echo off\r\necho CWD=%CD%\r\n");

            var logService = new CapturingLogService();
            var terminal = await RunJobOnceViaQuartzAsync(
                logService,
                "A6_FullPath",
                batPath,
                string.Empty,
                workingDirectory: string.Empty,
                isHidden: true,
                timeout: TimeSpan.FromSeconds(5));

            Assert.Equal(SchedulerEventIds.ActionCompleted, terminal.EventId);
            Assert.Equal(0, terminal.ExitCode);
            Assert.Contains($"CWD={tempDir}", terminal.StdOut ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task A6_EmptyWorkingDirectory_WithBareFileName_KeepsCurrentBehavior()
    {
        var logService = new CapturingLogService();
        var terminal = await RunJobOnceViaQuartzAsync(
            logService,
            "A6_BareName",
            "cmd.exe",
            "/c echo CWD=%CD%",
            workingDirectory: string.Empty,
            isHidden: true,
            timeout: TimeSpan.FromSeconds(5));

        Assert.Equal(SchedulerEventIds.ActionCompleted, terminal.EventId);
        Assert.Equal(0, terminal.ExitCode);
        var currentDir = Environment.CurrentDirectory;
        Assert.Contains($"CWD={currentDir}", terminal.StdOut ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A6_ExplicitWorkingDirectory_OverridesExeDirectory()
    {
        var exeDir = Path.Combine(Path.GetTempPath(), $"A6_ExeDir_{Guid.NewGuid():N}");
        var workDir = Path.Combine(Path.GetTempPath(), $"A6_WorkDir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(exeDir);
        Directory.CreateDirectory(workDir);
        try
        {
            var batPath = Path.Combine(exeDir, "pwd_override.bat");
            await File.WriteAllTextAsync(batPath, "@echo off\r\necho CWD=%CD%\r\n");

            var logService = new CapturingLogService();
            var terminal = await RunJobOnceViaQuartzAsync(
                logService,
                "A6_Explicit",
                batPath,
                string.Empty,
                workingDirectory: workDir,
                isHidden: true,
                timeout: TimeSpan.FromSeconds(5));

            Assert.Equal(SchedulerEventIds.ActionCompleted, terminal.EventId);
            Assert.Equal(0, terminal.ExitCode);
            Assert.Contains($"CWD={workDir}", terminal.StdOut ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(exeDir, true); } catch { }
            try { Directory.Delete(workDir, true); } catch { }
        }
    }
}
