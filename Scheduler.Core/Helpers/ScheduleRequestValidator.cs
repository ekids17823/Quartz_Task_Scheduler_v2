using Scheduler.Core.Constants;
using Scheduler.Core.Models;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 集中驗證排程建立／更新／匯入請求（供 API 與 UI 共用）。
/// </summary>
public static class ScheduleRequestValidator
{
    public static void Validate(ScheduleRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.JobName))
        {
            throw new ArgumentException("任務名稱為必填欄位。");
        }

        if (string.IsNullOrWhiteSpace(request.JobGroup))
        {
            throw new ArgumentException("任務群組為必填欄位。");
        }

        if (SystemJobs.IsSystemGroup(request.JobGroup))
        {
            throw new ArgumentException("群組名稱 System 為系統保留。");
        }

        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            throw new ArgumentException("執行檔路徑為必填欄位。");
        }

        if (request.MaxOutputKB.HasValue && (request.MaxOutputKB.Value < 1 || request.MaxOutputKB.Value > 1024))
        {
            throw new ArgumentException("保存輸出上限必須介於 1 至 1024 KB 之間。");
        }

        if (!string.IsNullOrWhiteSpace(request.OutputEncoding)
            && !string.Equals(request.OutputEncoding.Trim(), "OEM", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(request.OutputEncoding.Trim(), "UTF8", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(request.OutputEncoding.Trim(), "Big5", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("輸出編碼僅支援 OEM、UTF8 或 Big5。");
        }

        if (request.MisfireGraceMinutes.HasValue && (request.MisfireGraceMinutes.Value < 0 || request.MisfireGraceMinutes.Value > 1440))
        {
            throw new ArgumentException("補跑時間窗必須介於 0 至 1440 分鐘之間。");
        }

        if (request.RetryCount.HasValue && (request.RetryCount.Value < 0 || request.RetryCount.Value > 100))
        {
            throw new ArgumentException("失敗重試次數必須介於 0 至 100 次之間。");
        }

        if (request.RetryDelaySeconds.HasValue && (request.RetryDelaySeconds.Value < 1 || request.RetryDelaySeconds.Value > 86400))
        {
            throw new ArgumentException("重試間隔秒數必須介於 1 至 86400 秒之間。");
        }

        if (!ExitCodeMatcher.TryParse(request.SuccessExitCodes, out _, out var exitCodeError))
        {
            throw new ArgumentException(exitCodeError);
        }

        if (request.Triggers == null) throw new ArgumentException("缺少觸發器清單。");
        foreach (var trigger in request.Triggers)
        {
            TriggerValidationHelper.ValidateTrigger(trigger);
        }

        var duplicateTrigger = request.Triggers
            .GroupBy(t => new { t.TriggerName, t.TriggerGroup })
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateTrigger != null)
        {
            throw new ArgumentException($"同一個排程內有重複的觸發器識別：{duplicateTrigger.Key.TriggerGroup}/{duplicateTrigger.Key.TriggerName}。");
        }
    }
}
