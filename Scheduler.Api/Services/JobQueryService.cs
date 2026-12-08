using Quartz;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;

namespace Scheduler.Api.Services;

public interface IJobQueryService
{
    Task<List<JobInfo>> GetAllJobsAsync(CancellationToken cancellationToken = default);
}

public class JobQueryService : IJobQueryService
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly IJobLogQueryService _jobLogQueryService;

    public JobQueryService(ISchedulerFactory schedulerFactory, IJobLogQueryService jobLogQueryService)
    {
        _schedulerFactory = schedulerFactory;
        _jobLogQueryService = jobLogQueryService;
    }

    public async Task<List<JobInfo>> GetAllJobsAsync(CancellationToken cancellationToken = default)
    {
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var jobKeys = await scheduler.GetJobKeys(global::Quartz.Impl.Matchers.GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        var executingJobs = await scheduler.GetCurrentlyExecutingJobs(cancellationToken);
        var jobs = new List<JobInfo>();
        var runSummary = await _jobLogQueryService.GetRunSummaryAsync(cancellationToken);

        foreach (var jobKey in jobKeys)
        {
            if (jobKey.Name == "System_LogCleanup")
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var detail = await scheduler.GetJobDetail(jobKey, cancellationToken);
            if (detail == null)
            {
                continue;
            }

            var triggers = await scheduler.GetTriggersOfJob(jobKey, cancellationToken);
            bool isRunning = executingJobs.Any(x => x.JobDetail.Key.Equals(jobKey));
            bool isDisabled = detail.JobDataMap.ContainsKey("IsDisabled")
                && bool.TryParse(detail.JobDataMap.GetString("IsDisabled"), out var disabled)
                && disabled;

            var jobInfo = CreateJobInfo(jobKey, detail, isRunning, isDisabled);
            string summaryKey = $"{jobKey.Group}::{jobKey.Name}";
            DateTime? jobLastRunTime = runSummary.LastRunTimes.TryGetValue(summaryKey, out var outDt) ? outDt.ToLocalTime() : null;

            var originalTriggers = ReadOriginalTriggers(detail);
            if (originalTriggers.Count > 0)
            {
                await AddOriginalTriggersAsync(scheduler, triggers, jobInfo, originalTriggers, jobLastRunTime, cancellationToken);
            }
            else
            {
                await AddLiveTriggersAsync(scheduler, triggers, jobInfo, jobLastRunTime, cancellationToken);
            }

            jobInfo.LastRunResult = runSummary.LastRunResults.TryGetValue(summaryKey, out var result) ? result : null;
            jobs.Add(jobInfo);
        }

        return jobs;
    }

    private static JobInfo CreateJobInfo(JobKey jobKey, IJobDetail detail, bool isRunning, bool isDisabled)
    {
        var jobInfo = new JobInfo
        {
            JobName = jobKey.Name,
            JobGroup = jobKey.Group,
            Description = detail.Description,
            FileName = detail.JobDataMap.ContainsKey("FileName") ? detail.JobDataMap.GetString("FileName") : null,
            Arguments = detail.JobDataMap.ContainsKey("Arguments") ? detail.JobDataMap.GetString("Arguments") : null,
            WorkingDirectory = detail.JobDataMap.ContainsKey("WorkingDirectory") ? detail.JobDataMap.GetString("WorkingDirectory") : null,
            Author = detail.JobDataMap.ContainsKey("Author") ? (detail.JobDataMap.GetString("Author") ?? string.Empty) : string.Empty,
            State = isRunning ? "執行中" : (isDisabled ? "已停用" : "就緒")
        };

        if (detail.JobDataMap.ContainsKey("MisfireActionFireAndProceed")
            && bool.TryParse(detail.JobDataMap.GetString("MisfireActionFireAndProceed"), out var misfire))
        {
            jobInfo.MisfireActionFireAndProceed = misfire;
        }

        jobInfo.MisfireGraceMinutes = detail.JobDataMap.ContainsKey("MisfireGraceMinutes")
            && int.TryParse(detail.JobDataMap.GetString("MisfireGraceMinutes"), out var graceMinutes)
            ? graceMinutes
            : 10;

        jobInfo.RetryCount = detail.JobDataMap.ContainsKey("RetryCount")
            && int.TryParse(detail.JobDataMap.GetString("RetryCount"), out var retryCount)
            ? retryCount
            : 0;

        jobInfo.RetryDelaySeconds = detail.JobDataMap.ContainsKey("RetryDelaySeconds")
            && int.TryParse(detail.JobDataMap.GetString("RetryDelaySeconds"), out var retryDelaySeconds)
            ? retryDelaySeconds
            : 60;

        if (detail.JobDataMap.ContainsKey("CreatedAtUtc")
            && DateTimeOffset.TryParse(detail.JobDataMap.GetString("CreatedAtUtc"), out var createdAt))
        {
            jobInfo.CreatedAtUtc = createdAt;
        }

        if (detail.JobDataMap.ContainsKey("UpdatedAtUtc")
            && DateTimeOffset.TryParse(detail.JobDataMap.GetString("UpdatedAtUtc"), out var updatedAt))
        {
            jobInfo.UpdatedAtUtc = updatedAt;
        }

        if (detail.JobDataMap.ContainsKey("ConcurrencyRule"))
        {
            jobInfo.ConcurrencyRule = detail.JobDataMap.GetString("ConcurrencyRule") ?? "Parallel";
        }

        if (detail.JobDataMap.ContainsKey("IsHidden") && bool.TryParse(detail.JobDataMap.GetString("IsHidden"), out var hidden))
        {
            jobInfo.IsHidden = hidden;
        }

        if (detail.JobDataMap.ContainsKey("MaxRunTimeSeconds")
            && int.TryParse(detail.JobDataMap.GetString("MaxRunTimeSeconds"), out var maxRunTime))
        {
            jobInfo.MaxRunTimeSeconds = maxRunTime;
        }

        if (detail.JobDataMap.ContainsKey("MaxOutputKB")
            && int.TryParse(detail.JobDataMap.GetString("MaxOutputKB"), out var maxOutputKb))
        {
            jobInfo.MaxOutputKB = maxOutputKb;
        }

        jobInfo.OutputEncoding = detail.JobDataMap.ContainsKey("OutputEncoding")
            && !string.IsNullOrWhiteSpace(detail.JobDataMap.GetString("OutputEncoding"))
            ? detail.JobDataMap.GetString("OutputEncoding")
            : "OEM";

        jobInfo.SuccessExitCodes = detail.JobDataMap.ContainsKey("SuccessExitCodes")
            && !string.IsNullOrWhiteSpace(detail.JobDataMap.GetString("SuccessExitCodes"))
            ? detail.JobDataMap.GetString("SuccessExitCodes")
            : "0";

        return jobInfo;
    }

    private static List<TriggerDto> ReadOriginalTriggers(IJobDetail detail)
    {
        if (!detail.JobDataMap.ContainsKey("OriginalTriggers"))
        {
            return new List<TriggerDto>();
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<TriggerDto>>(detail.JobDataMap.GetString("OriginalTriggers")!) ?? new();
        }
        catch
        {
            return new List<TriggerDto>();
        }
    }

    private static async Task AddOriginalTriggersAsync(IScheduler scheduler, IReadOnlyCollection<ITrigger> liveTriggers, JobInfo jobInfo, List<TriggerDto> originalTriggers, DateTime? jobLastRunTime, CancellationToken cancellationToken)
    {
        foreach (var origT in originalTriggers)
        {
            origT.PreviousFireTime = jobLastRunTime;
            var liveT = liveTriggers.FirstOrDefault(x => x.Key.Name == origT.TriggerName && x.Key.Group == origT.TriggerGroup);
            if (liveT != null)
            {
                var state = await scheduler.GetTriggerState(liveT.Key, cancellationToken);
                origT.State = ToDisplayState(state);
                origT.NextFireTime = ResolveNextActiveFireTimeLocal(liveT, origT);
            }
            else
            {
                origT.State = "已完成/過期";
                origT.NextFireTime = null;
            }

            jobInfo.Triggers.Add(origT);
        }
    }

    private static async Task AddLiveTriggersAsync(IScheduler scheduler, IReadOnlyCollection<ITrigger> triggers, JobInfo jobInfo, DateTime? jobLastRunTime, CancellationToken cancellationToken)
    {
        foreach (var trigger in triggers)
        {
            var state = await scheduler.GetTriggerState(trigger.Key, cancellationToken);
            jobInfo.Triggers.Add(new TriggerDto
            {
                TriggerName = trigger.Key.Name,
                TriggerGroup = trigger.Key.Group,
                Description = trigger.Description ?? string.Empty,
                CronExpression = GetCronExpression(trigger),
                StartAt = trigger.StartTimeUtc,
                EndAt = trigger.EndTimeUtc,
                NextFireTime = trigger.GetNextFireTimeUtc()?.LocalDateTime,
                PreviousFireTime = jobLastRunTime,
                RepeatIntervalMinutes = GetRepeatInterval(trigger),
                RepeatInterval = GetRepeatInterval(trigger),
                RepeatIntervalUnit = GetRepeatIntervalUnit(trigger),
                WeeklyInterval = GetWeeklyInterval(trigger),
                DailyInterval = GetDailyInterval(trigger),
                State = ToDisplayState(state)
            });
        }
    }

    private static string ToDisplayState(TriggerState state)
    {
        return state switch
        {
            TriggerState.Normal => "就緒",
            TriggerState.Paused => "已停用",
            TriggerState.Complete => "完成",
            TriggerState.Error => "發生錯誤",
            TriggerState.Blocked => "執行中",
            TriggerState.None => "就緒",
            _ => state.ToString()
        };
    }

    private static string? GetCronExpression(ITrigger trigger)
    {
        if (trigger is ICronTrigger cronTrigger)
        {
            return cronTrigger.CronExpressionString;
        }

        if (trigger is ICalendarIntervalTrigger calTrigger)
        {
            var local = calTrigger.StartTimeUtc.ToLocalTime();
            return $"{local.Second} {local.Minute} {local.Hour} * * ?";
        }

        if (trigger is not IDailyTimeIntervalTrigger dailyTrigger)
        {
            return null;
        }

        int sec = dailyTrigger.StartTimeOfDay.Second;
        int min = dailyTrigger.StartTimeOfDay.Minute;
        int hour = dailyTrigger.StartTimeOfDay.Hour;

        if (dailyTrigger.DaysOfWeek.Count == 7)
        {
            return $"{sec} {min} {hour} * * ?";
        }

        if (dailyTrigger.DaysOfWeek.Count <= 0)
        {
            return null;
        }

        var daysMap = new Dictionary<DayOfWeek, string>
        {
            { DayOfWeek.Sunday, "SUN" },
            { DayOfWeek.Monday, "MON" },
            { DayOfWeek.Tuesday, "TUE" },
            { DayOfWeek.Wednesday, "WED" },
            { DayOfWeek.Thursday, "THU" },
            { DayOfWeek.Friday, "FRI" },
            { DayOfWeek.Saturday, "SAT" }
        };
        return $"{sec} {min} {hour} ? * {string.Join(",", dailyTrigger.DaysOfWeek.Select(d => daysMap[d]))}";
    }

    private static int? GetRepeatInterval(ITrigger trigger)
    {
        if (trigger.JobDataMap.ContainsKey("RepeatInterval") && int.TryParse(trigger.JobDataMap.GetString("RepeatInterval"), out var repeatInterval))
        {
            return repeatInterval;
        }

        if (trigger.JobDataMap.ContainsKey("RepeatIntervalMinutes") && int.TryParse(trigger.JobDataMap.GetString("RepeatIntervalMinutes"), out var repeatIntervalMinutes))
        {
            return repeatIntervalMinutes;
        }

        return null;
    }

    private static string? GetRepeatIntervalUnit(ITrigger trigger)
    {
        if (trigger.JobDataMap.ContainsKey("RepeatIntervalUnit"))
        {
            return trigger.JobDataMap.GetString("RepeatIntervalUnit") ?? "Minute";
        }

        return trigger.JobDataMap.ContainsKey("RepeatIntervalMinutes") ? "Minute" : null;
    }

    private static int? GetWeeklyInterval(ITrigger trigger)
    {
        return trigger.JobDataMap.ContainsKey("WeeklyInterval")
            && int.TryParse(trigger.JobDataMap.GetString("WeeklyInterval"), out var weeklyInterval)
                ? weeklyInterval
                : null;
    }

    private static int? GetDailyInterval(ITrigger trigger)
    {
        if (trigger is ICalendarIntervalTrigger calTrigger && calTrigger.RepeatIntervalUnit == IntervalUnit.Day && calTrigger.RepeatInterval > 1)
        {
            return calTrigger.RepeatInterval;
        }

        return trigger.JobDataMap.ContainsKey("DailyInterval")
            && int.TryParse(trigger.JobDataMap.GetString("DailyInterval"), out var dailyInterval)
                ? dailyInterval
                : null;
    }

    private static DateTime? ResolveNextActiveFireTimeLocal(ITrigger liveT, TriggerDto origT)
    {
        var candidate = liveT.GetNextFireTimeUtc();
        if (!candidate.HasValue)
        {
            return null;
        }

        int weeklyInterval = GetWeeklyInterval(liveT) ?? origT.WeeklyInterval ?? 1;
        if (weeklyInterval <= 1)
        {
            return candidate.Value.LocalDateTime;
        }

        var anchorSunday = WeeklyIntervalHelper.ResolveAnchorSunday(liveT.JobDataMap, origT.StartAt ?? liveT.StartTimeUtc);
        for (int i = 0; i < 60 && candidate.HasValue; i++)
        {
            if (WeeklyIntervalHelper.IsActiveWeek(anchorSunday, weeklyInterval, candidate.Value))
            {
                return candidate.Value.LocalDateTime;
            }

            candidate = liveT.GetFireTimeAfter(candidate.Value);
        }

        return candidate?.LocalDateTime;
    }
}
