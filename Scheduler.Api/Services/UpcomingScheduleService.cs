using System.Text.Json;
using Quartz;
using Quartz.Impl.Matchers;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Api.Services;

public interface IUpcomingScheduleService
{
    Task<UpcomingScheduleResponse> GetUpcomingAsync(
        int hours = 24,
        DateTimeOffset? nowOverride = null,
        CancellationToken cancellationToken = default);
}

public sealed class UpcomingScheduleService : IUpcomingScheduleService
{
    public const int MaxPerTrigger = 500;
    public const int MaxTotalItems = 5000;
    private const int MaxRawStepsPerTrigger = 20000;

    private readonly ISchedulerFactory _schedulerFactory;

    public UpcomingScheduleService(ISchedulerFactory schedulerFactory)
    {
        _schedulerFactory = schedulerFactory;
    }

    public async Task<UpcomingScheduleResponse> GetUpcomingAsync(
        int hours = 24,
        DateTimeOffset? nowOverride = null,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = (nowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var toUtc = nowUtc.AddHours(hours);
        var response = new UpcomingScheduleResponse
        {
            FromUtc = nowUtc.UtcDateTime,
            ToUtc = toUtc.UtcDateTime
        };

        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var jobKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        var items = new List<UpcomingOccurrenceDto>();
        bool truncated = false;

        foreach (var jobKey in jobKeys)
        {
            if (SystemJobs.IsSystemJob(jobKey))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var detail = await scheduler.GetJobDetail(jobKey, cancellationToken);
            if (detail == null || detail.JobDataMap.GetBoolOrDefault("IsDisabled", false))
            {
                continue;
            }

            var originalMap = ReadOriginalTriggersMap(detail);
            var triggers = await scheduler.GetTriggersOfJob(jobKey, cancellationToken);
            foreach (var trigger in triggers)
            {
                if (string.Equals(trigger.Key.Group, SystemJobs.SystemStartupTriggerGroup, StringComparison.Ordinal)
                    || string.Equals(trigger.Key.Group, SystemJobs.SystemRetryTriggerGroup, StringComparison.Ordinal))
                {
                    continue;
                }

                originalMap.TryGetValue(trigger.Key.Name, out var origDto);
                if (TriggerValidationHelper.IsOnStartup(origDto))
                {
                    continue;
                }

                var triggerState = await scheduler.GetTriggerState(trigger.Key, cancellationToken);
                if (triggerState == TriggerState.Paused)
                {
                    continue;
                }

                string description = ResolveDescription(trigger, origDto);
                int weeklyInterval = trigger.JobDataMap.GetNullableInt("WeeklyInterval") ?? origDto?.WeeklyInterval ?? 1;
                DateTime anchorSunday = weeklyInterval > 1
                    ? WeeklyIntervalHelper.ResolveAnchorSunday(trigger.JobDataMap, origDto?.StartAt ?? trigger.StartTimeUtc)
                    : default;

                DateTimeOffset cursor = nowUtc.AddTicks(-1);
                int triggerCount = 0;
                int steps = 0;
                while (steps < MaxRawStepsPerTrigger)
                {
                    steps++;
                    var nextFire = trigger.GetFireTimeAfter(cursor);
                    if (!nextFire.HasValue || nextFire.Value > toUtc)
                    {
                        break;
                    }

                    cursor = nextFire.Value;
                    if (weeklyInterval > 1 && !WeeklyIntervalHelper.IsActiveWeek(anchorSunday, weeklyInterval, nextFire.Value))
                    {
                        continue;
                    }

                    if (triggerCount >= MaxPerTrigger)
                    {
                        truncated = true;
                        break;
                    }

                    triggerCount++;
                    items.Add(new UpcomingOccurrenceDto
                    {
                        JobGroup = jobKey.Group,
                        JobName = jobKey.Name,
                        TriggerName = trigger.Key.Name,
                        TriggerDescription = description,
                        FireTimeUtc = nextFire.Value.UtcDateTime
                    });
                }
            }
        }

        items.Sort((a, b) =>
        {
            int cmp = a.FireTimeUtc.CompareTo(b.FireTimeUtc);
            if (cmp != 0) return cmp;
            cmp = string.Compare(a.JobGroup, b.JobGroup, StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
            return string.Compare(a.JobName, b.JobName, StringComparison.OrdinalIgnoreCase);
        });

        if (items.Count > MaxTotalItems)
        {
            truncated = true;
            items = items.GetRange(0, MaxTotalItems);
        }

        response.Truncated = truncated;
        response.Items = items;
        return response;
    }

    private static Dictionary<string, TriggerDto> ReadOriginalTriggersMap(IJobDetail detail)
    {
        var map = new Dictionary<string, TriggerDto>(StringComparer.Ordinal);
        var rawJson = detail.JobDataMap.GetStringOrDefault("OriginalTriggers");
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return map;
        }

        try
        {
            var list = JsonSerializer.Deserialize<List<TriggerDto>>(rawJson);
            if (list != null)
            {
                foreach (var t in list)
                {
                    if (!string.IsNullOrWhiteSpace(t.TriggerName))
                    {
                        map[t.TriggerName] = t;
                    }
                }
            }
        }
        catch
        {
        }

        return map;
    }

    private static string ResolveDescription(ITrigger trigger, TriggerDto? origDto)
    {
        if (origDto != null)
        {
            var text = TriggerDescriptionHelper.GetDescription(origDto);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        if (!string.IsNullOrWhiteSpace(trigger.Description))
        {
            return trigger.Description;
        }

        if (trigger is ICronTrigger cron && !string.IsNullOrWhiteSpace(cron.CronExpressionString))
        {
            return cron.CronExpressionString;
        }

        return "已排程觸發";
    }
}
