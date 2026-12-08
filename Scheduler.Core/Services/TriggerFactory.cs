using Quartz;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Core.Services;

public interface ITriggerFactory
{
    ITrigger? BuildForCreate(JobKey jobKey, TriggerDto triggerDto, bool misfireActionFireAndProceed, DateTimeOffset? now = null, int misfireGraceMinutes = 10);
    ITrigger? BuildForResume(JobKey jobKey, TriggerDto triggerDto, bool misfireActionFireAndProceed, DateTimeOffset? now = null);
}

public class TriggerFactory : ITriggerFactory
{
    private static readonly TimeSpan SafetyDelay = TimeSpan.FromSeconds(2);

    public ITrigger? BuildForCreate(JobKey jobKey, TriggerDto triggerDto, bool misfireActionFireAndProceed, DateTimeOffset? now = null, int misfireGraceMinutes = 10)
    {
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var tb = CreateBaseBuilder(jobKey, triggerDto, effectiveNow);
        int repVal = triggerDto.RepeatInterval ?? triggerDto.RepeatIntervalMinutes ?? 0;
        string repUnit = string.IsNullOrWhiteSpace(triggerDto.RepeatIntervalUnit) ? "Minute" : triggerDto.RepeatIntervalUnit;

        if (!ApplySchedule(tb, triggerDto, repVal, repUnit, misfireActionFireAndProceed, skipPastOneTimeWithoutMisfire: true, effectiveNow, misfireGraceMinutes))
        {
            return null;
        }

        var builtTrigger = tb.Build();

        if (!misfireActionFireAndProceed)
        {
            return MovePastStartToNextFutureFire(tb, builtTrigger, effectiveNow);
        }

        return LimitSimpleMisfireCatchUp(tb, builtTrigger, effectiveNow);
    }

    public ITrigger? BuildForResume(JobKey jobKey, TriggerDto triggerDto, bool misfireActionFireAndProceed, DateTimeOffset? now = null)
    {
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var tb = CreateBaseBuilder(jobKey, triggerDto, effectiveNow);
        int repVal = triggerDto.RepeatInterval ?? triggerDto.RepeatIntervalMinutes ?? 0;
        string repUnit = string.IsNullOrWhiteSpace(triggerDto.RepeatIntervalUnit) ? "Minute" : triggerDto.RepeatIntervalUnit;

        if (!ApplySchedule(tb, triggerDto, repVal, repUnit, misfireActionFireAndProceed, skipPastOneTimeWithoutMisfire: false, effectiveNow, misfireGraceMinutes: 0))
        {
            return null;
        }

        var builtTrigger = tb.Build();
        var nextFire = builtTrigger.GetFireTimeAfter(effectiveNow.Add(SafetyDelay));
        if (!nextFire.HasValue)
        {
            return null;
        }

        tb.StartAt(nextFire.Value);
        return tb.Build();
    }

    private static TriggerBuilder CreateBaseBuilder(JobKey jobKey, TriggerDto triggerDto, DateTimeOffset now)
    {
        var triggerKey = new TriggerKey(triggerDto.TriggerName, triggerDto.TriggerGroup);
        var tb = TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .WithDescription(triggerDto.Description);

        if (triggerDto.StartAt.HasValue)
        {
            tb.StartAt(triggerDto.StartAt.Value);
        }

        if (triggerDto.EndAt.HasValue)
        {
            tb.EndAt(triggerDto.EndAt.Value);
        }
        else if (string.IsNullOrWhiteSpace(triggerDto.CronExpression)
            && triggerDto.RepeatDuration.HasValue
            && triggerDto.RepeatDuration.Value > 0)
        {
            DateTimeOffset baseStart = triggerDto.StartAt ?? now;
            tb.EndAt(baseStart.Add(ToTimeSpan(triggerDto.RepeatDuration.Value, triggerDto.RepeatDurationUnit)));
        }

        int repVal = triggerDto.RepeatInterval ?? triggerDto.RepeatIntervalMinutes ?? 0;
        string repUnit = string.IsNullOrWhiteSpace(triggerDto.RepeatIntervalUnit) ? "Minute" : triggerDto.RepeatIntervalUnit;
        if (repVal > 0)
        {
            tb.UsingJobData("RepeatInterval", repVal.ToString());
            tb.UsingJobData("RepeatIntervalUnit", repUnit);
        }

        if (triggerDto.WeeklyInterval.HasValue && triggerDto.WeeklyInterval.Value > 1)
        {
            tb.UsingJobData("WeeklyInterval", triggerDto.WeeklyInterval.Value.ToString());
            var anchorLocal = (triggerDto.StartAt ?? now).ToLocalTime().Date;
            var anchorSunday = WeeklyIntervalHelper.GetSundayOfWeek(anchorLocal);
            tb.UsingJobData("WeeklyAnchorDate", anchorSunday.ToString("yyyy-MM-dd"));
        }

        if (triggerDto.DailyInterval.HasValue && triggerDto.DailyInterval.Value > 1)
        {
            tb.UsingJobData("DailyInterval", triggerDto.DailyInterval.Value.ToString());
        }

        return tb;
    }

    private static int ResolveDailyInterval(TriggerDto triggerDto)
    {
        if (triggerDto.DailyInterval.HasValue && triggerDto.DailyInterval.Value > 1)
        {
            return triggerDto.DailyInterval.Value;
        }

        if (!string.IsNullOrWhiteSpace(triggerDto.CronExpression))
        {
            var parts = triggerDto.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4 && parts[3].StartsWith("1/") && int.TryParse(parts[3].Substring(2), out int parsed) && parsed > 1)
            {
                return parsed;
            }
        }

        return 1;
    }

    private static bool ApplySchedule(
        TriggerBuilder tb,
        TriggerDto triggerDto,
        int repVal,
        string repUnit,
        bool misfireActionFireAndProceed,
        bool skipPastOneTimeWithoutMisfire,
        DateTimeOffset now,
        int misfireGraceMinutes)
    {
        if (!string.IsNullOrWhiteSpace(triggerDto.CronExpression) || (triggerDto.DailyInterval.HasValue && triggerDto.DailyInterval.Value > 1))
        {
            int dailyInterval = ResolveDailyInterval(triggerDto);
            if (dailyInterval > 1 && repVal <= 0)
            {
                var baseStart = (triggerDto.StartAt ?? now).ToLocalTime();
                if (!string.IsNullOrWhiteSpace(triggerDto.CronExpression))
                {
                    var parts = triggerDto.CronExpression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3
                        && int.TryParse(parts[0], out int sec)
                        && int.TryParse(parts[1], out int min)
                        && int.TryParse(parts[2], out int hour))
                    {
                        baseStart = new DateTimeOffset(baseStart.Date.AddHours(hour).AddMinutes(min).AddSeconds(sec), baseStart.Offset);
                    }
                }

                tb.StartAt(baseStart);
                tb.WithCalendarIntervalSchedule(x =>
                {
                    x.WithIntervalInDays(dailyInterval);
                    if (misfireActionFireAndProceed) x.WithMisfireHandlingInstructionFireAndProceed();
                    else x.WithMisfireHandlingInstructionDoNothing();
                });
                return true;
            }

            ApplyCronOrDailySchedule(tb, triggerDto, repVal, repUnit, misfireActionFireAndProceed);
            return true;
        }

        if (repVal > 0)
        {
            var interval = ToRepeatIntervalTimeSpan(repVal, repUnit, allowDay: true);
            tb.WithSimpleSchedule(x =>
            {
                x.WithInterval(interval).RepeatForever();

                if (misfireActionFireAndProceed) x.WithMisfireHandlingInstructionNowWithExistingCount();
                else x.WithMisfireHandlingInstructionNextWithExistingCount();
            });
            return true;
        }

        if (skipPastOneTimeWithoutMisfire
            && !misfireActionFireAndProceed
            && triggerDto.StartAt.HasValue
            && triggerDto.StartAt.Value < now)
        {
            return false;
        }

        if (skipPastOneTimeWithoutMisfire
            && misfireActionFireAndProceed
            && misfireGraceMinutes > 0
            && triggerDto.StartAt.HasValue
            && triggerDto.StartAt.Value < now - TimeSpan.FromMinutes(misfireGraceMinutes))
        {
            return false;
        }

        tb.WithSimpleSchedule(x =>
        {
            x.WithRepeatCount(0);
            if (misfireActionFireAndProceed) x.WithMisfireHandlingInstructionFireNow();
            else x.WithMisfireHandlingInstructionNextWithRemainingCount();
        });
        return true;
    }

    private static ITrigger MovePastStartToNextFutureFire(TriggerBuilder tb, ITrigger builtTrigger, DateTimeOffset now)
    {
        if (builtTrigger.StartTimeUtc <= now)
        {
            var nextFire = builtTrigger.GetFireTimeAfter(now.Add(SafetyDelay));
            if (nextFire.HasValue)
            {
                tb.StartAt(nextFire.Value);
                return tb.Build();
            }
        }

        return builtTrigger;
    }

    private static ITrigger LimitSimpleMisfireCatchUp(TriggerBuilder tb, ITrigger builtTrigger, DateTimeOffset now)
    {
        if (builtTrigger is not ISimpleTrigger simpleTrigger || simpleTrigger.StartTimeUtc >= now)
        {
            return builtTrigger;
        }

        var interval = simpleTrigger.RepeatInterval;
        if (interval.TotalMilliseconds <= 0)
        {
            return builtTrigger;
        }

        long diffMs = (long)(now - simpleTrigger.StartTimeUtc).TotalMilliseconds;
        long skipCounts = diffMs / (long)interval.TotalMilliseconds;
        if (skipCounts <= 0)
        {
            return builtTrigger;
        }

        tb.StartAt(simpleTrigger.StartTimeUtc.AddMilliseconds(skipCounts * interval.TotalMilliseconds));
        return tb.Build();
    }

    private static void ApplyCronOrDailySchedule(TriggerBuilder tb, TriggerDto triggerDto, int repVal, string repUnit, bool misfireActionFireAndProceed)
    {
        if (repVal > 0)
        {
            var interval = ToRepeatIntervalTimeSpan(repVal, repUnit, allowDay: false);
            var parts = triggerDto.CronExpression!.Split(' ');
            if (parts.Length >= 6
                && int.TryParse(parts[0], out int sec)
                && int.TryParse(parts[1], out int min)
                && int.TryParse(parts[2], out int hour))
            {
                string dow = parts[5];
                tb.WithDailyTimeIntervalSchedule(x =>
                {
                    if (repUnit == "Second") x.WithIntervalInSeconds(repVal);
                    else if (repUnit == "Hour") x.WithIntervalInHours(repVal);
                    else x.WithIntervalInMinutes(repVal);

                    x.StartingDailyAt(new TimeOfDay(hour, min, sec));

                    if (triggerDto.RepeatDuration.HasValue && triggerDto.RepeatDuration.Value > 0)
                    {
                        var startDt = DateTime.Today.AddHours(hour).AddMinutes(min).AddSeconds(sec);
                        var endDt = startDt.Add(ToTimeSpan(triggerDto.RepeatDuration.Value, triggerDto.RepeatDurationUnit));
                        x.EndingDailyAt(endDt.Date > startDt.Date
                            ? new TimeOfDay(23, 59, 59)
                            : new TimeOfDay(endDt.Hour, endDt.Minute, endDt.Second));
                    }

                    ApplyDaysOfWeek(x, dow);
                    if (misfireActionFireAndProceed) x.WithMisfireHandlingInstructionFireAndProceed();
                    else x.WithMisfireHandlingInstructionDoNothing();
                });
                return;
            }
        }

        tb.WithCronSchedule(triggerDto.CronExpression!, x =>
        {
            if (misfireActionFireAndProceed) x.WithMisfireHandlingInstructionFireAndProceed();
            else x.WithMisfireHandlingInstructionDoNothing();
        });
    }

    private static void ApplyDaysOfWeek(DailyTimeIntervalScheduleBuilder builder, string dow)
    {
        if (dow == "?" || dow == "*")
        {
            builder.OnEveryDay();
            return;
        }

        var days = new List<DayOfWeek>();
        if (dow.Contains("SUN")) days.Add(DayOfWeek.Sunday);
        if (dow.Contains("MON")) days.Add(DayOfWeek.Monday);
        if (dow.Contains("TUE")) days.Add(DayOfWeek.Tuesday);
        if (dow.Contains("WED")) days.Add(DayOfWeek.Wednesday);
        if (dow.Contains("THU")) days.Add(DayOfWeek.Thursday);
        if (dow.Contains("FRI")) days.Add(DayOfWeek.Friday);
        if (dow.Contains("SAT")) days.Add(DayOfWeek.Saturday);

        if (days.Count > 0) builder.OnDaysOfTheWeek(days.ToArray());
        else builder.OnEveryDay();
    }

    /// <summary>
    /// 將重複間隔與單位字串轉換為 TimeSpan；未知單位時拋出 ArgumentException。
    /// </summary>
    private static TimeSpan ToRepeatIntervalTimeSpan(int value, string unit, bool allowDay)
    {
        return unit switch
        {
            "Second" => TimeSpan.FromSeconds(value),
            "Minute" => TimeSpan.FromMinutes(value),
            "Hour" => TimeSpan.FromHours(value),
            "Day" when allowDay => TimeSpan.FromHours(value * 24),
            _ => throw new ArgumentException($"不支援的重複間隔單位：{unit}。")
        };
    }

    private static TimeSpan ToTimeSpan(int value, string? unit)
    {
        return unit switch
        {
            null or "" or "Minute" => TimeSpan.FromMinutes(value),
            "Hour" => TimeSpan.FromHours(value),
            "Day" => TimeSpan.FromDays(value),
            _ => throw new ArgumentException($"不支援的持續時間單位：{unit}。")
        };
    }
}
