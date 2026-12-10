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

public sealed class MisfireGraceRealSchedulerTests
{
    private sealed record RecordedEvent(string JobName, int EventId, string? ErrorMessage);

    private sealed class CapturingJobExecutionLogService : IJobExecutionLogService
    {
        public ConcurrentQueue<RecordedEvent> Events { get; } = new();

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
            Events.Enqueue(new RecordedEvent(name, eventId, error));
            return Task.CompletedTask;
        }

        public Task DeleteSummaryAsync(string group, string name) => Task.CompletedTask;
    }

    private static ServiceProvider BuildSchedulerProvider(CapturingJobExecutionLogService logService)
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
            q.SchedulerId = $"B8Inst_{Guid.NewGuid():N}";
            q.SchedulerName = $"B8Sched_{Guid.NewGuid():N}";
            q.MisfireThreshold = TimeSpan.FromSeconds(5);
            q.AddTriggerListener<MisfireRecorderListener>();
            q.UseInMemoryStore();
            q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 10);
        });
        var provider = services.BuildServiceProvider();
        Quartz.Logging.LogContext.SetCurrentLogProvider(provider.GetRequiredService<ILoggerFactory>());
        return provider;
    }

    private static IJobDetail BuildTestJob(string jobName, string group)
    {
        return JobBuilder.Create<ProcessRunnerJob>()
            .WithIdentity(jobName, group)
            .UsingJobData("FileName", "cmd.exe")
            .UsingJobData("Arguments", "/c exit 0")
            .UsingJobData("IsHidden", "True")
            .UsingJobData("MisfireActionFireAndProceed", "True")
            .UsingJobData("MisfireGraceMinutes", "10")
            .StoreDurably()
            .Build();
    }

    private static async Task WaitForTerminalEventsAsync(
        CapturingJobExecutionLogService logService,
        MisfireRecorderListener listener,
        IReadOnlyCollection<string> jobNames,
        IReadOnlyCollection<string> missedJobNames)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            await listener.FlushAsync();

            var snapshot = logService.Events.ToArray();
            bool allTerminal = jobNames.All(name =>
                snapshot.Any(e => e.JobName == name && e.EventId is SchedulerEventIds.ActionCompleted or SchedulerEventIds.SkippedByMisfireGrace));
            bool allMissedLogged = missedJobNames.All(name =>
                snapshot.Any(e => e.JobName == name && e.EventId == SchedulerEventIds.ScheduleMissed));

            if (allTerminal && allMissedLogged)
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task B8_RealScheduler_OneTime_OnTime_Missed2m_Missed12m()
    {
        var logService = new CapturingJobExecutionLogService();
        await using var provider = BuildSchedulerProvider(logService);

        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var listener = provider.GetRequiredService<MisfireRecorderListener>();
        const string group = "B8OneTimeGroup";
        var now = DateTimeOffset.UtcNow;

        var onTimeJob = "B8_OneTime_OnTime";
        var missed2mJob = "B8_OneTime_Missed2m";
        var missed12mJob = "B8_OneTime_Missed12m";

        var specs = new (string Name, DateTimeOffset StartAt)[]
        {
            (onTimeJob, now.AddSeconds(3)),
            (missed2mJob, now.AddMinutes(-2)),
            (missed12mJob, now.AddMinutes(-12))
        };

        foreach (var (name, startAt) in specs)
        {
            var detail = BuildTestJob(name, group);
            var trigger = TriggerBuilder.Create()
                .WithIdentity($"{name}_T", group)
                .ForJob(detail)
                .StartAt(startAt)
                .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
                .Build();
            await scheduler.ScheduleJob(detail, new HashSet<ITrigger> { trigger }, replace: true);
        }

        await scheduler.Start();
        try
        {
            await WaitForTerminalEventsAsync(
                logService,
                listener,
                new[] { onTimeJob, missed2mJob, missed12mJob },
                new[] { missed2mJob, missed12mJob });
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
        }

        var events = logService.Events.ToArray();

        Assert.Contains(events, e => e.JobName == onTimeJob && e.EventId == SchedulerEventIds.ActionCompleted);
        Assert.DoesNotContain(events, e => e.JobName == onTimeJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);

        Assert.Contains(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.ScheduleMissed);
        Assert.Contains(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.ActionCompleted);
        Assert.DoesNotContain(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);

        Assert.Contains(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.ScheduleMissed);
        Assert.Contains(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);
        Assert.DoesNotContain(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.ActionCompleted);
    }

    [Fact]
    public async Task B8_RealScheduler_Cron_OnTime_Missed2m_Missed12m()
    {
        var logService = new CapturingJobExecutionLogService();
        await using var provider = BuildSchedulerProvider(logService);

        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var listener = provider.GetRequiredService<MisfireRecorderListener>();
        const string group = "B8CronGroup";
        var nowLocal = DateTimeOffset.Now;

        var onTimeJob = "B8_Cron_OnTime";
        var missed2mJob = "B8_Cron_Missed2m";
        var missed12mJob = "B8_Cron_Missed12m";

        var onTimeTarget = nowLocal.AddSeconds(3);
        var missed2mTarget = nowLocal.AddMinutes(-2);
        var missed12mTarget = nowLocal.AddMinutes(-12);

        var specs = new (string Name, DateTimeOffset Target, DateTimeOffset StartAt)[]
        {
            (onTimeJob, onTimeTarget, nowLocal),
            (missed2mJob, missed2mTarget, nowLocal.AddMinutes(-3)),
            (missed12mJob, missed12mTarget, nowLocal.AddMinutes(-13))
        };

        foreach (var (name, target, startAt) in specs)
        {
            var detail = BuildTestJob(name, group);
            var cron = $"{target.Second} {target.Minute} {target.Hour} * * ?";
            var trigger = TriggerBuilder.Create()
                .WithIdentity($"{name}_T", group)
                .ForJob(detail)
                .StartAt(startAt)
                .WithCronSchedule(cron, x => x.WithMisfireHandlingInstructionFireAndProceed())
                .Build();
            await scheduler.ScheduleJob(detail, new HashSet<ITrigger> { trigger }, replace: true);
        }

        await scheduler.Start();
        try
        {
            await WaitForTerminalEventsAsync(
                logService,
                listener,
                new[] { onTimeJob, missed2mJob, missed12mJob },
                new[] { missed2mJob, missed12mJob });
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
        }

        var events = logService.Events.ToArray();

        Assert.Contains(events, e => e.JobName == onTimeJob && e.EventId == SchedulerEventIds.ActionCompleted);
        Assert.DoesNotContain(events, e => e.JobName == onTimeJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);

        Assert.Contains(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.ScheduleMissed);
        Assert.Contains(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.ActionCompleted);
        Assert.DoesNotContain(events, e => e.JobName == missed2mJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);

        Assert.Contains(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.ScheduleMissed);
        Assert.Contains(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.SkippedByMisfireGrace);
        Assert.DoesNotContain(events, e => e.JobName == missed12mJob && e.EventId == SchedulerEventIds.ActionCompleted);
    }
}
