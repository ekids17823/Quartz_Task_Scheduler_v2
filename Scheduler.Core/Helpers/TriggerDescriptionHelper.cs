using System;
using System.Linq;
using Scheduler.Core.Models;

namespace Scheduler.Core.Helpers;

public static class TriggerDescriptionHelper
{
    private static string FormatTime(TimeOnly value) =>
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

    private static int[] ExpandTimeField(string field, int limit)
    {
        var values = new SortedSet<int>();
        foreach (var token in field.Split(','))
        {
            var parts = token.Split('/');
            int step = 1;
            if (parts.Length > 2 || (parts.Length == 2 &&
                (!int.TryParse(parts[1], out step) || step < 1 || step >= limit))) return [];

            int first = 0, last = limit - 1;
            if (parts[0] != "*")
            {
                var bounds = parts[0].Split('-');
                if (bounds.Length > 2 || !int.TryParse(bounds[0], out first) || first < 0 || first >= limit)
                    return [];
                if (bounds.Length == 2)
                {
                    if (!int.TryParse(bounds[1], out last) || last < first || last >= limit) return [];
                }
                else if (parts.Length == 1) last = first;
            }
            for (int i = first; i <= last; i += step) values.Add(i);
        }
        return values.ToArray();
    }

    private static string? DescribeCronTime(string[] parts, string period, string separator)
    {
        var seconds = ExpandTimeField(parts[0], 60);
        var minutes = ExpandTimeField(parts[1], 60);
        var hours = ExpandTimeField(parts[2], 24);
        int count = seconds.Length * minutes.Length * hours.Length;
        if (count == 0) return null;

        bool repeating = parts.Take(3).Any(field => field.IndexOfAny(['*', '-', '/']) >= 0);
        if (!repeating || count == 1)
        {
            if (count > 4) return $"{period} {count} 次";
            var times = from h in hours from m in minutes from s in seconds
                        select FormatTime(new TimeOnly(h, m, s));
            if (period == "每天") period = "於每天";
            return $"{period}{separator}的 {string.Join("、", times)}";
        }

        // 僅在整段時間內間距一致時顯示固定週期，避免跨小時後的間距被誤述。
        if (seconds.Length != 1) return null;
        var stamps = (from h in hours from m in minutes select h * 60 + m).ToArray();
        int interval = stamps[1] - stamps[0];
        for (int i = 2; i < stamps.Length; i++)
            if (stamps[i] - stamps[i - 1] != interval) return null;

        var prefix = period == "每天" ? "" : period + "，";
        if (hours.Length == 24 && minutes.Length == 1 && seconds[0] == 0)
            return $"{prefix}每小時的第 {minutes[0]} 分";

        var frequency = interval switch
        {
            1 => "每分鐘",
            60 => "每小時",
            _ when interval % 60 == 0 => $"每 {interval / 60} 小時",
            _ => $"每 {interval} 分鐘"
        };
        if (seconds[0] == 0 && stamps[0] == 0 && stamps[^1] + interval == 1440)
            return prefix + frequency;

        var start = FormatTime(new TimeOnly(hours[0], minutes[0], seconds[0]));
        var end = FormatTime(new TimeOnly(hours[^1], minutes[^1], seconds[0]));
        return $"{period} {start}～{end} {frequency}";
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
        var time = st.HasValue ? FormatTime(TimeOnly.FromDateTime(st.Value)) : "";

        if (string.IsNullOrWhiteSpace(trigger.CronExpression))
        {
            if ((trigger.RepeatInterval ?? trigger.RepeatIntervalMinutes) is > 0)
                baseDesc = $"從 {start} {time} 啟動循環";
            else
                baseDesc = $"於 {start} {time} 執行一次";
        }
        else
        {
            var parts = trigger.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string? summary = null;
            if (parts.Length >= 6)
            {
                string period;
                string separator = "";
                var dom = parts[3].ToUpperInvariant();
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
                    if (interval == 1) period = "每天";
                    else period = $"每隔 {interval} 天";
                }
                else if (trigger.DailyInterval.HasValue && trigger.DailyInterval.Value > 1 && (dom == "*" || dom == "?") && (dow == "?" || dow == "*"))
                {
                    period = $"每隔 {trigger.DailyInterval.Value} 天";
                }
                else if ((dom == "*" || dom == "?") && !dow.Contains("#") && !(dow.Length > 1 && dow.EndsWith("L")) && dow != "?" && dow != "*") 
                {
                    var days = CronDays.Parse(dow);
                    if (days.Length == 0) return "自訂排程";
                    var prefix = trigger.WeeklyInterval is > 1 ? $"每隔 {trigger.WeeklyInterval} 個星期的 "
                        : days.Length == 7 ? "" : "每個星期的 ";
                    period = prefix + FormatDays(days);
                    if (days.Length != 7) separator = " ";
                }
                else if (dom != "*" && dom != "?") 
                {
                    string domDesc = dom switch
                    {
                        "L" => "最後一天",
                        "LW" => "最後一個工作日（週一至週五）",
                        _ when dom.EndsWith('W') && int.TryParse(dom[..^1], out int date)
                            => $"最接近 {date} 日的工作日（週一至週五）",
                        _ => $"第 {dom.Replace(",", "、")} 天"
                    };
                    scope = "";
                    separator = " ";
                    period = $"於 {monthPrefix} 的 {domDesc}";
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

                    scope = "";
                    separator = " ";
                    period = $"於 {monthPrefix} 的 {seq} {dowDesc}";
                }
                else 
                {
                    period = "每天";
                }
                var description = DescribeCronTime(parts, period, separator);
                if (parts.Length > 6 && parts[6] != "*") scope = $"{parts[6]} 年，{scope}";
                if (description != null) summary = $"從 {start} 開始，{scope}{description}";
            }
            if (summary != null)
                baseDesc = summary;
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
                string durLabel = trigger.RepeatDurationUnit is null or "" or "Minute" ? "分鐘" : (trigger.RepeatDurationUnit == "Hour" ? "小時" : "天");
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
            var dom = parts[3].ToUpperInvariant(); var dow = parts[5].ToUpperInvariant();
            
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
