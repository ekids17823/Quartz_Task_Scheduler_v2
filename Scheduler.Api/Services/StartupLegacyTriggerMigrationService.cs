using System.Text.Json;
using Quartz;
using Quartz.Impl.Matchers;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

/// <summary>
/// 啟動時一次性遷移：在 Quartz 排程器開始觸發（QuartzHostedService.StartAsync）之前，
/// 將舊版本留下的 IgnoreMisfires 或舊格式觸發器重建為新版結構並對齊未來起點，避免升級啟動當下爆發補跑風暴。
/// </summary>
public sealed class StartupLegacyTriggerMigrationService : IHostedService
{
    public const string MigrationId = "2026-12-09_B4_LegacyTriggerMigration_v1";

    private readonly ISchedulerFactory _schedulerFactory;
    private readonly ITriggerFactory _triggerFactory;
    private readonly ISchedulerDatabase _database;
    private readonly ILogger<StartupLegacyTriggerMigrationService> _logger;

    public StartupLegacyTriggerMigrationService(
        ISchedulerFactory schedulerFactory,
        ITriggerFactory triggerFactory,
        ISchedulerDatabase database,
        ILogger<StartupLegacyTriggerMigrationService> logger)
    {
        _schedulerFactory = schedulerFactory;
        _triggerFactory = triggerFactory;
        _database = database;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await IsAlreadyAppliedAsync(cancellationToken))
        {
            return;
        }

        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var jobKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        int migratedJobCount = 0;

        foreach (var jobKey in jobKeys.OrderBy(k => k.Group).ThenBy(k => k.Name))
        {
            if (SystemJobs.IsSystemJob(jobKey))
            {
                continue;
            }

            var detail = await scheduler.GetJobDetail(jobKey, cancellationToken);
            if (detail == null)
            {
                continue;
            }

            if (detail.JobDataMap.GetBoolOrDefault("IsDisabled", false))
            {
                continue;
            }

            var currentTriggers = (await scheduler.GetTriggersOfJob(jobKey, cancellationToken))
                .Where(t => !string.Equals(t.Key.Group, SystemJobs.SystemStartupTriggerGroup, StringComparison.Ordinal))
                .ToList();
            if (currentTriggers.Count == 0 || !NeedsMigration(detail, currentTriggers))
            {
                continue;
            }

            var beforeNextFire = currentTriggers
                .Select(t => t.GetNextFireTimeUtc()?.LocalDateTime)
                .Where(t => t.HasValue)
                .Min();

            var sourceDtos = ResolveTriggerDtos(detail, currentTriggers);
            bool misfireActionFireAndProceed = detail.JobDataMap.GetBoolOrDefault("MisfireActionFireAndProceed", true);

            var rebuiltTriggers = new HashSet<ITrigger>();
            foreach (var dto in sourceDtos)
            {
                var built = _triggerFactory.BuildForResume(jobKey, dto, misfireActionFireAndProceed);
                if (built != null)
                {
                    rebuiltTriggers.Add(built);
                }
            }

            await scheduler.UnscheduleJobs(currentTriggers.Select(t => t.Key).ToList(), cancellationToken);
            if (rebuiltTriggers.Count > 0)
            {
                await scheduler.ScheduleJob(detail, rebuiltTriggers, replace: true, cancellationToken);
            }

            var afterNextFire = rebuiltTriggers
                .Select(t => (t.GetNextFireTimeUtc() ?? t.StartTimeUtc).LocalDateTime)
                .Cast<DateTime?>()
                .Min();

            migratedJobCount++;
            _logger.LogInformation(
                "啟動遷移舊格式觸發器：{JobGroup}/{JobName}，遷移前下次執行時間：{BeforeNextFire}，遷移後下次執行時間：{AfterNextFire}",
                jobKey.Group,
                jobKey.Name,
                beforeNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無",
                afterNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無");
        }

        await MarkAppliedAsync($"MigratedJobs={migratedJobCount}", cancellationToken);
        _logger.LogInformation("完成啟動觸發器版本遷移（{MigrationId}），共遷移 {MigratedCount} 個排程。", MigrationId, migratedJobCount);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<bool> IsAlreadyAppliedAsync(CancellationToken cancellationToken)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        SchedulerSchemaAndBackfill.EnsureTables(conn);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM SchemaMigrations WHERE MigrationId = @Id);";
        cmd.Parameters.AddWithValue("@Id", MigrationId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken)) != 0;
    }

    private async Task MarkAppliedAsync(string details, CancellationToken cancellationToken)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        SchedulerSchemaAndBackfill.EnsureTables(conn);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT OR IGNORE INTO SchemaMigrations (MigrationId, AppliedAtUtc, Details)
            VALUES (@Id, @AppliedAtUtc, @Details);";
        cmd.Parameters.AddWithValue("@Id", MigrationId);
        cmd.Parameters.AddWithValue("@AppliedAtUtc", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("@Details", details);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static bool NeedsMigration(IJobDetail detail, IReadOnlyCollection<ITrigger> triggers)
    {
        foreach (var t in triggers)
        {
            if (t.MisfireInstruction == MisfireInstruction.IgnoreMisfirePolicy)
            {
                return true;
            }

            if (t is ISimpleTrigger st && st.RepeatCount != 0 && st.MisfireInstruction == MisfireInstruction.SimpleTrigger.FireNow)
            {
                return true;
            }

            if (t is ICronTrigger ct && HasLegacyDailyIntervalCron(ct.CronExpressionString))
            {
                return true;
            }
        }

        var originalTriggers = ReadOriginalTriggers(detail);
        foreach (var orig in originalTriggers)
        {
            if (TriggerValidationHelper.IsOnStartup(orig))
            {
                continue;
            }

            var live = triggers.FirstOrDefault(x => x.Key.Name == orig.TriggerName && x.Key.Group == orig.TriggerGroup);
            if (live == null)
            {
                continue;
            }

            int repVal = orig.RepeatInterval ?? orig.RepeatIntervalMinutes ?? 0;
            if (repVal > 0 && string.Equals(orig.RepeatIntervalUnit, "Day", StringComparison.OrdinalIgnoreCase))
            {
                if (live is ISimpleTrigger st && st.RepeatInterval != TimeSpan.FromDays(repVal))
                {
                    return true;
                }
            }

            if (orig.WeeklyInterval.HasValue && orig.WeeklyInterval.Value > 1 && !live.JobDataMap.ContainsKey("WeeklyAnchorDate"))
            {
                return true;
            }

            if ((orig.DailyInterval.HasValue && orig.DailyInterval.Value > 1) || HasLegacyDailyIntervalCron(orig.CronExpression))
            {
                if (live is not ICalendarIntervalTrigger)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasLegacyDailyIntervalCron(string? cron)
    {
        if (string.IsNullOrWhiteSpace(cron))
        {
            return false;
        }

        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && parts[3].StartsWith("1/", StringComparison.Ordinal) && int.TryParse(parts[3].AsSpan(2), out int n) && n > 1;
    }

    private static List<TriggerDto> ResolveTriggerDtos(IJobDetail detail, IReadOnlyCollection<ITrigger> currentTriggers)
    {
        var originalTriggers = ReadOriginalTriggers(detail);
        if (originalTriggers.Count > 0)
        {
            return originalTriggers;
        }

        return currentTriggers.Select(ConvertLiveTriggerToDto).ToList();
    }

    private static List<TriggerDto> ReadOriginalTriggers(IJobDetail detail)
    {
        var rawJson = detail.JobDataMap.GetStringOrDefault("OriginalTriggers");
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new List<TriggerDto>();
        }

        try
        {
            return JsonSerializer.Deserialize<List<TriggerDto>>(rawJson) ?? new List<TriggerDto>();
        }
        catch
        {
            return new List<TriggerDto>();
        }
    }

    private static TriggerDto ConvertLiveTriggerToDto(ITrigger trigger)
    {
        var dto = new TriggerDto
        {
            TriggerName = trigger.Key.Name,
            TriggerGroup = trigger.Key.Group,
            Description = trigger.Description ?? string.Empty,
            StartAt = trigger.StartTimeUtc,
            EndAt = trigger.EndTimeUtc,
            WeeklyInterval = trigger.JobDataMap.GetNullableInt("WeeklyInterval"),
            DailyInterval = trigger.JobDataMap.GetNullableInt("DailyInterval")
        };

        if (trigger is ICronTrigger cronTrigger)
        {
            dto.CronExpression = cronTrigger.CronExpressionString;
        }
        else if (trigger is ICalendarIntervalTrigger calTrigger)
        {
            var local = calTrigger.StartTimeUtc.ToLocalTime();
            dto.CronExpression = $"{local.Second} {local.Minute} {local.Hour} * * ?";
            if (calTrigger.RepeatIntervalUnit == IntervalUnit.Day && calTrigger.RepeatInterval > 1)
            {
                dto.DailyInterval = calTrigger.RepeatInterval;
            }
        }
        else if (trigger is IDailyTimeIntervalTrigger dailyTrigger)
        {
            dto.CronExpression = $"{dailyTrigger.StartTimeOfDay.Second} {dailyTrigger.StartTimeOfDay.Minute} {dailyTrigger.StartTimeOfDay.Hour} * * ?";
            dto.RepeatInterval = dailyTrigger.RepeatInterval;
            dto.RepeatIntervalUnit = dailyTrigger.RepeatIntervalUnit.ToString();
        }
        else if (trigger is ISimpleTrigger simpleTrigger && simpleTrigger.RepeatCount != 0)
        {
            var configuredVal = trigger.JobDataMap.GetNullableInt("RepeatInterval")
                ?? trigger.JobDataMap.GetNullableInt("RepeatIntervalMinutes");
            var configuredUnit = trigger.JobDataMap.GetStringOrDefault("RepeatIntervalUnit");

            if (configuredVal.HasValue && configuredVal.Value > 0)
            {
                dto.RepeatInterval = configuredVal.Value;
                dto.RepeatIntervalUnit = string.IsNullOrWhiteSpace(configuredUnit) ? "Minute" : configuredUnit;
            }
            else if (simpleTrigger.RepeatInterval.TotalSeconds >= 86400 && (int)simpleTrigger.RepeatInterval.TotalSeconds % 86400 == 0)
            {
                dto.RepeatInterval = (int)simpleTrigger.RepeatInterval.TotalDays;
                dto.RepeatIntervalUnit = "Day";
            }
            else if (simpleTrigger.RepeatInterval.TotalSeconds >= 3600 && (int)simpleTrigger.RepeatInterval.TotalSeconds % 3600 == 0)
            {
                dto.RepeatInterval = (int)simpleTrigger.RepeatInterval.TotalHours;
                dto.RepeatIntervalUnit = "Hour";
            }
            else if (simpleTrigger.RepeatInterval.TotalSeconds >= 60 && (int)simpleTrigger.RepeatInterval.TotalSeconds % 60 == 0)
            {
                dto.RepeatInterval = (int)simpleTrigger.RepeatInterval.TotalMinutes;
                dto.RepeatIntervalUnit = "Minute";
            }
            else
            {
                dto.RepeatInterval = Math.Max(1, (int)Math.Round(simpleTrigger.RepeatInterval.TotalSeconds));
                dto.RepeatIntervalUnit = "Second";
            }
        }

        return dto;
    }
}
