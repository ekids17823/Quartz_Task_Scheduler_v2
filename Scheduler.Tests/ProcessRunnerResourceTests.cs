using System.Collections.Specialized;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class ProcessRunnerResourceTests
{
    private sealed class NoOpJobExecutionLogService : IJobExecutionLogService
    {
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
            string? error) => Task.CompletedTask;

        public Task DeleteSummaryAsync(string group, string name) => Task.CompletedTask;
    }

    [Fact]
    public async Task B9_ProcessRunnerJob_500HiddenRuns_HandleAndHeapGrowthBounded()
    {
        var props = new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = $"B9ResourceSched_{Guid.NewGuid():N}",
            ["quartz.scheduler.instanceId"] = $"B9Inst_{Guid.NewGuid():N}"
        };
        var schedulerFactory = new StdSchedulerFactory(props);
        var scheduler = await schedulerFactory.GetScheduler();

        var logService = new NoOpJobExecutionLogService();
        var gate = new JobConcurrencyGate();

        var detail = JobBuilder.Create<ProcessRunnerJob>()
            .WithIdentity("B9ResourceJob", "B9Group")
            .UsingJobData("FileName", "cmd.exe")
            .UsingJobData("Arguments", "/c echo hello")
            .UsingJobData("IsHidden", "True")
            .Build();

        async Task RunOnceAsync(int index)
        {
            var trigger = (IOperableTrigger)TriggerBuilder.Create()
                .WithIdentity($"B9Trigger_{index}_{Guid.NewGuid():N}", "B9Group")
                .ForJob(detail)
                .StartNow()
                .Build();
            trigger.FireInstanceId = Guid.NewGuid().ToString("N");

            var now = DateTimeOffset.UtcNow;
            var bundle = new TriggerFiredBundle(detail, trigger, null, false, now, now, null, null);
            var context = new JobExecutionContextImpl(scheduler, bundle, null!);
            var job = new ProcessRunnerJob(
                NullLogger<ProcessRunnerJob>.Instance,
                logService,
                configuration: null,
                concurrencyGate: gate);

            await job.Execute(context);
        }

        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, 24),
                new ParallelOptions { MaxDegreeOfParallelism = 8 },
                async (i, _) => await RunOnceAsync(i));

            ForceFullGc();
            using var currentProcess = Process.GetCurrentProcess();
            currentProcess.Refresh();
            int baselineHandles = currentProcess.HandleCount;
            long baselineHeap = GC.GetTotalMemory(true);

            await Parallel.ForEachAsync(
                Enumerable.Range(0, 500),
                new ParallelOptions { MaxDegreeOfParallelism = 8 },
                async (i, _) => await RunOnceAsync(i + 100));

            ForceFullGc();
            currentProcess.Refresh();
            int finalHandles = currentProcess.HandleCount;
            long finalHeap = GC.GetTotalMemory(true);

            int handleDelta = finalHandles - baselineHandles;
            long heapDeltaBytes = finalHeap - baselineHeap;

            Assert.True(handleDelta < 50, $"Handle 數增加過多：{baselineHandles} -> {finalHandles} (delta={handleDelta})");
            Assert.True(heapDeltaBytes < 20L * 1024L * 1024L,
                $"Managed heap 增加超過 20 MB：{baselineHeap / (1024.0 * 1024.0):F2} MB -> {finalHeap / (1024.0 * 1024.0):F2} MB");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }
    }

    [Fact]
    public void B9_ApiRuntimeConfig_DisablesServerGc()
    {
        string runtimeConfigPath = ResolveApiRuntimeConfigPath();
        using var doc = JsonDocument.Parse(File.ReadAllText(runtimeConfigPath));

        var runtimeOptions = doc.RootElement.GetProperty("runtimeOptions");
        var configProperties = runtimeOptions.GetProperty("configProperties");

        Assert.True(
            configProperties.TryGetProperty("System.GC.Server", out var serverGcElement),
            $"找不到 System.GC.Server 設定：{runtimeConfigPath}");
        Assert.Equal(JsonValueKind.False, serverGcElement.ValueKind);
    }

    private static void ForceFullGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static string ResolveApiRuntimeConfigPath()
    {
        var inOutput = Path.Combine(AppContext.BaseDirectory, "Scheduler.Api.runtimeconfig.json");
        if (File.Exists(inOutput))
        {
            return inOutput;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var apiBinDir = Path.Combine(dir.FullName, "Scheduler.Api", "bin");
            if (Directory.Exists(apiBinDir))
            {
                var latest = Directory.EnumerateFiles(apiBinDir, "Scheduler.Api.runtimeconfig.json", SearchOption.AllDirectories)
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest != null)
                {
                    return latest.FullName;
                }
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("找不到 Scheduler.Api.runtimeconfig.json");
    }
}
