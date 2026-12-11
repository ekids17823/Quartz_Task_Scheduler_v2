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
        TimeSpan? timeout = null)
    {
        await using var provider = BuildSchedulerProvider(logService);
        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        await scheduler.Start();

        try
        {
            var job = JobBuilder.Create<ProcessRunnerJob>()
                .WithIdentity(jobName, "BehaviorGroup")
                .UsingJobData("FileName", fileName)
                .UsingJobData("Arguments", arguments)
                .UsingJobData("WorkingDirectory", workingDirectory)
                .UsingJobData("IsHidden", isHidden.ToString())
                .UsingJobData("OutputEncoding", "UTF8")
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
}
