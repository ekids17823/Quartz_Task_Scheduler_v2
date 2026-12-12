using System.Text.Json;
using Quartz;
using Quartz.Impl.Matchers;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Api.Services;

/// <summary>
/// 於 API 啟動完成後（ApplicationStarted），為所有啟用中且設定「API 啟動時」觸發程序的排程排入一次性非持久化語意觸發器。
/// 啟動前會先清除前一次異常結束可能殘留的 SystemStartup 群組觸發器。
/// </summary>
public sealed class StartupTriggerService : IHostedService
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly ILogger<StartupTriggerService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TaskCompletionSource<bool> _schedulingCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenRegistration _startedRegistration;

    public StartupTriggerService(
        ISchedulerFactory schedulerFactory,
        IHostApplicationLifetime applicationLifetime,
        ILogger<StartupTriggerService> logger,
        TimeProvider? timeProvider = null)
    {
        _schedulerFactory = schedulerFactory;
        _applicationLifetime = applicationLifetime;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// 供整合測試等待啟動觸發排程完成。
    /// </summary>
    public Task SchedulingCompletedTask => _schedulingCompleted.Task;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ClearResidualStartupTriggersAsync(cancellationToken);
        _startedRegistration = _applicationLifetime.ApplicationStarted.Register(() =>
        {
            _ = ScheduleOnApplicationStartedAsync();
        });
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _startedRegistration.Dispose();
        _schedulingCompleted.TrySetResult(false);
        return Task.CompletedTask;
    }

    private async Task ClearResidualStartupTriggersAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
            var existingKeys = await scheduler.GetTriggerKeys(
                GroupMatcher<TriggerKey>.GroupEquals(SystemJobs.SystemStartupTriggerGroup),
                cancellationToken);
            if (existingKeys.Count > 0)
            {
                await scheduler.UnscheduleJobs(existingKeys.ToList(), cancellationToken);
                _logger.LogInformation("已清除前次殘留的 API 啟動觸發器共 {Count} 筆。", existingKeys.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "清除殘留的 API 啟動觸發器時發生錯誤。");
        }
    }

    private async Task ScheduleOnApplicationStartedAsync()
    {
        try
        {
            if (_applicationLifetime.ApplicationStopping.IsCancellationRequested)
            {
                return;
            }

            await ClearResidualStartupTriggersAsync(_applicationLifetime.ApplicationStopping);

            var scheduler = await _schedulerFactory.GetScheduler(_applicationLifetime.ApplicationStopping);
            if (!scheduler.IsStarted || scheduler.IsShutdown)
            {
                return;
            }

            var jobKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), _applicationLifetime.ApplicationStopping);
            int scheduledCount = 0;
            var triggerNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (var jobKey in jobKeys.OrderBy(k => k.Group).ThenBy(k => k.Name))
            {
                if (SystemJobs.IsSystemJob(jobKey))
                {
                    continue;
                }

                var detail = await scheduler.GetJobDetail(jobKey, _applicationLifetime.ApplicationStopping);
                if (detail == null || detail.JobDataMap.GetBoolOrDefault("IsDisabled", false))
                {
                    continue;
                }

                var rawJson = detail.JobDataMap.GetStringOrDefault("OriginalTriggers");
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    continue;
                }

                List<TriggerDto> originalTriggers;
                try
                {
                    originalTriggers = JsonSerializer.Deserialize<List<TriggerDto>>(rawJson) ?? new();
                }
                catch
                {
                    continue;
                }

                foreach (var dto in originalTriggers.Where(TriggerValidationHelper.IsOnStartup))
                {
                    int delaySeconds = Math.Clamp(dto.StartupDelaySeconds ?? 30, 0, 3600);
                    var triggerName = $"{jobKey.Group}_{jobKey.Name}_{dto.TriggerName}";
                    // 群組、工作與觸發器名稱本身都可含底線。
                    while (!triggerNames.Add(triggerName))
                        triggerName += $"_{Guid.NewGuid():N}";
                    var trigger = TriggerBuilder.Create()
                        .WithIdentity(triggerName, SystemJobs.SystemStartupTriggerGroup)
                        .ForJob(jobKey)
                        .StartAt(_timeProvider.GetUtcNow().AddSeconds(delaySeconds))
                        .UsingJobData("TriggerReason", "Startup")
                        .UsingJobData("StartupDelaySeconds", delaySeconds.ToString())
                        .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
                        .Build();

                    await scheduler.ScheduleJob(trigger, _applicationLifetime.ApplicationStopping);
                    scheduledCount++;
                }
            }

            if (scheduledCount > 0)
            {
                _logger.LogInformation("已排入「API 啟動時」觸發器共 {Count} 筆。", scheduledCount);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "排入「API 啟動時」觸發器時發生未預期錯誤。");
        }
        finally
        {
            _schedulingCompleted.TrySetResult(true);
        }
    }
}
