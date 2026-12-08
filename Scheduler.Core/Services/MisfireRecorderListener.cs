using Microsoft.Extensions.Logging;
using Quartz;
using Quartz.Listener;
using Scheduler.Core.Constants;

namespace Scheduler.Core.Services;

/// <summary>
/// 全域 TriggerListener：於排程錯過觸發時間時寫入 EventId=330 紀錄以便追查漏跑原因。
/// </summary>
public sealed class MisfireRecorderListener : TriggerListenerSupport
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IJobExecutionLogService _jobLogService;
    private readonly ILogger<MisfireRecorderListener> _logger;

    public MisfireRecorderListener(
        ISchedulerFactory schedulerFactory,
        IJobExecutionLogService jobLogService,
        ILogger<MisfireRecorderListener> logger)
    {
        _schedulerFactory = schedulerFactory;
        _jobLogService = jobLogService;
        _logger = logger;
    }

    public override string Name => nameof(MisfireRecorderListener);

    public override async Task TriggerMisfired(ITrigger trigger, CancellationToken cancellationToken = default)
    {
        try
        {
            var jobKey = trigger.JobKey;
            if (jobKey.Name == "System_LogCleanup" && jobKey.Group == "System")
            {
                return;
            }

            bool fireAndProceed = true;
            try
            {
                var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
                var detail = await scheduler.GetJobDetail(jobKey, cancellationToken);
                if (detail != null && detail.JobDataMap.ContainsKey("MisfireActionFireAndProceed")
                    && bool.TryParse(detail.JobDataMap.GetString("MisfireActionFireAndProceed"), out var parsed))
                {
                    fireAndProceed = parsed;
                }
            }
            catch
            {
            }

            var scheduledTimeUtc = trigger.GetNextFireTimeUtc();
            var scheduledText = scheduledTimeUtc.HasValue
                ? scheduledTimeUtc.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
                : "未知";
            var actionText = fireAndProceed ? "將補跑一次" : "依設定不補跑";
            var errorMessage = $"偵測到錯過排程：原排定時間 {scheduledText}，處置方式：{actionText}";

            _logger.LogWarning("排程錯過觸發時間：{JobGroup}/{JobName}，{Message}", jobKey.Group, jobKey.Name, errorMessage);
            await _jobLogService.SaveAsync(
                SchedulerEventIds.ScheduleMissed,
                Guid.NewGuid().ToString("N"),
                jobKey.Name,
                jobKey.Group,
                DateTime.UtcNow,
                0,
                false,
                null,
                null,
                null,
                errorMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "寫入錯過排程事件 (330) 時發生錯誤。");
        }
    }
}
