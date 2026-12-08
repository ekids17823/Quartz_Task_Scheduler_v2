using Microsoft.AspNetCore.Mvc;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class JobsController : ControllerBase
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly ITriggerFactory _triggerFactory;
    private readonly IAuditLogService _auditLogService;
    private readonly IJobQueryService _jobQueryService;
    private readonly IJobLogQueryService _jobLogQueryService;
    private readonly IAuditLogQueryService _auditLogQueryService;
    private readonly IJobExecutionLogService _jobExecutionLogService;
    private readonly JobConcurrencyGate _concurrencyGate;

    public JobsController(
        ISchedulerFactory schedulerFactory,
        ITriggerFactory triggerFactory,
        IAuditLogService auditLogService,
        IJobQueryService jobQueryService,
        IJobLogQueryService jobLogQueryService,
        IAuditLogQueryService auditLogQueryService,
        IJobExecutionLogService jobExecutionLogService,
        JobConcurrencyGate concurrencyGate)
    {
        _schedulerFactory = schedulerFactory;
        _triggerFactory = triggerFactory;
        _auditLogService = auditLogService;
        _jobQueryService = jobQueryService;
        _jobLogQueryService = jobLogQueryService;
        _auditLogQueryService = auditLogQueryService;
        _jobExecutionLogService = jobExecutionLogService;
        _concurrencyGate = concurrencyGate;
    }

    [HttpGet]
    public async Task<IActionResult> GetAllJobs(CancellationToken cancellationToken)
    {
        return Ok(await _jobQueryService.GetAllJobsAsync(cancellationToken));
    }

    [HttpGet("export")]
    public async Task<IActionResult> ExportAllJobs()
    {
        var jobs = await _jobQueryService.GetAllJobsAsync();
        return Ok(CreateExportPackage(jobs));
    }

    [HttpGet("{group}/{name}/export")]
    public async Task<IActionResult> ExportJob(string group, string name)
    {
        var jobs = await _jobQueryService.GetAllJobsAsync();
        var job = jobs.FirstOrDefault(x => x.JobGroup == group && x.JobName == name);
        if (job == null)
        {
            return NotFound("找不到指定的排程。");
        }

        return Ok(CreateExportPackage(new[] { job }));
    }

    [HttpPost("import")]
    public async Task<IActionResult> ImportJobs([FromBody] JobExportPackage package)
    {
        if (package.Jobs.Count == 0)
        {
            return BadRequest("匯入檔案沒有任何排程。");
        }

        var result = new JobImportResult();
        foreach (var job in package.Jobs)
        {
            try
            {
                await SaveJobAsync(job, job.IsDisabled);
                result.ImportedCount++;
                result.ImportedJobs.Add($"{job.JobGroup}/{job.JobName}");
            }
            catch (Exception ex)
            {
                result.FailedCount++;
                result.Errors.Add($"{job.JobGroup}/{job.JobName}: {ex.Message}");
            }
        }

        return Ok(result);
    }

    [HttpPost]
    public async Task<IActionResult> CreateOrUpdateJob([FromBody] ScheduleRequest request, [FromQuery] string? mode = null)
    {
        try
        {
            bool requireNotExists = string.Equals(mode, "create", StringComparison.OrdinalIgnoreCase);
            await SaveJobAsync(request, null, requireNotExists);
            return Ok(new { Message = "排程建立或更新成功" });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (SchedulerException ex)
        {
            return BadRequest($"排程設定無效：{ex.Message}");
        }
        catch (FormatException ex)
        {
            return BadRequest($"排程設定格式無效：{ex.Message}");
        }
    }

    private async Task SaveJobAsync(ScheduleRequest request, bool? disabledOverride, bool requireNotExists = false)
    {
        ValidateScheduleRequest(request);
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(request.JobName, request.JobGroup);
        await EnsureTriggerKeysCanBeUsedAsync(scheduler, jobKey, request.Triggers);

        bool isUpdate = false;
        bool disabled = disabledOverride ?? false;
        var oldDetail = await scheduler.GetJobDetail(jobKey);
        if (requireNotExists && oldDetail != null)
        {
            throw new InvalidOperationException($"排程「{request.JobName}」已存在於群組「{request.JobGroup}」中，無法重複建立。");
        }
        var existingTriggers = new List<TriggerKey>();
        if (oldDetail != null)
        {
            isUpdate = true;
            if (disabledOverride == null && oldDetail != null && oldDetail.JobDataMap.ContainsKey("IsDisabled"))
            {
                if (bool.TryParse(oldDetail.JobDataMap.GetString("IsDisabled"), out var d)) disabled = d;
            }

            existingTriggers = (await scheduler.GetTriggersOfJob(jobKey))
                .Select(t => t.Key)
                .ToList();
        }

        var jobBuilder = JobBuilder.Create<ProcessRunnerJob>()
            .WithIdentity(jobKey)
            .WithDescription(request.Description)
            .UsingJobData("FileName", request.FileName)
            .UsingJobData("Arguments", request.Arguments)
            .UsingJobData("WorkingDirectory", request.WorkingDirectory)
            .UsingJobData("MisfireActionFireAndProceed", request.MisfireActionFireAndProceed.ToString())
            .UsingJobData("MisfireGraceMinutes", (request.MisfireGraceMinutes ?? 10).ToString())
            .UsingJobData("RetryCount", (request.RetryCount ?? 0).ToString())
            .UsingJobData("RetryDelaySeconds", (request.RetryDelaySeconds ?? 60).ToString())
            .UsingJobData("ConcurrencyRule", request.ConcurrencyRule)
            .UsingJobData("IsDisabled", disabled.ToString())
            .UsingJobData("IsHidden", request.IsHidden.ToString())
            .UsingJobData("Author", request.Author)
            .UsingJobData("OriginalTriggers", System.Text.Json.JsonSerializer.Serialize(request.Triggers))
            .StoreDurably();

        if (request.MaxRunTimeSeconds.HasValue)
        {
            jobBuilder.UsingJobData("MaxRunTimeSeconds", request.MaxRunTimeSeconds.Value.ToString());
        }

        if (request.MaxOutputKB.HasValue)
        {
            jobBuilder.UsingJobData("MaxOutputKB", request.MaxOutputKB.Value.ToString());
        }

        var successExitCodes = string.IsNullOrWhiteSpace(request.SuccessExitCodes) ? "0" : request.SuccessExitCodes.Trim();
        jobBuilder.UsingJobData("SuccessExitCodes", successExitCodes);

        var job = jobBuilder.Build();
        var triggersToSchedule = new HashSet<ITrigger>();

        int graceMinutes = request.MisfireGraceMinutes ?? 10;
        foreach (var tReq in request.Triggers)
        {
            var builtTrigger = _triggerFactory.BuildForCreate(jobKey, tReq, request.MisfireActionFireAndProceed, misfireGraceMinutes: graceMinutes);
            if (builtTrigger != null)
            {
                triggersToSchedule.Add(builtTrigger);
            }
        }

        if (disabled)
        {
            await scheduler.AddJob(job, true, true);
            await scheduler.PauseJob(jobKey);
            if (existingTriggers.Count > 0)
            {
                await scheduler.UnscheduleJobs(existingTriggers);
            }
        }
        else if (triggersToSchedule.Count == 0)
        {
            await scheduler.AddJob(job, true, true);
            if (existingTriggers.Count > 0)
            {
                await scheduler.UnscheduleJobs(existingTriggers);
            }
        }
        else
        {
            await scheduler.ScheduleJob(job, triggersToSchedule, replace: true);
            var scheduledKeys = triggersToSchedule.Select(t => t.Key).ToHashSet();
            var staleTriggers = existingTriggers.Where(key => !scheduledKeys.Contains(key)).ToList();
            if (staleTriggers.Count > 0)
            {
                await scheduler.UnscheduleJobs(staleTriggers);
            }
        }

        var description = disabledOverride.HasValue
            ? "匯入了排程任務的設定與觸發條件。"
            : isUpdate ? "更新了排程任務的設定與觸發條件。" : "建立了新的排程任務。";

        await _auditLogService.SaveAsync(
            isUpdate ? SchedulerEventIds.JobUpdated : SchedulerEventIds.JobCreated,
            request.JobName,
            request.JobGroup,
            description);
    }

    private static void ValidateScheduleRequest(ScheduleRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.JobName))
        {
            throw new ArgumentException("任務名稱為必填欄位。");
        }

        if (string.IsNullOrWhiteSpace(request.JobGroup))
        {
            throw new ArgumentException("任務群組為必填欄位。");
        }

        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            throw new ArgumentException("執行檔路徑為必填欄位。");
        }

        if (request.MaxOutputKB.HasValue && (request.MaxOutputKB.Value < 1 || request.MaxOutputKB.Value > 1024))
        {
            throw new ArgumentException("保存輸出上限必須介於 1 至 1024 KB 之間。");
        }

        if (request.MisfireGraceMinutes.HasValue && (request.MisfireGraceMinutes.Value < 0 || request.MisfireGraceMinutes.Value > 1440))
        {
            throw new ArgumentException("補跑時間窗必須介於 0 至 1440 分鐘之間。");
        }

        if (request.RetryCount.HasValue && (request.RetryCount.Value < 0 || request.RetryCount.Value > 100))
        {
            throw new ArgumentException("失敗重試次數必須介於 0 至 100 次之間。");
        }

        if (request.RetryDelaySeconds.HasValue && (request.RetryDelaySeconds.Value < 1 || request.RetryDelaySeconds.Value > 86400))
        {
            throw new ArgumentException("重試間隔秒數必須介於 1 至 86400 秒之間。");
        }

        if (!ExitCodeMatcher.TryParse(request.SuccessExitCodes, out _, out var exitCodeError))
        {
            throw new ArgumentException(exitCodeError);
        }

        foreach (var trigger in request.Triggers)
        {
            if (string.IsNullOrWhiteSpace(trigger.TriggerName))
            {
                throw new ArgumentException("觸發器名稱不可空白。");
            }

            if (string.IsNullOrWhiteSpace(trigger.TriggerGroup))
            {
                throw new ArgumentException("觸發器群組不可空白。");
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
                if (!global::Quartz.CronExpression.IsValidExpression(trigger.CronExpression))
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

        var duplicateTrigger = request.Triggers
            .GroupBy(t => new { t.TriggerName, t.TriggerGroup })
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateTrigger != null)
        {
            throw new ArgumentException($"同一個排程內有重複的觸發器識別：{duplicateTrigger.Key.TriggerGroup}/{duplicateTrigger.Key.TriggerName}。");
        }
    }

    private static async Task EnsureTriggerKeysCanBeUsedAsync(IScheduler scheduler, JobKey targetJobKey, IEnumerable<TriggerDto> triggers)
    {
        foreach (var triggerDto in triggers)
        {
            var triggerKey = new TriggerKey(triggerDto.TriggerName, triggerDto.TriggerGroup);
            var existingTrigger = await scheduler.GetTrigger(triggerKey);
            if (existingTrigger != null && !existingTrigger.JobKey.Equals(targetJobKey))
            {
                throw new ArgumentException($"觸發器識別已被其他排程使用：{triggerDto.TriggerGroup}/{triggerDto.TriggerName}。請更換觸發器名稱或群組。");
            }
        }
    }

    [HttpPost("{group}/{name}/trigger")]
    public async Task<IActionResult> TriggerJob(string group, string name)
    {
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(name, group);
        if (!await scheduler.CheckExists(jobKey)) return NotFound("找不到指定的排程。");
        if (await IsJobDisabledAsync(scheduler, jobKey))
        {
            return Conflict("排程已停用，不能觸發。請先啟用排程。");
        }

        await scheduler.TriggerJob(jobKey, new global::Quartz.JobDataMap { { "TriggerReason", "Manual" } });
        return Ok(new { Message = "已觸發。" });
    }

    [HttpPost("{group}/{name}/interrupt")]
    public async Task<IActionResult> InterruptJob(string group, string name)
    {
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(name, group);
        if (!await scheduler.CheckExists(jobKey)) return NotFound();
        _concurrencyGate.MarkManualInterrupt(jobKey);
        bool interrupted = await scheduler.Interrupt(jobKey);
        return Ok(new { Message = interrupted ? "已傳送結束訊號。" : "無法結束，工作可能並未執行。" });
    }

    [HttpDelete("{group}/{name}")]
    public async Task<IActionResult> DeleteJob(string group, string name)
    {
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(name, group);
        if (!await scheduler.CheckExists(jobKey)) return NotFound();
        await scheduler.DeleteJob(jobKey);
        await _jobExecutionLogService.DeleteSummaryAsync(group, name);
        await _auditLogService.SaveAsync(SchedulerEventIds.JobDeleted, name, group, "刪除了排程任務。");
        return Ok(new { Message = "排程刪除成功" });
    }

    [HttpPost("{group}/{name}/pause")]
    public async Task<IActionResult> PauseJob(string group, string name)
    {
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(name, group);
        if (!await scheduler.CheckExists(jobKey)) return NotFound();

        var detail = await scheduler.GetJobDetail(jobKey);
        if (detail != null)
        {
            detail.JobDataMap.Put("IsDisabled", "True");
            await scheduler.AddJob(detail, true, true);
        }

        await scheduler.PauseJob(jobKey);
        await _auditLogService.SaveAsync(SchedulerEventIds.JobPaused, name, group, "停用了排程任務。");
        return Ok(new { Message = "排程已暫停" });
    }

    [HttpPost("{group}/{name}/resume")]
    public async Task<IActionResult> ResumeJob(string group, string name)
    {
        var scheduler = await _schedulerFactory.GetScheduler();
        var jobKey = new JobKey(name, group);
        if (!await scheduler.CheckExists(jobKey)) return NotFound();

        var detail = await scheduler.GetJobDetail(jobKey);
        if (detail != null)
        {
            detail.JobDataMap.Put("IsDisabled", "False");
            await scheduler.AddJob(detail, true, true);
        }

        await RebuildTriggersForResumeAsync(scheduler, jobKey, detail);
        await _auditLogService.SaveAsync(SchedulerEventIds.JobResumed, name, group, "啟用了排程任務。");
        return Ok(new { Message = "排程已恢復" });
    }

    private static async Task<bool> IsJobDisabledAsync(IScheduler scheduler, JobKey jobKey)
    {
        var detail = await scheduler.GetJobDetail(jobKey);
        return detail?.JobDataMap.ContainsKey("IsDisabled") == true
            && bool.TryParse(detail.JobDataMap.GetString("IsDisabled"), out var disabled)
            && disabled;
    }

    private async Task RebuildTriggersForResumeAsync(IScheduler scheduler, JobKey jobKey, IJobDetail? detail)
    {
        detail ??= await scheduler.GetJobDetail(jobKey);
        if (detail == null)
        {
            return;
        }

        var currentTriggers = await scheduler.GetTriggersOfJob(jobKey);
        if (currentTriggers.Any())
        {
            await scheduler.UnscheduleJobs(currentTriggers.Select(t => t.Key).ToList());
        }

        List<TriggerDto> originalTriggers = new();
        if (detail.JobDataMap.ContainsKey("OriginalTriggers"))
        {
            try
            {
                originalTriggers = System.Text.Json.JsonSerializer.Deserialize<List<TriggerDto>>(
                    detail.JobDataMap.GetString("OriginalTriggers") ?? string.Empty) ?? new();
            }
            catch
            {
                originalTriggers = new();
            }
        }

        if (originalTriggers.Count == 0)
        {
            await scheduler.ResumeJob(jobKey);
            return;
        }

        bool misfireActionFireAndProceed = detail.JobDataMap.ContainsKey("MisfireActionFireAndProceed")
            && bool.TryParse(detail.JobDataMap.GetString("MisfireActionFireAndProceed"), out var misfire)
            && misfire;

        var rebuiltTriggers = new HashSet<ITrigger>();
        foreach (var triggerDto in originalTriggers)
        {
            var trigger = _triggerFactory.BuildForResume(jobKey, triggerDto, misfireActionFireAndProceed);
            if (trigger != null)
            {
                rebuiltTriggers.Add(trigger);
            }
        }

        if (rebuiltTriggers.Count > 0)
        {
            await scheduler.ScheduleJob(detail, rebuiltTriggers, replace: true);
        }
    }

    [HttpGet("{group}/{name}/logs")]
    public async Task<IActionResult> GetJobLogs(string group, string name)
    {
        return Ok(await _jobLogQueryService.GetJobLogsAsync(group, name));
    }

    [HttpGet("{group}/{name}/logs/{id:long}/output")]
    public async Task<IActionResult> GetJobLogOutput(string group, string name, long id)
    {
        var output = await _jobLogQueryService.GetJobLogOutputAsync(group, name, id);
        if (output == null)
        {
            return NotFound("找不到指定的執行輸出紀錄。");
        }

        return Ok(output);
    }

    [HttpGet("auditlogs")]
    public async Task<IActionResult> GetAuditLogs()
    {
        return Ok(await _auditLogQueryService.GetAuditLogsAsync());
    }

    private static JobExportPackage CreateExportPackage(IEnumerable<JobInfo> jobs)
    {
        return new JobExportPackage
        {
            Version = 1,
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Jobs = jobs.Select(ToExportItem).ToList()
        };
    }

    private static JobExportItem ToExportItem(JobInfo job)
    {
        return new JobExportItem
        {
            JobName = job.JobName,
            JobGroup = job.JobGroup,
            Description = job.Description ?? string.Empty,
            FileName = job.FileName ?? string.Empty,
            Arguments = job.Arguments ?? string.Empty,
            WorkingDirectory = job.WorkingDirectory ?? string.Empty,
            MaxRunTimeSeconds = job.MaxRunTimeSeconds,
            MisfireActionFireAndProceed = job.MisfireActionFireAndProceed,
            MisfireGraceMinutes = job.MisfireGraceMinutes ?? 10,
            RetryCount = job.RetryCount ?? 0,
            RetryDelaySeconds = job.RetryDelaySeconds ?? 60,
            ConcurrencyRule = job.ConcurrencyRule,
            IsHidden = job.IsHidden,
            MaxOutputKB = job.MaxOutputKB,
            SuccessExitCodes = job.SuccessExitCodes,
            Author = job.Author,
            Triggers = job.Triggers,
            IsDisabled = job.State == "已停用"
        };
    }

}
