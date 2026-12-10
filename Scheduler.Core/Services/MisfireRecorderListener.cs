using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Quartz;
using Quartz.Listener;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;

namespace Scheduler.Core.Services;

/// <summary>
/// 全域 TriggerListener：於排程錯過觸發時間時將 EventId=330 紀錄送入背景 Channel 寫入，
/// 避免在 Quartz 內部資料庫交易期間同步寫入造成 SQLite 鎖死。
/// </summary>
public sealed class MisfireRecorderListener : TriggerListenerSupport, IDisposable
{
    private sealed record MisfireQueueEntry(
        JobKey? JobKey,
        int MisfireInstructionValue,
        bool? ExplicitWillReplay,
        string ScheduledText,
        DateTime DetectedAtUtc,
        TaskCompletionSource<bool>? FlushSignal);

    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IJobExecutionLogService _jobLogService;
    private readonly ILogger<MisfireRecorderListener> _logger;
    private readonly MisfireOriginalTimeStore? _originalTimeStore;
    private readonly Channel<MisfireQueueEntry> _channel;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _workerTask;
    private int _disposed;

    public MisfireRecorderListener(
        ISchedulerFactory schedulerFactory,
        IJobExecutionLogService jobLogService,
        ILogger<MisfireRecorderListener> logger,
        MisfireOriginalTimeStore? originalTimeStore = null)
    {
        _schedulerFactory = schedulerFactory;
        _jobLogService = jobLogService;
        _logger = logger;
        _originalTimeStore = originalTimeStore;
        _channel = Channel.CreateBounded<MisfireQueueEntry>(new BoundedChannelOptions(4096)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public override string Name => nameof(MisfireRecorderListener);

    public override Task TriggerMisfired(ITrigger trigger, CancellationToken cancellationToken = default)
    {
        try
        {
            var jobKey = trigger.JobKey;
            if (jobKey.Name == "System_LogCleanup" && jobKey.Group == "System")
            {
                return Task.CompletedTask;
            }

            var scheduledTimeUtc = trigger.GetNextFireTimeUtc();
            bool? explicitWillReplay = TryResolveWillReplayWithoutDb(trigger);
            if (scheduledTimeUtc.HasValue && explicitWillReplay != false)
            {
                _originalTimeStore?.Record(trigger.Key, scheduledTimeUtc.Value);
            }

            var scheduledText = scheduledTimeUtc.HasValue
                ? scheduledTimeUtc.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
                : "未知";

            _channel.Writer.TryWrite(new MisfireQueueEntry(
                jobKey,
                trigger.MisfireInstruction,
                explicitWillReplay,
                scheduledText,
                DateTime.UtcNow,
                FlushSignal: null));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "將錯過排程事件 (330) 加入背景寫入佇列時發生錯誤。");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 等待目前佇列中的所有錯過事件處理完成（主要供整合測試與關機前收斂使用）。
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _channel.Writer.WriteAsync(
            new MisfireQueueEntry(null, 0, null, string.Empty, DateTime.UtcNow, tcs),
            cancellationToken);
        await tcs.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _channel.Writer.TryComplete();
            if (!_workerTask.Wait(TimeSpan.FromSeconds(5)))
            {
                _stop.Cancel();
                try
                {
                    _workerTask.Wait(TimeSpan.FromSeconds(1));
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        finally
        {
            _stop.Dispose();
        }
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var entry in _channel.Reader.ReadAllAsync(_stop.Token))
            {
                if (entry.FlushSignal != null)
                {
                    entry.FlushSignal.TrySetResult(true);
                    continue;
                }

                if (entry.JobKey == null)
                {
                    continue;
                }

                await ProcessEntryAsync(entry);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "錯過排程事件 (330) 背景寫入迴圈發生未預期錯誤。");
        }
    }

    private async Task ProcessEntryAsync(MisfireQueueEntry entry)
    {
        try
        {
            var jobKey = entry.JobKey!;
            bool willReplay = entry.ExplicitWillReplay ?? await ResolveWillReplayFromJobDetailAsync(jobKey);
            var actionText = willReplay ? "將補跑一次" : "依設定不補跑";
            var errorMessage = $"偵測到錯過排程：原排定時間 {entry.ScheduledText}，處置方式：{actionText}";

            _logger.LogWarning("排程錯過觸發時間：{JobGroup}/{JobName}，{Message}", jobKey.Group, jobKey.Name, errorMessage);
            await _jobLogService.SaveAsync(
                SchedulerEventIds.ScheduleMissed,
                Guid.NewGuid().ToString("N"),
                jobKey.Name,
                jobKey.Group,
                entry.DetectedAtUtc,
                0,
                false,
                null,
                null,
                null,
                errorMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "背景寫入錯過排程事件 (330) 時發生錯誤。");
        }
    }

    private async Task<bool> ResolveWillReplayFromJobDetailAsync(JobKey jobKey)
    {
        try
        {
            var scheduler = await _schedulerFactory.GetScheduler(_stop.Token);
            var detail = await scheduler.GetJobDetail(jobKey, _stop.Token);
            return detail?.JobDataMap.GetBoolOrDefault("MisfireActionFireAndProceed", true) ?? true;
        }
        catch
        {
            return true;
        }
    }

    private static bool? TryResolveWillReplayWithoutDb(ITrigger trigger)
    {
        int instr = trigger.MisfireInstruction;
        if (instr == MisfireInstruction.InstructionNotSet)
        {
            return null;
        }

        if (instr == MisfireInstruction.IgnoreMisfirePolicy)
        {
            return false;
        }

        if (trigger is ISimpleTrigger)
        {
            return instr is not (MisfireInstruction.SimpleTrigger.RescheduleNextWithRemainingCount
                or MisfireInstruction.SimpleTrigger.RescheduleNextWithExistingCount);
        }

        // CronTrigger / CalendarIntervalTrigger / DailyTimeIntervalTrigger 的 DoNothing 皆為 2
        return instr != 2;
    }
}
