namespace Scheduler.Core.Constants;

/// <summary>
/// 提供排程與稽核事件代碼的中文簡短說明。
/// </summary>
public static class SchedulerEventDescriptions
{
    public static string GetTitle(int eventId) => eventId switch
    {
        SchedulerEventIds.InstanceUpdated => "已更新 API 識別",
        SchedulerEventIds.WorkStarted => "工作已開始",
        SchedulerEventIds.SchedulerTriggered => "排程觸發",
        SchedulerEventIds.UserTriggered => "手動觸發",
        SchedulerEventIds.ProcessCreated => "已建立處理程序",
        SchedulerEventIds.ActionStarted => "動作已啟動",
        SchedulerEventIds.ActionCompleted => "成功",
        SchedulerEventIds.ActionFailed => "執行失敗",
        SchedulerEventIds.SkippedByConcurrency => "依並發規則略過",
        SchedulerEventIds.SkippedByWeeklyInterval => "依每週間隔略過",
        SchedulerEventIds.ActionStopped => "已終止",
        SchedulerEventIds.ScheduleMissed => "錯過排程",
        SchedulerEventIds.SkippedByMisfireGrace => "超過補跑時間窗",
        SchedulerEventIds.SkippedByDisabled => "已停用略過",
        SchedulerEventIds.JobCreated => "已建立",
        SchedulerEventIds.JobUpdated => "已更新",
        SchedulerEventIds.JobDeleted => "已刪除",
        SchedulerEventIds.JobPaused => "已停用",
        SchedulerEventIds.JobResumed => "已啟用",
        SchedulerEventIds.JobTriggersRebuilt => "觸發器已重建",
        SchedulerEventIds.JobRenamed => "已重新命名",
        _ => string.Empty
    };
}
