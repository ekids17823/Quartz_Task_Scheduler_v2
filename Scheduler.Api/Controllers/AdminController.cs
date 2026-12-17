using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Quartz;
using Quartz.Impl.Matchers;
using Scheduler.Core.Constants;
using Scheduler.Api.Services;
using Scheduler.Core.Helpers;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/admin")]
public sealed class AdminController : ControllerBase
{
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly ITriggerFactory _triggerFactory;
    private readonly IAuditLogService _auditLogService;
    private readonly ISchedulerDatabase _database;
    private readonly IDiskSpaceProvider _diskSpaceProvider;
    private readonly IConfiguration _configuration;
    private readonly IHostEnvironment _hostEnvironment;
    private readonly SystemJobStatusStore _systemJobStatusStore;
    private readonly ApiRuntimeInfo _apiRuntimeInfo;
    private readonly ILogger<AdminController> _logger;

    public AdminController(
        ISchedulerFactory schedulerFactory,
        ITriggerFactory triggerFactory,
        IAuditLogService auditLogService,
        ISchedulerDatabase database,
        IDiskSpaceProvider diskSpaceProvider,
        IConfiguration configuration,
        IHostEnvironment hostEnvironment,
        SystemJobStatusStore systemJobStatusStore,
        ApiRuntimeInfo apiRuntimeInfo,
        ILogger<AdminController> logger,
        InstanceStore? instanceStore = null)
    {
        _schedulerFactory = schedulerFactory;
        _triggerFactory = triggerFactory;
        _auditLogService = auditLogService;
        _database = database;
        _diskSpaceProvider = diskSpaceProvider;
        _configuration = configuration;
        _hostEnvironment = hostEnvironment;
        _systemJobStatusStore = systemJobStatusStore;
        _apiRuntimeInfo = apiRuntimeInfo;
        _logger = logger;
        _instanceStore = instanceStore;
    }

    private readonly InstanceStore? _instanceStore;

    [HttpGet("instance")]
    public ActionResult<InstanceInfo> GetInstance() => Ok(_instanceStore!.Current);

    [HttpPut("instance")]
    public async Task<ActionResult<InstanceInfo>> PutInstance(InstanceUpdate update)
    {
        var errors = update.Validate();
        if (errors.Count > 0) return BadRequest(new ValidationProblemDetails(errors));
        return Ok(await _instanceStore!.UpdateAsync(update));
    }

    [HttpGet("status")]
    public async Task<ActionResult<SystemStatusDto>> GetStatus(CancellationToken cancellationToken = default)
    {
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var allKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        int total = 0;
        int enabled = 0;
        int disabled = 0;
        foreach (var key in allKeys)
        {
            if (SystemJobs.IsSystemJob(key))
            {
                continue;
            }

            var detail = await scheduler.GetJobDetail(key, cancellationToken);
            if (detail == null)
            {
                continue;
            }

            total++;
            if (detail.JobDataMap.GetBoolOrDefault("IsDisabled", false))
            {
                disabled++;
            }
            else
            {
                enabled++;
            }
        }

        var runningKeys = (await scheduler.GetCurrentlyExecutingJobs(cancellationToken))
            .Select(x => x.JobDetail.Key)
            .Where(k => !SystemJobs.IsSystemJob(k))
            .Distinct()
            .Count();

        string dbPath = _database.DbPath;
        double dbSizeMb = GetFileSizeMb(dbPath);
        double walSizeMb = GetFileSizeMb(dbPath + "-wal");
        string diskTargetDir = Path.GetDirectoryName(dbPath) ?? _hostEnvironment.ContentRootPath;
        double freeDiskMb = Math.Round(_diskSpaceProvider.GetAvailableFreeBytes(diskTargetDir) / 1024d / 1024d, 1);

        var cleanupNext = (await scheduler.GetTrigger(
            new TriggerKey(SystemJobs.LogCleanupTriggerName, SystemJobs.SystemGroup),
            cancellationToken))?.GetNextFireTimeUtc()?.UtcDateTime;
        _systemJobStatusStore.TryGet(SystemJobs.LogCleanupJobName, out var cleanupRun);

        var backupOpts = DatabaseBackupOptions.FromConfiguration(_configuration, _hostEnvironment.ContentRootPath);
        var backupNext = (await scheduler.GetTrigger(
            new TriggerKey(SystemJobs.DatabaseBackupTriggerName, SystemJobs.SystemGroup),
            cancellationToken))?.GetNextFireTimeUtc()?.UtcDateTime;
        _systemJobStatusStore.TryGet(SystemJobs.DatabaseBackupJobName, out var backupRun);

        using var currentProc = Process.GetCurrentProcess();
        string apiVersion = typeof(AdminController).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(AdminController).Assembly.GetName().Version?.ToString()
            ?? string.Empty;

        var instance = _instanceStore?.Current;
        var dto = new SystemStatusDto
        {
            InstanceId = instance?.InstanceId ?? Guid.Empty,
            DisplayName = instance?.DisplayName ?? "",
            EffectiveDisplayName = instance?.EffectiveDisplayName ?? "",
            AccentColor = instance?.AccentColor ?? "",
            ApiVersion = apiVersion,
            StartedAtUtc = _apiRuntimeInfo.StartedAtUtc,
            ProcessId = Environment.ProcessId,
            WorkingSetMB = Math.Round(currentProc.WorkingSet64 / 1024d / 1024d, 1),
            ExecutablePath = Environment.ProcessPath ?? string.Empty,
            Database = new DatabaseStatusDto
            {
                Path = dbPath,
                SizeMB = dbSizeMb,
                WalSizeMB = walSizeMb,
                FreeDiskMB = freeDiskMb
            },
            Jobs = new JobsSummaryStatusDto
            {
                Total = total,
                Enabled = enabled,
                Disabled = disabled,
                Running = runningKeys
            },
            SystemJobs =
            {
                new SystemJobStatusItemDto
                {
                    Name = SystemJobs.LogCleanupJobName,
                    Enabled = true,
                    Schedule = "每天 03:00",
                    NextFireTimeUtc = cleanupNext,
                    LastRunTimeUtc = cleanupRun?.LastRunTimeUtc,
                    LastResult = cleanupRun?.LastResult ?? SystemJobStatusStore.NotRunYetText,
                    LastMessage = cleanupRun?.LastMessage ?? string.Empty
                },
                new SystemJobStatusItemDto
                {
                    Name = SystemJobs.DatabaseBackupJobName,
                    Enabled = backupOpts.Enabled,
                    Schedule = "每天 03:30",
                    NextFireTimeUtc = backupNext,
                    LastRunTimeUtc = backupRun?.LastRunTimeUtc,
                    LastResult = backupRun?.LastResult ?? SystemJobStatusStore.NotRunYetText,
                    LastMessage = backupRun?.LastMessage ?? string.Empty,
                    BackupDirectory = backupOpts.Directory,
                    BackupCount = DatabaseBackupService.CountBackupFiles(backupOpts.Directory)
                }
            }
        };

        return Ok(dto);
    }

    private static double GetFileSizeMb(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? Math.Round(info.Length / 1024d / 1024d, 1) : 0;
        }
        catch
        {
            return 0;
        }
    }

    [HttpPost("rebuild-triggers")]
    public async Task<ActionResult<RebuildTriggersResponse>> RebuildTriggers(
        [FromQuery] bool dryRun = true,
        CancellationToken cancellationToken = default)
    {
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        var jobKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        var items = new List<RebuildTriggerItem>();
        int rebuiltCount = 0;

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

            bool isDisabled = detail.JobDataMap.GetBoolOrDefault("IsDisabled", false);
            if (isDisabled)
            {
                continue;
            }

            var rawTriggersJson = detail.JobDataMap.GetStringOrDefault("OriginalTriggers");
            if (string.IsNullOrWhiteSpace(rawTriggersJson))
            {
                continue;
            }

            List<TriggerDto> originalTriggers;
            try
            {
                originalTriggers = JsonSerializer.Deserialize<List<TriggerDto>>(rawTriggersJson) ?? new();
            }
            catch
            {
                continue;
            }

            if (originalTriggers.Count == 0 || originalTriggers.All(TriggerValidationHelper.IsOnStartup))
            {
                continue;
            }

            bool misfireActionFireAndProceed = detail.JobDataMap.GetBoolOrDefault("MisfireActionFireAndProceed", true);

            var currentTriggers = (await scheduler.GetTriggersOfJob(jobKey, cancellationToken))
                .Where(t => !string.Equals(t.Key.Group, SystemJobs.SystemStartupTriggerGroup, StringComparison.Ordinal))
                .ToList();
            var currentNextFire = currentTriggers
                .Select(t => t.GetNextFireTimeUtc()?.LocalDateTime)
                .Where(t => t.HasValue)
                .Min();

            var rebuiltTriggers = new HashSet<ITrigger>();
            foreach (var triggerDto in originalTriggers)
            {
                var built = _triggerFactory.BuildForResume(jobKey, triggerDto, misfireActionFireAndProceed);
                if (built != null)
                {
                    rebuiltTriggers.Add(built);
                }
            }

            var rebuiltNextFire = rebuiltTriggers
                .Select(GetProjectedNextFireTimeLocal)
                .Where(t => t.HasValue)
                .Min();

            if (!dryRun)
            {
                if (currentTriggers.Count > 0)
                {
                    await scheduler.UnscheduleJobs(currentTriggers.Select(t => t.Key).ToList(), cancellationToken);
                }

                if (rebuiltTriggers.Count > 0)
                {
                    await scheduler.ScheduleJob(detail, rebuiltTriggers, replace: true, cancellationToken);
                }

                rebuiltCount++;
                _logger.LogInformation(
                    "已重建排程觸發器：{JobGroup}/{JobName}，重建前下次執行時間：{CurrentNextFire}，重建後下次執行時間：{RebuiltNextFire}",
                    jobKey.Group,
                    jobKey.Name,
                    currentNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無",
                    rebuiltNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無");

                await _auditLogService.SaveAsync(
                    SchedulerEventIds.JobTriggersRebuilt,
                    jobKey.Name,
                    jobKey.Group,
                    $"重建觸發器：重建前={currentNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無"}，重建後={rebuiltNextFire?.ToString("yyyy/MM/dd HH:mm:ss") ?? "無"}。");
            }

            items.Add(new RebuildTriggerItem
            {
                JobGroup = jobKey.Group,
                JobName = jobKey.Name,
                CurrentNextFireTime = currentNextFire,
                RebuiltNextFireTime = rebuiltNextFire,
                Rebuilt = !dryRun
            });
        }

        return Ok(new RebuildTriggersResponse
        {
            DryRun = dryRun,
            RebuiltCount = rebuiltCount,
            Items = items
        });
    }

    [HttpPost("backup")]
    public async Task<IActionResult> BackupDatabase(CancellationToken cancellationToken = default)
    {
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
        if (!await scheduler.CheckExists(SystemJobs.DatabaseBackupJobKey, cancellationToken))
        {
            var jobDetail = JobBuilder.Create<DatabaseBackupJob>()
                .WithIdentity(SystemJobs.DatabaseBackupJobKey)
                .WithDescription("系統內部每日維護任務：建立 SQLite 資料庫快照備份。")
                .StoreDurably()
                .Build();
            await scheduler.AddJob(jobDetail, replace: true, cancellationToken);
        }

        await scheduler.TriggerJob(SystemJobs.DatabaseBackupJobKey, cancellationToken);
        return Accepted(new { Message = "已排入備份" });
    }

    private static DateTime? GetProjectedNextFireTimeLocal(ITrigger trigger)
    {
        var existing = trigger.GetNextFireTimeUtc();
        if (existing.HasValue)
        {
            return existing.Value.LocalDateTime;
        }

        if (trigger is Quartz.Spi.IOperableTrigger operable)
        {
            return operable.ComputeFirstFireTimeUtc(null)?.LocalDateTime;
        }

        return null;
    }
}

public sealed class RebuildTriggersResponse
{
    public bool DryRun { get; set; }
    public int RebuiltCount { get; set; }
    public List<RebuildTriggerItem> Items { get; set; } = new();
}

public sealed class RebuildTriggerItem
{
    public string JobGroup { get; set; } = string.Empty;
    public string JobName { get; set; } = string.Empty;
    public DateTime? CurrentNextFireTime { get; set; }
    public DateTime? RebuiltNextFireTime { get; set; }
    public bool Rebuilt { get; set; }
}
