using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Impl;
using Quartz.Spi;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class RetryPolicyTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public RetryPolicyTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Fact]
    public async Task RT_FailedJob_SchedulesRetryTriggersWithoutBlockingAndPreservesCorrelationId()
    {
        var request = new ScheduleRequest
        {
            JobName = "RTRetryTwice",
            JobGroup = "RTTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 1",
            IsHidden = true,
            RetryCount = 2,
            RetryDelaySeconds = 1,
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = "RTT1",
                    TriggerGroup = "RTTests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<JobLogEntry>? logs = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(15))
        {
            logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
            if (logs != null && logs.Count(l => l.EventId == 203) >= 3)
            {
                break;
            }

            await Task.Delay(200);
        }

        Assert.NotNull(logs);
        var failedEvents = logs!.Where(l => l.EventId == 203).ToList();
        Assert.Equal(3, failedEvents.Count);
        Assert.Single(failedEvents.Select(f => f.CorrelationId).Distinct());
        Assert.Contains(logs!, l => l.EventId == 107 && l.ErrorMessage != null && l.ErrorMessage.Contains("第 1/2 次重試"));
        Assert.Contains(logs!, l => l.EventId == 107 && l.ErrorMessage != null && l.ErrorMessage.Contains("第 2/2 次重試"));
        Assert.Contains(failedEvents, f => f.ErrorMessage != null && f.ErrorMessage.Contains("已重試 2 次仍失敗"));
    }

    [Fact]
    public async Task RT_TimeoutAndManualInterruptAndConcurrencySkip_DoNotRetry()
    {
        var request = new ScheduleRequest
        {
            JobName = "RTNoRetryOnStop",
            JobGroup = "RTTests",
            FileName = "ping.exe",
            Arguments = "-n 10 -w 1000 127.0.0.1",
            IsHidden = true,
            MaxRunTimeSeconds = 1,
            RetryCount = 2,
            RetryDelaySeconds = 1,
            ConcurrencyRule = "DoNotStart",
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = "RTT2",
                    TriggerGroup = "RTTests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        // 同時觸發兩次：一次會超時 (328)，另一次會並發略過 (322)
        await Task.WhenAll(
            _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null),
            _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<JobLogEntry>? logs = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(8))
        {
            logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
            if (logs != null && logs.Any(l => l.EventId == 328) && logs.Any(l => l.EventId == 322))
            {
                break;
            }

            await Task.Delay(150);
        }

        await Task.Delay(1500);
        logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        Assert.DoesNotContain(logs!, l => l.ErrorMessage != null && l.ErrorMessage.Contains("第 1/2 次重試"));
        Assert.DoesNotContain(logs!, l => l.EventId == 203);
    }

    [Fact]
    public async Task RT_DefaultRetryCountZero_DoesNotRetry()
    {
        var request = new ScheduleRequest
        {
            JobName = "RTDefaultZero",
            JobGroup = "RTTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 1",
            IsHidden = true,
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = "RTT3",
                    TriggerGroup = "RTTests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var saved = Assert.Single(jobs!, j => j.JobName == "RTDefaultZero");
        Assert.Equal(0, saved.RetryCount);
        Assert.Equal(60, saved.RetryDelaySeconds);

        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();
        await Task.Delay(2000);
        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        Assert.Single(logs!, l => l.EventId == 203);
    }

    [Fact]
    public async Task M3_PauseJob_RemovesPendingRetryTriggers_AndRetrySkipsWhenJobIsDisabled()
    {
        var request = new ScheduleRequest
        {
            JobName = "M3DisabledRetry",
            JobGroup = "RTTests",
            FileName = "cmd.exe",
            Arguments = "/c exit 1",
            IsHidden = true,
            RetryCount = 2,
            RetryDelaySeconds = 60,
            Triggers = new()
            {
                new TriggerDto
                {
                    TriggerName = "M3_T",
                    TriggerGroup = "RTTests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        // 1. 模擬既有待執行的 SystemRetry 觸發器，呼叫停用 API 後應被移除
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var jobKey = new JobKey(request.JobName, request.JobGroup);
        var pendingRetryTrigger = TriggerBuilder.Create()
            .WithIdentity($"Retry_{request.JobGroup}_{request.JobName}_Pending", "SystemRetry")
            .ForJob(jobKey)
            .StartAt(DateTimeOffset.UtcNow.AddSeconds(30))
            .UsingJobData("TriggerReason", "Retry")
            .UsingJobData("RetryAttempt", "1")
            .UsingJobData("OriginalCorrelationId", "orig_corr_m3")
            .WithSimpleSchedule(x => x.WithRepeatCount(0))
            .Build();
        await scheduler.ScheduleJob(pendingRetryTrigger);

        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/pause", null)).EnsureSuccessStatusCode();

        var remainingTriggers = await scheduler.GetTriggersOfJob(jobKey);
        Assert.DoesNotContain(remainingTriggers, t => t.Key.Group == "SystemRetry");

        // 2. 模擬停用後仍有重試觸發器進入 Execute -> 應寫入 EventId 332 略過且不執行程序
        var detail = await scheduler.GetJobDetail(jobKey);
        Assert.NotNull(detail);
        var retryOpTrigger = (IOperableTrigger)TriggerBuilder.Create()
            .WithIdentity("Retry_BypassCheck", "SystemRetry")
            .ForJob(jobKey)
            .StartNow()
            .UsingJobData("TriggerReason", "Retry")
            .UsingJobData("RetryAttempt", "1")
            .UsingJobData("OriginalCorrelationId", "orig_corr_m3")
            .Build();
        retryOpTrigger.FireInstanceId = Guid.NewGuid().ToString("N");

        var now = DateTimeOffset.UtcNow;
        var bundle = new TriggerFiredBundle(detail!, retryOpTrigger, null, false, now, now, null, null);
        var context = new JobExecutionContextImpl(scheduler, bundle, null!);

        using var scope = _services.CreateScope();
        var runner = new ProcessRunnerJob(
            NullLogger<ProcessRunnerJob>.Instance,
            scope.ServiceProvider.GetRequiredService<IJobExecutionLogService>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<JobConcurrencyGate>());
        await runner.Execute(context);

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        var skipped = Assert.Single(logs!, l => l.EventId == SchedulerEventIds.SkippedByDisabled);
        Assert.False(skipped.IsSuccess);
        Assert.Contains("排程已停用，取消第 1 次重試", skipped.ErrorMessage);
        Assert.DoesNotContain(logs!, l => l.EventId is 100 or 201 or 203);
    }
}
