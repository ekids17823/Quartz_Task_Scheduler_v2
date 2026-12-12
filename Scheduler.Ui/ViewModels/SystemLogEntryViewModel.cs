using Scheduler.Core.Constants;
using Scheduler.Core.Models;

namespace Scheduler.Ui.ViewModels;

using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

public class SystemLogEntryViewModel
{
    public AuditLogEntry Original { get; }
    public SystemLogEntryViewModel(AuditLogEntry entry) => Original = entry;

    public string EventTime => Original.EventTimeUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    
    public string Target => $"{Original.JobGroup}.{Original.JobName}";
    public string EventTitle => SchedulerEventDescriptions.GetTitle(Original.EventId);

    private (SymbolRegular Symbol, string Text) Level => Original.EventId switch
    {
        SchedulerEventIds.JobCreated or SchedulerEventIds.JobResumed => (SymbolRegular.CheckmarkCircle24, "啟用/建立"),
        SchedulerEventIds.JobUpdated or SchedulerEventIds.JobTriggersRebuilt or SchedulerEventIds.JobRenamed => (SymbolRegular.Edit24, "更新"),
        SchedulerEventIds.JobDeleted or SchedulerEventIds.JobPaused => (SymbolRegular.Pause24, "刪除/停用"),
        _ => (SymbolRegular.Info24, "資訊")
    };

    public SymbolRegular LevelSymbol => Level.Symbol;
    public string LevelText => Level.Text;

    public string Category
    {
        get => Original.EventId switch
        {
            106 => "排程任務已註冊/建立",
            140 => "排程任務設定已修改",
            141 => "排程任務已刪除",
            142 => "排程任務已停用",
            143 => "排程任務已重新啟用",
            144 => "排程觸發器已重建",
            145 => "排程任務已重新命名",
            _ => "系統管理事件"
        };
    }
}
