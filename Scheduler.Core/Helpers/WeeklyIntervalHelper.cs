using System.Globalization;
using Quartz;

namespace Scheduler.Core.Helpers;

public static class WeeklyIntervalHelper
{
    public static DateTime GetSundayOfWeek(DateTime localDate)
    {
        return localDate.Date.AddDays(-(int)localDate.DayOfWeek);
    }

    public static bool IsActiveWeek(DateTime anchorSunday, int interval, DateTimeOffset scheduledFireTime)
    {
        if (interval <= 1)
        {
            return true;
        }

        var fireWeekSunday = GetSundayOfWeek(scheduledFireTime.ToLocalTime().Date);
        int weeksPassed = (int)Math.Round((fireWeekSunday - anchorSunday.Date).TotalDays / 7.0);
        int mod = ((weeksPassed % interval) + interval) % interval;
        return mod == 0;
    }

    public static DateTime ResolveAnchorSunday(JobDataMap dataMap, DateTimeOffset fallbackStart)
    {
        if (dataMap.ContainsKey("WeeklyAnchorDate"))
        {
            var raw = dataMap.GetString("WeeklyAnchorDate");
            if (DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return GetSundayOfWeek(parsed);
            }
        }

        return GetSundayOfWeek(fallbackStart.ToLocalTime().Date);
    }
}
