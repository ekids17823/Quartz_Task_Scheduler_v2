using Quartz;
using Scheduler.Core.Models;

namespace Scheduler.Core.Helpers;

public static class TriggerValidationHelper
{
    public static bool IsOnStartup(TriggerDto? trigger) =>
        trigger != null && string.Equals(trigger.UiTabType?.Trim(), "OnStartup", StringComparison.OrdinalIgnoreCase);

    public static void ValidateTrigger(TriggerDto trigger)
    {
        if (trigger == null) throw new ArgumentException("觸發器資料不可空白。");
        if (string.IsNullOrWhiteSpace(trigger.TriggerName))
        {
            throw new ArgumentException("觸發器名稱不可空白。");
        }

        if (string.IsNullOrWhiteSpace(trigger.TriggerGroup))
        {
            throw new ArgumentException("觸發器群組不可空白。");
        }

        if (IsOnStartup(trigger))
        {
            int delay = trigger.StartupDelaySeconds ?? 30;
            if (delay < 0 || delay > 3600)
            {
                throw new ArgumentException("API 啟動延遲秒數必須介於 0 至 3600 秒之間。");
            }

            if (!string.IsNullOrWhiteSpace(trigger.CronExpression))
            {
                throw new ArgumentException("「API 啟動時」觸發程序不可設定 Cron 表達式。");
            }

            if ((trigger.RepeatInterval.HasValue && trigger.RepeatInterval.Value > 0)
                || (trigger.RepeatIntervalMinutes.HasValue && trigger.RepeatIntervalMinutes.Value > 0))
            {
                throw new ArgumentException("「API 啟動時」觸發程序不可設定重複間隔。");
            }

            if (trigger.RepeatDuration.HasValue
                || !string.IsNullOrWhiteSpace(trigger.RepeatDurationUnit)
                || trigger.DailyInterval.HasValue
                || trigger.WeeklyInterval.HasValue)
            {
                throw new ArgumentException("「API 啟動時」觸發程序不可設定週期或持續時間欄位。");
            }

            if (trigger.EndAt.HasValue)
            {
                throw new ArgumentException("「API 啟動時」觸發程序不可設定到期時間。");
            }

            return;
        }

        if (trigger.RepeatInterval.HasValue && trigger.RepeatInterval.Value <= 0)
        {
            throw new ArgumentException("重複間隔必須大於 0。");
        }

        if (trigger.RepeatIntervalMinutes.HasValue && trigger.RepeatIntervalMinutes.Value <= 0)
        {
            throw new ArgumentException("重複間隔（分鐘）必須大於 0。");
        }

        if (trigger.WeeklyInterval.HasValue && trigger.WeeklyInterval.Value <= 0)
        {
            throw new ArgumentException("每週間隔必須大於 0。");
        }

        if (trigger.DailyInterval.HasValue && trigger.DailyInterval.Value <= 0)
        {
            throw new ArgumentException("每天間隔天數必須大於 0。");
        }

        if (trigger.RepeatDuration.HasValue && trigger.RepeatDuration.Value <= 0)
        {
            throw new ArgumentException("重複持續時間必須大於 0。");
        }

        if (trigger.StartAt.HasValue && trigger.EndAt.HasValue && trigger.EndAt.Value <= trigger.StartAt.Value)
        {
            throw new ArgumentException("結束時間必須晚於開始時間。");
        }

        if (!string.IsNullOrWhiteSpace(trigger.RepeatIntervalUnit)
            && trigger.RepeatIntervalUnit is not ("Second" or "Minute" or "Hour" or "Day"))
        {
            throw new ArgumentException($"不支援的重複間隔單位：{trigger.RepeatIntervalUnit}。");
        }

        if (!string.IsNullOrWhiteSpace(trigger.RepeatDurationUnit)
            && trigger.RepeatDurationUnit is not ("Minute" or "Hour" or "Day"))
        {
            throw new ArgumentException($"不支援的持續時間單位：{trigger.RepeatDurationUnit}。");
        }

        if (string.Equals(trigger.UiTabType, "Weekly", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            throw new ArgumentException("每週排程至少須選取一天。");
        }

        if (!string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            if (!CronExpression.IsValidExpression(trigger.CronExpression))
            {
                throw new ArgumentException($"無效的 Cron 表達式：{trigger.CronExpression}。");
            }

            var cronParts = trigger.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cronParts.Length >= 4 && cronParts[3].Contains('L', StringComparison.OrdinalIgnoreCase) && cronParts[3].Contains(','))
            {
                throw new ArgumentException("每月日期不可同時選取「最後一天」與其他日期。");
            }
        }

        int repVal = trigger.RepeatInterval ?? trigger.RepeatIntervalMinutes ?? 0;
        if (repVal > 0 && !string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            var parts = trigger.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 6)
            {
                string dom = parts[3];
                string mon = parts[4];
                string dow = parts[5];
                bool hasSpecificDom = dom != "*" && dom != "?";
                bool hasSpecificMonth = mon != "*" && mon != "?";
                bool hasNthOrLastDow = dow.Contains('#') || (dow.Contains('L') && dow.Length > 1);

                if (hasSpecificDom || hasSpecificMonth || hasNthOrLastDow || (trigger.DailyInterval.HasValue && trigger.DailyInterval.Value > 1))
                {
                    throw new ArgumentException("每月排程與「每隔 N 天」排程目前不支援「重複工作每隔」，請改用多個觸發程序。");
                }

                // DailyTimeIntervalSchedule 只能表示單一起始時刻與明確的星期集合。
                if ((parts.Length > 6 && parts[6] != "*") || CronDays.Parse(dow).Length == 0
                    || parts.Take(3).Any(field => !int.TryParse(field, out _)))
                {
                    throw new ArgumentException("此 Cron 表達式不支援設定重複間隔。");
                }

                if (trigger.RepeatDuration.HasValue && trigger.RepeatDuration.Value > 0
                    && int.TryParse(parts[0], out int sec)
                    && int.TryParse(parts[1], out int min)
                    && int.TryParse(parts[2], out int hour))
                {
                    var startTimeOfDay = new TimeSpan(hour, min, sec);
                    var duration = trigger.RepeatDurationUnit switch
                    {
                        "Hour" => TimeSpan.FromHours(trigger.RepeatDuration.Value),
                        "Day" => TimeSpan.FromDays(trigger.RepeatDuration.Value),
                        _ => TimeSpan.FromMinutes(trigger.RepeatDuration.Value)
                    };

                    if (startTimeOfDay + duration > TimeSpan.FromHours(24))
                    {
                        throw new ArgumentException("每日重複的持續時間不可跨越午夜。");
                    }
                }
            }
        }
    }
}
