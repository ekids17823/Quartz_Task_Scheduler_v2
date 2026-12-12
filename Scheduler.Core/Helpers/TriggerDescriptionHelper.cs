using System;
using System.Linq;
using Scheduler.Core.Models;

namespace Scheduler.Core.Helpers;

public static class TriggerDescriptionHelper
{
    private static string FormatTime(DateTime value) =>
        value.ToString(value.Second == 0 ? "HH:mm" : "HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] MonthNames =
        ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly string[] MonthLabels =
        ["一月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "十二月"];

    private static string FormatMonth(string token)
    {
        int index = int.TryParse(token, out int number) ? number - 1 : Array.IndexOf(MonthNames, token);
        return index is >= 0 and < 12 ? MonthLabels[index] : "";
    }

    private static string FormatDays(DayOfWeek[] days)
    {
        if (days.Length == 7) return "每天";

        // 將跨週的連續區段放在一起，例如星期五至星期日。
        if (days.Length >= 3 && days[0] == DayOfWeek.Sunday && days[^1] == DayOfWeek.Saturday)
        {
            int split = days.Length - 1;
            while (split > 0 && days[split] - days[split - 1] == 1) split--;
            days = [.. days[split..], .. days[..split]];
        }

        var labels = new List<string>();
        for (int start = 0; start < days.Length;)
        {
            int end = start;
            while (end + 1 < days.Length && (days[end + 1] - days[end] + 7) % 7 == 1) end++;
            if (end - start >= 2)
                labels.Add($"{CronDays.Label(days[start])}至{CronDays.Label(days[end])}");
            else
                labels.AddRange(days[start..(end + 1)].Select(CronDays.Label));
            start = end + 1;
        }
        return string.Join("、", labels);
    }

    public static string GetDescription(TriggerDto trigger)
    {
        if (TriggerValidationHelper.IsOnStartup(trigger))
        {
            return $"API 啟動時（延遲 {trigger.StartupDelaySeconds ?? 30} 秒）";
        }

        string baseDesc = string.Empty;
        var st = trigger.StartAt?.ToLocalTime().DateTime;
        var start = st?.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture) ?? "現在";
        var time = st.HasValue ? FormatTime(st.Value) : "";

        if (string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            if (trigger.RepeatInterval.HasValue && trigger.RepeatInterval.Value > 0)
                baseDesc = $"從 {start} {time} 啟動循環";
            else
                baseDesc = $"於 {start} {time} 執行一次";
        }
        else
        {
            var parts = trigger.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 6)
            {
                var hourStr = parts[2];
                var minStr = parts[1];
                var secStr = parts[0];
                string exactTime = time; 
                if (int.TryParse(hourStr, out int h) && int.TryParse(minStr, out int m) && int.TryParse(secStr, out int s))
                {
                    var dt = DateTime.Today.AddHours(h).AddMinutes(m).AddSeconds(s);
                    exactTime = FormatTime(dt);
                }
                
                var dom = parts[3];
                var mth = parts[4];
                var dow = parts[5].ToUpperInvariant();

                // 處理月份翻譯
                string monthPrefix = "每個月";
                if (mth != "*" && mth != "?")
                {
                    var months = mth.ToUpperInvariant().Split(',')
                        .Select(item => string.Join("至", item.Split('-').Select(FormatMonth))).ToArray();
                    if (months.Any(item => item.Length == 0 || item.StartsWith('至') || item.EndsWith('至')))
                        return "自訂排程";
                    monthPrefix = string.Join("、", months);
                }

                var scope = monthPrefix == "每個月" ? "" : monthPrefix + "，";
                if (dom.StartsWith("1/"))
                {
                    int interval = 1;
                    if (int.TryParse(dom.Substring(2), out int i)) interval = i;
                    if (interval == 1) baseDesc = $"從 {start} 開始，{scope}於每天的 {exactTime}";
                    else baseDesc = $"從 {start} 開始，{scope}每隔 {interval} 天的 {exactTime}";
                }
                else if (trigger.DailyInterval.HasValue && trigger.DailyInterval.Value > 1 && (dom == "*" || dom == "?") && (dow == "?" || dow == "*"))
                {
                    baseDesc = $"從 {start} 開始，{scope}每隔 {trigger.DailyInterval.Value} 天的 {exactTime}";
                }
                else if ((dom == "*" || dom == "?") && !dow.Contains("#") && !(dow.Length > 1 && dow.EndsWith("L")) && dow != "?" && dow != "*") 
                {
                    var days = CronDays.Parse(dow);
                    if (days.Length == 0) return "自訂排程";
                    var prefix = trigger.WeeklyInterval is > 1 ? $"每隔 {trigger.WeeklyInterval} 個星期的 "
                        : days.Length == 7 ? "於" : "每個星期的 ";
                    baseDesc = $"從 {start} 開始，{scope}{prefix}{FormatDays(days)} 的 {exactTime}";
                }
                else if (dom != "*" && dom != "?") 
                {
                    string domDesc = dom == "L" ? "最後一天" : $"第 {dom.Replace(",", "、")} 天";
                    baseDesc = $"從 {start} 開始，於 {monthPrefix} 的 {domDesc} 的 {exactTime}";
                }
                else if (dow.Contains("#") || dow.Contains("L") && dow.Length > 1)
                {
                    string seq = "", dowDesc = "";
                    if (dow.EndsWith("L")) seq = "最後一個";
                    else if (dow.EndsWith("#1")) seq = "第一個";
                    else if (dow.EndsWith("#2")) seq = "第二個";
                    else if (dow.EndsWith("#3")) seq = "第三個";
                    else if (dow.EndsWith("#4")) seq = "第四個";
                    else if (dow.EndsWith("#5")) seq = "第五個";
                    
                    var day = CronDays.Parse(dow.Split('#')[0].TrimEnd('L'));
                    if (day.Length == 1) dowDesc = CronDays.Label(day[0]);

                    baseDesc = $"從 {start} 開始，於 {monthPrefix} 的 {seq} {dowDesc} 的 {exactTime}";
                }
                else 
                {
                    baseDesc = $"從 {start} 開始，{scope}於每天的 {exactTime}";
                }
            }
            else
            {
                var custom = System.Text.RegularExpressions.Regex.Replace(trigger.CronExpression,
                    @"(?<![A-Za-z])[A-Za-z]{3}(?=[Ll]?([^A-Za-z]|$))", match =>
                    {
                        var month = FormatMonth(match.Value.ToUpperInvariant());
                        if (month.Length > 0) return month;
                        var days = CronDays.Parse(match.Value);
                        return days.Length == 1 ? CronDays.Label(days[0]) : match.Value;
                    });
                baseDesc = $"自訂排程 ({custom})";
            }
        }

        int repVal = trigger.RepeatInterval ?? trigger.RepeatIntervalMinutes ?? 0;
        if (repVal > 0)
        {
            string label = trigger.RepeatIntervalUnit switch
            {
                "Second" => "秒",
                "Hour" => "小時",
                "Day" => "天",
                _ => "分鐘"
            };
            baseDesc += $" - 觸發之後，每 {repVal} {label}便重複一次";
            
            if (trigger.RepeatDuration.HasValue && trigger.RepeatDuration.Value > 0)
            {
                string durLabel = trigger.RepeatDurationUnit == "Minute" ? "分鐘" : (trigger.RepeatDurationUnit == "Hour" ? "小時" : "天");
                baseDesc += $"，持續 {trigger.RepeatDuration.Value} {durLabel}";
            }
            baseDesc += "。";
        }

        return baseDesc;
    }

    public static string GetTriggerType(TriggerDto trigger)
    {
        if (TriggerValidationHelper.IsOnStartup(trigger))
        {
            return "API 啟動時";
        }

        if (string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            if (trigger.UiTabType == "OneTime") return "僅一次";
            if (trigger.UiTabType == "Interval") return "定期循環";
            
            int repVal = trigger.RepeatInterval ?? trigger.RepeatIntervalMinutes ?? 0;
            if (repVal > 0) return "定期循環";
            return "僅一次";
        }
        var parts = trigger.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 6) {
            var dom = parts[3]; var dow = parts[5].ToUpperInvariant();
            
            if (dom.StartsWith("1/")) return "每天";
            if ((dom == "*" || dom == "?") && (dow == "*" || dow == "?")) return "每天";
            
            // 如果是每月設定「於」某週星期幾，dow 會包含 # (例如 SUN#1) 或是 L (例如 SUNL)
            if (dom == "?" && (dow.Contains("#") || dow.Contains("L") && dow.Length > 1)) return "每月";
            
            // 如果指定具體天數 (例如 1 或是 1,15)，且 dom 不是 * 或 ?
            if (dom != "*" && dom != "?" && !dom.Contains("/")) return "每月";
            
            // 若上面都不符合但 dow 有指定天數，代表每週
            if (dow != "*" && dow != "?") return "每週";
        }
        return "自訂排程";
    }
}
