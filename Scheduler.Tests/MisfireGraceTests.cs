using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class MisfireGraceTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public MisfireGraceTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    [Fact]
    public async Task MG_Validation_Default10_OutOfRangeReturns400()
    {
        var reqInvalidLow = new ScheduleRequest
        {
            JobName = "MGLow",
            JobGroup = "MGTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            MisfireGraceMinutes = -1,
            Triggers = new() { new TriggerDto { TriggerName = "T1", TriggerGroup = "MGTests", StartAt = DateTimeOffset.UtcNow.AddHours(1) } }
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/jobs", reqInvalidLow)).StatusCode);

        var reqInvalidHigh = new ScheduleRequest
        {
            JobName = "MGHigh",
            JobGroup = "MGTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            MisfireGraceMinutes = 1441,
            Triggers = new() { new TriggerDto { TriggerName = "T2", TriggerGroup = "MGTests", StartAt = DateTimeOffset.UtcNow.AddHours(1) } }
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/jobs", reqInvalidHigh)).StatusCode);

        var reqDefault = new ScheduleRequest
        {
            JobName = "MGDefault",
            JobGroup = "MGTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            Triggers = new() { new TriggerDto { TriggerName = "T3", TriggerGroup = "MGTests", StartAt = DateTimeOffset.UtcNow.AddHours(1) } }
        };
        (await _client.PostAsJsonAsync("/api/jobs", reqDefault)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var saved = Assert.Single(jobs!, j => j.JobName == "MGDefault");
        Assert.Equal(10, saved.MisfireGraceMinutes);
    }

    [Fact]
    public async Task MG_DailyCron_WithinGraceExecutes_BeyondGraceWrites331_ZeroGraceExecutes()
    {
        var baseDateLocal = DateTimeOffset.Now.AddDays(1).Date.AddHours(9);
        var scheduledAt = new DateTimeOffset(baseDateLocal, TimeZoneInfo.Local.GetUtcOffset(baseDateLocal));

        var jobWithin = await CreateCronJobAsync("MGCronWithin", 10, true, scheduledAt);
        var jobBeyond = await CreateCronJobAsync("MGCronBeyond", 10, true, scheduledAt);
        var jobZero = await CreateCronJobAsync("MGCronZero", 0, true, scheduledAt);

        // 09:05 在 10 分鐘時間窗內 -> 執行
        var misfireStore = new MisfireOriginalTimeStore();
        await RunDirectWithFakeTimeAsync(jobWithin, scheduledAt.AddMinutes(5), scheduledAt: scheduledAt, store: misfireStore);
        var logsWithin = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobWithin}/logs");
        Assert.Contains(logsWithin!, l => l.EventId == 201);
        Assert.DoesNotContain(logsWithin!, l => l.EventId == 331);

        // 11:00 超過 10 分鐘時間窗 -> 寫 331 不執行
        await RunDirectWithFakeTimeAsync(jobBeyond, scheduledAt.AddHours(2), scheduledAt: scheduledAt, store: misfireStore);
        var logsBeyond = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobBeyond}/logs");
        var skipped331 = Assert.Single(logsBeyond!, l => l.EventId == 331);
        Assert.False(skipped331.IsSuccess);
        Assert.Contains("10 分鐘", skipped331.ErrorMessage);
        Assert.DoesNotContain(logsBeyond!, l => l.EventId == 201);

        // grace=0 代表不限時間 -> 11:00 仍執行
        await RunDirectWithFakeTimeAsync(jobZero, scheduledAt.AddHours(2), scheduledAt: scheduledAt, store: misfireStore);
        var logsZero = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobZero}/logs");
        Assert.Contains(logsZero!, l => l.EventId == 201);
        Assert.DoesNotContain(logsZero!, l => l.EventId == 331);
    }

    [Fact]
    public async Task MG_UncheckedMisfire_ManualAndRetryAndRepeatingSimple_BypassGraceWindow()
    {
        var scheduledAt = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.FromHours(8));

        // 1. 未勾選補跑時不套用時間窗（模擬直接觸發，照常執行不寫 331）
        var jobUnchecked = await CreateCronJobAsync("MGUnchecked", 10, false, scheduledAt);
        await RunDirectWithFakeTimeAsync(jobUnchecked, scheduledAt.AddHours(2));
        var logsUnchecked = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobUnchecked}/logs");
        Assert.DoesNotContain(logsUnchecked!, l => l.EventId == 331);

        // 2. 手動與重試不受時間窗影響
        var jobChecked = await CreateCronJobAsync("MGManualBypass", 10, true, scheduledAt);
        await RunDirectWithFakeTimeAsync(jobChecked, scheduledAt.AddHours(2), triggerReason: "Manual");
        await RunDirectWithFakeTimeAsync(jobChecked, scheduledAt.AddHours(2), triggerReason: "Retry");
        var logsChecked = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobChecked}/logs");
        Assert.Equal(2, logsChecked!.Count(l => l.EventId == 201));
        Assert.DoesNotContain(logsChecked!, l => l.EventId == 331);

        // 3. 重複型 SimpleTrigger 不受時間窗影響
        var reqRepeating = new ScheduleRequest
        {
            JobName = "MGRepeatingSimple",
            JobGroup = "MGTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            IsHidden = true,
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 10,
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = "MGRepeatingSimple_T",
                    TriggerGroup = "MGTests",
                    StartAt = scheduledAt,
                    RepeatInterval = 5,
                    RepeatIntervalUnit = "Minute",
                    UiTabType = "Interval"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", reqRepeating)).EnsureSuccessStatusCode();
        await RunDirectWithFakeTimeAsync("MGRepeatingSimple", scheduledAt.AddHours(2));
        var logsRepeat = await _client.GetFromJsonAsync<List<JobLogEntry>>("/api/jobs/MGTests/MGRepeatingSimple/logs");
        Assert.Contains(logsRepeat!, l => l.EventId == 201);
        Assert.DoesNotContain(logsRepeat!, l => l.EventId == 331);
    }

    [Fact]
    public void MG_OneTimePastGrace_BuildForCreateReturnsNull()
    {
        var factory = new TriggerFactory();
        var now = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
        var dto = new TriggerDto
        {
            TriggerName = "PastOneTime",
            TriggerGroup = "MGTests",
            StartAt = now.AddMinutes(-15),
            UiTabType = "OneTime"
        };

        var beyondGrace = factory.BuildForCreate(new JobKey("J", "MGTests"), dto, misfireActionFireAndProceed: true, now: now, misfireGraceMinutes: 10);
        Assert.Null(beyondGrace);

        dto.StartAt = now.AddMinutes(-5);
        var withinGrace = factory.BuildForCreate(new JobKey("J", "MGTests"), dto, misfireActionFireAndProceed: true, now: now, misfireGraceMinutes: 10);
        Assert.NotNull(withinGrace);
    }

    [Fact]
    public async Task M1_SkippedByMisfireGrace_UsesOriginalMissedTimeFromListener()
    {
        var store = new MisfireOriginalTimeStore();
        using var listener = new MisfireRecorderListener(
            _services.GetRequiredService<ISchedulerFactory>(),
            _services.GetRequiredService<IJobExecutionLogService>(),
            NullLogger<MisfireRecorderListener>.Instance,
            store);

        var baseOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        var originalMissedAt = new DateTimeOffset(DateTimeOffset.Now.AddDays(1).Date.AddHours(9), baseOffset);
        var catchUpRunAt = originalMissedAt.AddHours(2); // 11:00（模擬 FireAndProceed 重設 ScheduledFireTimeUtc 為當下）

        var jobName = await CreateCronJobAsync("M1OriginalMissedTime", 10, true, originalMissedAt);
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var detail = await scheduler.GetJobDetail(new JobKey(jobName, "MGTests"));
        var triggers = await scheduler.GetTriggersOfJob(new JobKey(jobName, "MGTests"));
        var trigger = (IOperableTrigger)triggers.First();

        // 步驟 1：TriggerMisfired 紀錄原本錯過的排定時間 09:00
        trigger.SetNextFireTimeUtc(originalMissedAt.ToUniversalTime());
        await listener.TriggerMisfired(trigger);
        await listener.FlushAsync();

        // 步驟 2：模擬 FireAndProceed 後 ScheduledFireTimeUtc 變成 11:00 才觸發 Execute
        trigger.FireInstanceId = Guid.NewGuid().ToString("N");
        var bundle = new TriggerFiredBundle(detail!, trigger, null, false, catchUpRunAt, catchUpRunAt, null, null);
        var context = new JobExecutionContextImpl(scheduler, bundle, null!);

        using var scope = _services.CreateScope();
        var runner = new ProcessRunnerJob(
            NullLogger<ProcessRunnerJob>.Instance,
            scope.ServiceProvider.GetRequiredService<IJobExecutionLogService>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<JobConcurrencyGate>(),
            new FakeTimeProvider(catchUpRunAt),
            store);

        await runner.Execute(context);

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/MGTests/{jobName}/logs");
        var skipped331 = Assert.Single(logs!, l => l.EventId == 331);
        Assert.Contains(originalMissedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"), skipped331.ErrorMessage);
        Assert.DoesNotContain(catchUpRunAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"), skipped331.ErrorMessage);
        Assert.False(store.TryConsume(trigger.Key, out _));
    }

    [Fact]
    public void M2_GetEventName_Resolves330And331AndNeverUnknown()
    {
        Assert.Equal("ScheduleMissed", ProcessRunnerJob.GetEventName(Scheduler.Core.Constants.SchedulerEventIds.ScheduleMissed));
        Assert.Equal("SkippedByMisfireGrace", ProcessRunnerJob.GetEventName(Scheduler.Core.Constants.SchedulerEventIds.SkippedByMisfireGrace));

        int[] allExecutionEvents =
        {
            Scheduler.Core.Constants.SchedulerEventIds.WorkStarted,
            Scheduler.Core.Constants.SchedulerEventIds.SchedulerTriggered,
            Scheduler.Core.Constants.SchedulerEventIds.UserTriggered,
            Scheduler.Core.Constants.SchedulerEventIds.ProcessCreated,
            Scheduler.Core.Constants.SchedulerEventIds.ActionStarted,
            Scheduler.Core.Constants.SchedulerEventIds.ActionCompleted,
            Scheduler.Core.Constants.SchedulerEventIds.ActionFailed,
            Scheduler.Core.Constants.SchedulerEventIds.SkippedByConcurrency,
            Scheduler.Core.Constants.SchedulerEventIds.SkippedByWeeklyInterval,
            Scheduler.Core.Constants.SchedulerEventIds.ActionStopped,
            Scheduler.Core.Constants.SchedulerEventIds.ScheduleMissed,
            Scheduler.Core.Constants.SchedulerEventIds.SkippedByMisfireGrace
        };

        foreach (var ev in allExecutionEvents)
        {
            Assert.NotEqual("Unknown", ProcessRunnerJob.GetEventName(ev));
        }
    }

    private async Task<string> CreateCronJobAsync(string jobName, int graceMinutes, bool misfireAction, DateTimeOffset startAt)
    {
        var request = new ScheduleRequest
        {
            JobName = jobName,
            JobGroup = "MGTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            IsHidden = true,
            MisfireActionFireAndProceed = misfireAction,
            MisfireGraceMinutes = graceMinutes,
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = $"{jobName}_T",
                    TriggerGroup = "MGTests",
                    StartAt = startAt,
                    CronExpression = $"0 {startAt.Minute} {startAt.Hour} * * ?",
                    UiTabType = "Daily"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        return jobName;
    }

    private async Task RunDirectWithFakeTimeAsync(string jobName, DateTimeOffset fakeNow, string? triggerReason = null, DateTimeOffset? scheduledAt = null, MisfireOriginalTimeStore? store = null)
    {
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var detail = await scheduler.GetJobDetail(new JobKey(jobName, "MGTests"));
        var triggers = await scheduler.GetTriggersOfJob(new JobKey(jobName, "MGTests"));
        var trigger = (IOperableTrigger)triggers.First();
        if (triggerReason != null)
        {
            trigger = (IOperableTrigger)TriggerBuilder.Create()
                .WithIdentity("Override_" + Guid.NewGuid().ToString("N"), "MGTests")
                .ForJob(detail!.Key)
                .UsingJobData("TriggerReason", triggerReason)
                .StartNow()
                .Build();
        }
        trigger.FireInstanceId = Guid.NewGuid().ToString("N");

        var effectiveScheduled = scheduledAt ?? trigger.StartTimeUtc;
        store?.Record(trigger.Key, effectiveScheduled);
        var bundle = new TriggerFiredBundle(detail!, trigger, null, false, fakeNow, effectiveScheduled, null, null);
        var context = new JobExecutionContextImpl(scheduler, bundle, null!);

        using var scope = _services.CreateScope();
        var runner = new ProcessRunnerJob(
            NullLogger<ProcessRunnerJob>.Instance,
            scope.ServiceProvider.GetRequiredService<IJobExecutionLogService>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<JobConcurrencyGate>(),
            new FakeTimeProvider(fakeNow),
            store);

        await runner.Execute(context);
    }
}
