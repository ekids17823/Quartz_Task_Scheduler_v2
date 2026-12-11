using System;
using System.Collections.Generic;
using Scheduler.Core.Constants;

namespace Scheduler.Ui.Services;

/// <summary>
/// 提供執行紀錄查詢與單排程歷程共用的期間與結果篩選計算。
/// </summary>
public static class LogTimeRangeHelper
{
    public const string Today = "今天";
    public const string Last24Hours = "最近 24 小時";
    public const string Last7Days = "最近 7 天";
    public const string Last30Days = "最近 30 天";
    public const string CustomRange = "自訂起訖";

    public static IReadOnlyList<string> SingleJobOptions { get; } = new[]
    {
        Today,
        Last24Hours,
        Last7Days,
        Last30Days
    };

    public static IReadOnlyList<string> CrossJobOptions { get; } = new[]
    {
        Today,
        Last24Hours,
        Last7Days,
        Last30Days,
        CustomRange
    };

    public static IReadOnlyList<string> ResultFilterOptions { get; } = new[]
    {
        "全部",
        "失敗",
        "錯過",
        "略過",
        "成功"
    };

    public static (DateTime? FromUtc, DateTime? ToUtc) ResolvePresetRange(string? preset, DateTime? nowLocal = null)
    {
        var now = nowLocal ?? DateTime.Now;
        var toUtc = now.ToUniversalTime();
        return preset switch
        {
            Today => (now.Date.ToUniversalTime(), toUtc),
            Last24Hours => (toUtc.AddHours(-24), toUtc),
            Last7Days => (toUtc.AddDays(-7), toUtc),
            Last30Days => (toUtc.AddDays(-30), toUtc),
            _ => (toUtc.AddHours(-24), toUtc)
        };
    }

    public static int[]? ResolveEventIdsForResultFilter(string? resultFilter)
    {
        return resultFilter switch
        {
            "失敗" => new[] { SchedulerEventIds.ActionFailed, SchedulerEventIds.ActionStopped },
            "錯過" => new[] { SchedulerEventIds.ScheduleMissed, SchedulerEventIds.SkippedByMisfireGrace },
            "略過" => new[]
            {
                SchedulerEventIds.SkippedByConcurrency,
                SchedulerEventIds.SkippedByWeeklyInterval,
                SchedulerEventIds.SkippedByDisabled
            },
            "成功" => new[] { SchedulerEventIds.ActionCompleted },
            _ => null
        };
    }
}
