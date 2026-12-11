using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Core.Services;

/// <summary>
/// 比較更新前後的排程設定並產生管理記錄事件 140 的差異明細文字。
/// </summary>
public static class JobChangeDescriber
{
    public const int MaxFieldLength = 200;

    public static string? Describe(JobInfo before, ScheduleRequest after)
    {
        if (before == null) throw new ArgumentNullException(nameof(before));
        if (after == null) throw new ArgumentNullException(nameof(after));

        var lines = new List<string>();

        CompareString(lines, "描述", before.Description, after.Description);
        CompareString(lines, "執行檔", before.FileName, after.FileName);
        CompareString(lines, "引數", before.Arguments, after.Arguments);
        CompareString(lines, "開始於", before.WorkingDirectory, after.WorkingDirectory);
        CompareBool(lines, "隱藏視窗", before.IsHidden, after.IsHidden);
        CompareNullableInt(lines, "最大執行時間", NormalizePositive(before.MaxRunTimeSeconds), NormalizePositive(after.MaxRunTimeSeconds), emptyText: "不限");
        CompareBool(lines, "錯過盡快執行", before.MisfireActionFireAndProceed, after.MisfireActionFireAndProceed);
        CompareInt(lines, "補跑時間窗", before.MisfireGraceMinutes ?? 10, after.MisfireGraceMinutes ?? 10);
        CompareInt(lines, "失敗重試次數", before.RetryCount ?? 0, after.RetryCount ?? 0);
        CompareInt(lines, "重試間隔", before.RetryDelaySeconds ?? 60, after.RetryDelaySeconds ?? 60);
        CompareString(lines, "並發規則", NormalizeConcurrency(before.ConcurrencyRule), NormalizeConcurrency(after.ConcurrencyRule));
        CompareInt(lines, "保存輸出上限", before.MaxOutputKB ?? 16, after.MaxOutputKB ?? 16);
        CompareString(lines, "輸出編碼", NormalizeEncoding(before.OutputEncoding), NormalizeEncoding(after.OutputEncoding));
        CompareString(lines, "成功代碼", NormalizeSuccessCodes(before.SuccessExitCodes), NormalizeSuccessCodes(after.SuccessExitCodes));

        var triggerDiff = DescribeTriggers(before.Triggers, after.Triggers);
        if (!string.IsNullOrEmpty(triggerDiff))
        {
            lines.Add($"觸發程序：{triggerDiff}");
        }

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private static string? DescribeTriggers(IReadOnlyList<TriggerDto>? beforeTriggers, IReadOnlyList<TriggerDto>? afterTriggers)
    {
        var beforeList = beforeTriggers ?? Array.Empty<TriggerDto>();
        var afterList = afterTriggers ?? Array.Empty<TriggerDto>();

        var beforeMap = beforeList
            .Where(t => !string.IsNullOrWhiteSpace(t.TriggerName))
            .GroupBy(t => t.TriggerName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var afterMap = afterList
            .Where(t => !string.IsNullOrWhiteSpace(t.TriggerName))
            .GroupBy(t => t.TriggerName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var parts = new List<string>();

        foreach (var after in afterList)
        {
            if (string.IsNullOrWhiteSpace(after.TriggerName) || !beforeMap.TryGetValue(after.TriggerName, out var before))
            {
                parts.Add($"新增「{Truncate(TriggerDescriptionHelper.GetDescription(after))}」");
            }
            else if (!AreTriggersEqual(before, after))
            {
                var beforeDesc = Truncate(TriggerDescriptionHelper.GetDescription(before));
                var afterDesc = Truncate(TriggerDescriptionHelper.GetDescription(after));
                parts.Add($"修改「{beforeDesc}」→「{afterDesc}」");
            }
        }

        foreach (var before in beforeList)
        {
            if (!string.IsNullOrWhiteSpace(before.TriggerName) && !afterMap.ContainsKey(before.TriggerName))
            {
                parts.Add($"移除「{Truncate(TriggerDescriptionHelper.GetDescription(before))}」");
            }
        }

        return parts.Count == 0 ? null : string.Join("；", parts);
    }

    private static bool AreTriggersEqual(TriggerDto a, TriggerDto b)
    {
        return string.Equals(a.TriggerName ?? string.Empty, b.TriggerName ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(a.TriggerGroup ?? string.Empty, b.TriggerGroup ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(a.UiTabType ?? string.Empty, b.UiTabType ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(a.CronExpression ?? string.Empty, b.CronExpression ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(a.Description ?? string.Empty, b.Description ?? string.Empty, StringComparison.Ordinal)
            && NormalizeSeconds(a.StartAt) == NormalizeSeconds(b.StartAt)
            && NormalizeSeconds(a.EndAt) == NormalizeSeconds(b.EndAt)
            && (a.RepeatInterval ?? a.RepeatIntervalMinutes ?? 0) == (b.RepeatInterval ?? b.RepeatIntervalMinutes ?? 0)
            && string.Equals(NormalizeRepeatUnit(a), NormalizeRepeatUnit(b), StringComparison.Ordinal)
            && (a.RepeatDuration ?? 0) == (b.RepeatDuration ?? 0)
            && string.Equals(a.RepeatDurationUnit ?? string.Empty, b.RepeatDurationUnit ?? string.Empty, StringComparison.Ordinal)
            && (a.WeeklyInterval ?? 1) == (b.WeeklyInterval ?? 1)
            && (a.DailyInterval ?? 1) == (b.DailyInterval ?? 1)
            && (a.StartupDelaySeconds ?? 30) == (b.StartupDelaySeconds ?? 30);
    }

    private static string NormalizeRepeatUnit(TriggerDto t)
    {
        int val = t.RepeatInterval ?? t.RepeatIntervalMinutes ?? 0;
        if (val <= 0)
        {
            return string.Empty;
        }

        return string.IsNullOrWhiteSpace(t.RepeatIntervalUnit) ? "Minute" : t.RepeatIntervalUnit;
    }

    private static long? NormalizeSeconds(DateTimeOffset? value)
    {
        return value?.ToUnixTimeSeconds();
    }

    private static void CompareString(List<string> lines, string label, string? before, string? after)
    {
        var b = before ?? string.Empty;
        var a = after ?? string.Empty;
        if (!string.Equals(b, a, StringComparison.Ordinal))
        {
            lines.Add($"{label}：{FormatValue(b)} → {FormatValue(a)}");
        }
    }

    private static void CompareBool(List<string> lines, string label, bool before, bool after)
    {
        if (before != after)
        {
            lines.Add($"{label}：{(before ? "是" : "否")} → {(after ? "是" : "否")}");
        }
    }

    private static void CompareInt(List<string> lines, string label, int before, int after)
    {
        if (before != after)
        {
            lines.Add($"{label}：{before} → {after}");
        }
    }

    private static void CompareNullableInt(List<string> lines, string label, int? before, int? after, string emptyText)
    {
        if (before != after)
        {
            var bText = before.HasValue ? before.Value.ToString() : emptyText;
            var aText = after.HasValue ? after.Value.ToString() : emptyText;
            lines.Add($"{label}：{bText} → {aText}");
        }
    }

    private static int? NormalizePositive(int? value) => value is > 0 ? value : null;

    private static string NormalizeConcurrency(string? rule) =>
        string.IsNullOrWhiteSpace(rule) ? "Parallel" : rule.Trim();

    private static string NormalizeEncoding(string? encoding)
    {
        if (string.IsNullOrWhiteSpace(encoding)) return "OEM";
        var trimmed = encoding.Trim();
        if (string.Equals(trimmed, "UTF-8", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "UTF8", StringComparison.OrdinalIgnoreCase))
        {
            return "UTF8";
        }
        if (string.Equals(trimmed, "Big5", StringComparison.OrdinalIgnoreCase))
        {
            return "Big5";
        }
        return "OEM";
    }

    private static string NormalizeSuccessCodes(string? codes) =>
        string.IsNullOrWhiteSpace(codes) ? "0" : codes.Trim();

    private static string FormatValue(string value) =>
        string.IsNullOrEmpty(value) ? "(空白)" : Truncate(value);

    public static string Truncate(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= MaxFieldLength)
        {
            return value;
        }

        return value.Substring(0, MaxFieldLength) + "…";
    }
}
