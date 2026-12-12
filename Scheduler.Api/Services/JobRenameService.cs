using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Quartz;
using Quartz.Impl.Matchers;
using Quartz.Spi;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public sealed class JobRenameConflictException : Exception
{
    public JobRenameConflictException(string message) : base(message) { }
}

public sealed class GroupRenameRejectedException : Exception
{
    public int StatusCode { get; }
    public RenameGroupResponse Response { get; }

    public GroupRenameRejectedException(int statusCode, RenameGroupResponse response)
        : base(response.Failed.FirstOrDefault()?.Error ?? "群組改名驗證失敗")
    {
        StatusCode = statusCode;
        Response = response;
    }
}

public interface IJobRenameService
{
    Task<JobInfo> RenameJobAsync(string oldGroup, string oldName, string newGroup, string newName, CancellationToken cancellationToken = default);
    Task<RenameGroupResponse> RenameGroupAsync(string oldGroup, string newGroup, bool dryRun, CancellationToken cancellationToken = default);
}

public sealed class JobRenameService : IJobRenameService
{
    private static readonly SemaphoreSlim RenameLock = new(1, 1);

    private readonly ISchedulerFactory _schedulerFactory;
    private readonly ISchedulerDatabase _database;
    private readonly IAuditLogService _auditLogService;
    private readonly IJobQueryService _jobQueryService;
    private readonly MisfireOriginalTimeStore _misfireStore;
    private readonly JobConcurrencyGate _concurrencyGate;
    private readonly ILogger<JobRenameService> _logger;

    public JobRenameService(
        ISchedulerFactory schedulerFactory,
        ISchedulerDatabase database,
        IAuditLogService auditLogService,
        IJobQueryService jobQueryService,
        MisfireOriginalTimeStore misfireStore,
        JobConcurrencyGate concurrencyGate,
        ILogger<JobRenameService> logger)
    {
        _schedulerFactory = schedulerFactory;
        _database = database;
        _auditLogService = auditLogService;
        _jobQueryService = jobQueryService;
        _misfireStore = misfireStore;
        _concurrencyGate = concurrencyGate;
        _logger = logger;
    }

    public async Task<JobInfo> RenameJobAsync(
        string oldGroup,
        string oldName,
        string newGroup,
        string newName,
        CancellationToken cancellationToken = default)
    {
        ValidateTargetIdentity(newGroup, newName);

        var oldKey = new JobKey(oldName, oldGroup);
        if (SystemJobs.IsSystemJob(oldKey))
        {
            throw new ArgumentException("系統保留排程不可重新命名。");
        }

        var trimmedNewGroup = newGroup.Trim();
        var trimmedNewName = newName.Trim();
        var newKey = new JobKey(trimmedNewName, trimmedNewGroup);

        await RenameLock.WaitAsync(cancellationToken);
        try
        {
            return await RenameJobCoreAsync(oldKey, newKey, cancellationToken);
        }
        finally
        {
            RenameLock.Release();
        }
    }

    public async Task<RenameGroupResponse> RenameGroupAsync(
        string oldGroup,
        string newGroup,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oldGroup))
        {
            throw new ArgumentException("來源群組名稱不可空白。");
        }

        if (string.IsNullOrWhiteSpace(newGroup))
        {
            throw new ArgumentException("目標群組名稱不可空白。");
        }

        var normalizedOld = oldGroup.Trim();
        var normalizedNew = newGroup.Trim();

        if (IsSystemGroupOrSubgroup(normalizedOld) || IsSystemGroupOrSubgroup(normalizedNew))
        {
            throw new ArgumentException("群組名稱 System 為系統保留。");
        }

        await RenameLock.WaitAsync(cancellationToken);
        try
        {
            var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);
            var allKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
            var executing = await scheduler.GetCurrentlyExecutingJobs(cancellationToken);
            var executingSet = executing.Select(x => x.JobDetail.Key).ToHashSet();

            var sourceKeys = allKeys
                .Where(k => !SystemJobs.IsSystemJob(k) && IsGroupMatch(k.Group, normalizedOld))
                .OrderBy(k => k.Group, StringComparer.OrdinalIgnoreCase)
                .ThenBy(k => k.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var response = new RenameGroupResponse();
            if (sourceKeys.Count == 0)
            {
                return response;
            }

            var plan = new List<(JobKey OldKey, JobKey NewKey)>();
            var plannedTargets = new HashSet<JobKey>();
            var sourceSet = sourceKeys.ToHashSet();
            bool hasConflict = false;
            bool hasValidationError = false;

            foreach (var srcKey in sourceKeys)
            {
                string suffix = srcKey.Group.Length > normalizedOld.Length
                    ? srcKey.Group[normalizedOld.Length..]
                    : string.Empty;
                string targetGroup = normalizedNew + suffix;
                var dstKey = new JobKey(srcKey.Name, targetGroup);
                string fromLabel = $"{srcKey.Group}.{srcKey.Name}";

                if (IsSystemGroupOrSubgroup(targetGroup))
                {
                    hasValidationError = true;
                    response.Failed.Add(new RenameGroupErrorItem { From = fromLabel, Error = "群組名稱 System 為系統保留。" });
                    continue;
                }

                if (executingSet.Contains(srcKey))
                {
                    hasConflict = true;
                    response.Failed.Add(new RenameGroupErrorItem { From = fromLabel, Error = "排程執行中，無法變更名稱或群組。" });
                    continue;
                }

                bool targetExistsOutsideBatch = !dstKey.Equals(srcKey)
                    && !sourceSet.Contains(dstKey)
                    && await scheduler.CheckExists(dstKey, cancellationToken);
                if (targetExistsOutsideBatch || !plannedTargets.Add(dstKey))
                {
                    hasConflict = true;
                    response.Failed.Add(new RenameGroupErrorItem { From = fromLabel, Error = $"目標排程「{dstKey.Group}.{dstKey.Name}」已存在。" });
                    continue;
                }

                plan.Add((srcKey, dstKey));
            }

            if (response.Failed.Count > 0)
            {
                int status = hasValidationError && !hasConflict ? StatusCodes.Status400BadRequest : StatusCodes.Status409Conflict;
                throw new GroupRenameRejectedException(status, response);
            }

            if (dryRun)
            {
                foreach (var (oldKey, newKey) in plan)
                {
                    response.Renamed.Add(new RenameGroupItem
                    {
                        From = $"{oldKey.Group}.{oldKey.Name}",
                        To = $"{newKey.Group}.{newKey.Name}"
                    });
                }
                return response;
            }

            foreach (var (oldKey, newKey) in plan)
            {
                if (oldKey.Equals(newKey))
                {
                    continue;
                }

                await RenameJobCoreAsync(oldKey, newKey, cancellationToken);
                response.Renamed.Add(new RenameGroupItem
                {
                    From = $"{oldKey.Group}.{oldKey.Name}",
                    To = $"{newKey.Group}.{newKey.Name}"
                });
            }

            return response;
        }
        finally
        {
            RenameLock.Release();
        }
    }

    private async Task<JobInfo> RenameJobCoreAsync(JobKey oldKey, JobKey newKey, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var scheduler = await _schedulerFactory.GetScheduler(cancellationToken);

        var oldDetail = await scheduler.GetJobDetail(oldKey, cancellationToken);
        if (oldDetail == null)
        {
            throw new KeyNotFoundException($"找不到排程「{oldKey.Group}.{oldKey.Name}」。");
        }

        var executing = await scheduler.GetCurrentlyExecutingJobs(cancellationToken);
        if (executing.Any(x => x.JobDetail.Key.Equals(oldKey)))
        {
            throw new JobRenameConflictException("排程執行中，無法變更名稱或群組");
        }

        if (!oldKey.Equals(newKey) && await scheduler.CheckExists(newKey, cancellationToken))
        {
            throw new JobRenameConflictException($"目標排程「{newKey.Group}.{newKey.Name}」已存在。");
        }

        if (oldKey.Equals(newKey))
        {
            var existingAll = await _jobQueryService.GetAllJobsAsync(cancellationToken);
            return existingAll.First(j => j.JobGroup == oldKey.Group && j.JobName == oldKey.Name);
        }

        var oldTriggers = (await scheduler.GetTriggersOfJob(oldKey, cancellationToken)).ToList();
        var triggerSnapshots = new List<(ITrigger OldTrigger, TriggerState State)>(oldTriggers.Count);
        foreach (var t in oldTriggers)
        {
            var state = await scheduler.GetTriggerState(t.Key, cancellationToken);
            triggerSnapshots.Add((t, state));
        }

        bool isDisabled = oldDetail.JobDataMap.GetBoolOrDefault("IsDisabled", false);

        var newDataMap = new global::Quartz.JobDataMap();
        foreach (var kv in oldDetail.JobDataMap)
        {
            newDataMap[kv.Key] = kv.Value;
        }
        newDataMap["UpdatedAtUtc"] = DateTimeOffset.UtcNow.ToString("O");

        var newJob = JobBuilder.Create<ProcessRunnerJob>()
            .WithIdentity(newKey)
            .WithDescription(oldDetail.Description)
            .UsingJobData(newDataMap)
            .StoreDurably()
            .Build();

        var originalTriggerNames = ReadOriginalTriggerNames(oldDetail);
        var clonedTriggers = new List<(ITrigger Trigger, TriggerState OriginalState)>();

        foreach (var (oldTrigger, oldState) in triggerSnapshots)
        {
            var cloned = CloneTriggerForNewJob(oldTrigger, oldKey, newKey, originalTriggerNames);
            if (cloned.Key.Group == SystemJobs.SystemStartupTriggerGroup &&
                !cloned.Key.Equals(oldTrigger.Key) && await scheduler.CheckExists(cloned.Key, cancellationToken))
            {
                cloned = cloned.GetTriggerBuilder()
                    .WithIdentity($"{cloned.Key.Name}_{Guid.NewGuid():N}", cloned.Key.Group)
                    .Build();
            }
            clonedTriggers.Add((cloned, oldState));
        }

        var oldTriggerKeys = oldTriggers.Select(t => t.Key).ToList();
        bool unscheduledOld = false;
        bool addedNew = false;

        try
        {
            if (oldTriggerKeys.Count > 0)
            {
                await scheduler.UnscheduleJobs(oldTriggerKeys, cancellationToken);
                unscheduledOld = true;
            }

            await scheduler.AddJob(newJob, replace: false, storeNonDurableWhileAwaitingScheduling: true, cancellationToken);
            addedNew = true;

            bool anyPaused = isDisabled || clonedTriggers.Any(x => x.OriginalState == TriggerState.Paused);
            if (anyPaused)
            {
                // 停用中或含暫停觸發器時先暫停新 Job，確保在排入觸發器與 PauseTrigger 之間絕不會觸發
                await scheduler.PauseJob(newKey, cancellationToken);
            }

            foreach (var (newTrigger, originalState) in clonedTriggers)
            {
                bool shouldBePaused = isDisabled || originalState == TriggerState.Paused;
                if (shouldBePaused && newTrigger is IOperableTrigger opTrig)
                {
                    var nextFire = opTrig.GetNextFireTimeUtc();
                    if (!nextFire.HasValue || nextFire.Value <= DateTimeOffset.UtcNow.AddSeconds(5))
                    {
                        // 避免在 ScheduleJob 與 PauseTrigger 之間因已到期而立即觸發
                        opTrig.StartTimeUtc = DateTimeOffset.UtcNow.AddMinutes(5);
                        opTrig.SetNextFireTimeUtc(opTrig.StartTimeUtc);
                    }
                }

                await scheduler.ScheduleJob(newTrigger, cancellationToken);

                if (shouldBePaused)
                {
                    await scheduler.PauseTrigger(newTrigger.Key, cancellationToken);
                }
                else if (anyPaused)
                {
                    await scheduler.ResumeTrigger(newTrigger.Key, cancellationToken);
                }
            }

            bool deletedOld = await scheduler.DeleteJob(oldKey, cancellationToken);
            if (!deletedOld)
            {
                throw new InvalidOperationException($"無法刪除來源排程「{oldKey.Group}.{oldKey.Name}」。");
            }
        }
        catch
        {
            if (addedNew)
            {
                try { await scheduler.DeleteJob(newKey, CancellationToken.None); } catch { }
            }

            if (unscheduledOld)
            {
                foreach (var (oldTrigger, oldState) in triggerSnapshots)
                {
                    try
                    {
                        var restored = CloneTriggerForNewJob(oldTrigger, oldKey, oldKey, originalTriggerNames);
                        await scheduler.ScheduleJob(restored, CancellationToken.None);
                        if (oldState == TriggerState.Paused)
                        {
                            await scheduler.PauseTrigger(restored.Key, CancellationToken.None);
                        }
                    }
                    catch { }
                }

                if (isDisabled)
                {
                    try { await scheduler.PauseJob(oldKey, CancellationToken.None); } catch { }
                }
            }

            throw;
        }

        await UpdateDatabaseIdentityAsync(oldKey, newKey, cancellationToken);

        foreach (var oldTrigger in oldTriggers)
        {
            _misfireStore.Remove(oldTrigger.Key);
        }
        _concurrencyGate.RemoveIfIdle(oldKey);

        await _auditLogService.SaveAsync(
            SchedulerEventIds.JobRenamed,
            newKey.Name,
            newKey.Group,
            $"名稱由 {oldKey.Group}.{oldKey.Name} 變更為 {newKey.Group}.{newKey.Name}");

        sw.Stop();
        _logger.LogInformation(
            "排程已重新命名：OldKey={OldGroup}/{OldName}, NewKey={NewGroup}/{NewName}, TriggerCount={TriggerCount}, ElapsedMs={ElapsedMs}",
            oldKey.Group,
            oldKey.Name,
            newKey.Group,
            newKey.Name,
            clonedTriggers.Count,
            sw.ElapsedMilliseconds);

        var allJobs = await _jobQueryService.GetAllJobsAsync(cancellationToken);
        return allJobs.FirstOrDefault(j => j.JobGroup == newKey.Group && j.JobName == newKey.Name)
            ?? new JobInfo { JobGroup = newKey.Group, JobName = newKey.Name };
    }

    private static ITrigger CloneTriggerForNewJob(
        ITrigger oldTrigger,
        JobKey oldKey,
        JobKey newKey,
        IReadOnlyList<string> originalTriggerNames)
    {
        TriggerKey newTriggerKey;
        if (string.Equals(oldTrigger.Key.Group, SystemJobs.SystemStartupTriggerGroup, StringComparison.Ordinal))
        {
            string oldPrefix = $"{oldKey.Group}_{oldKey.Name}_";
            string suffix = oldTrigger.Key.Name.StartsWith(oldPrefix, StringComparison.Ordinal)
                ? oldTrigger.Key.Name[oldPrefix.Length..]
                : (originalTriggerNames.FirstOrDefault() ?? oldTrigger.Key.Name);
            newTriggerKey = new TriggerKey($"{newKey.Group}_{newKey.Name}_{suffix}", SystemJobs.SystemStartupTriggerGroup);
        }
        else
        {
            newTriggerKey = oldTrigger.Key;
        }

        var builder = oldTrigger.GetTriggerBuilder()
            .WithIdentity(newTriggerKey)
            .ForJob(newKey);

        var built = builder.Build();
        if (built is IOperableTrigger newOp && oldTrigger is IOperableTrigger oldOp)
        {
            newOp.StartTimeUtc = oldOp.StartTimeUtc;
            newOp.EndTimeUtc = oldOp.EndTimeUtc;
            newOp.SetNextFireTimeUtc(oldOp.GetNextFireTimeUtc());
            newOp.SetPreviousFireTimeUtc(oldOp.GetPreviousFireTimeUtc());
            newOp.MisfireInstruction = oldOp.MisfireInstruction;
        }

        return built;
    }

    private async Task UpdateDatabaseIdentityAsync(JobKey oldKey, JobKey newKey, CancellationToken cancellationToken)
    {
        await using var conn = _database.CreateMaintenanceConnection(busyTimeoutSeconds: 30);
        await conn.OpenAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        await ExecuteUpdateAsync(
            conn,
            tx,
            "UPDATE JobExecutionLogs SET JobGroup = @NewGroup, JobName = @NewName WHERE JobGroup = @OldGroup AND JobName = @OldName;",
            oldKey,
            newKey,
            cancellationToken);

        await ExecuteUpdateAsync(
            conn,
            tx,
            "UPDATE AuditLogs SET JobGroup = @NewGroup, JobName = @NewName WHERE JobGroup = @OldGroup AND JobName = @OldName;",
            oldKey,
            newKey,
            cancellationToken);

        await ExecuteUpdateAsync(
            conn,
            tx,
            "DELETE FROM JobRunSummary WHERE JobGroup = @NewGroup AND JobName = @NewName;",
            oldKey,
            newKey,
            cancellationToken);

        await ExecuteUpdateAsync(
            conn,
            tx,
            "UPDATE JobRunSummary SET JobGroup = @NewGroup, JobName = @NewName WHERE JobGroup = @OldGroup AND JobName = @OldName;",
            oldKey,
            newKey,
            cancellationToken);

        await tx.CommitAsync(cancellationToken);
    }

    private static async Task ExecuteUpdateAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sql,
        JobKey oldKey,
        JobKey newKey,
        CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@OldGroup", oldKey.Group);
        cmd.Parameters.AddWithValue("@OldName", oldKey.Name);
        cmd.Parameters.AddWithValue("@NewGroup", newKey.Group);
        cmd.Parameters.AddWithValue("@NewName", newKey.Name);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static IReadOnlyList<string> ReadOriginalTriggerNames(IJobDetail detail)
    {
        var raw = detail.JobDataMap.GetStringOrDefault("OriginalTriggers");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<string>();
        }

        try
        {
            var list = JsonSerializer.Deserialize<List<TriggerDto>>(raw);
            return list?.Select(t => t.TriggerName).ToList() ?? new List<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static void ValidateTargetIdentity(string newGroup, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException("任務名稱為必填欄位。");
        }

        if (string.IsNullOrWhiteSpace(newGroup))
        {
            throw new ArgumentException("任務群組為必填欄位。");
        }

        if (IsSystemGroupOrSubgroup(newGroup.Trim()))
        {
            throw new ArgumentException("群組名稱 System 為系統保留。");
        }
    }

    private static bool IsSystemGroupOrSubgroup(string group)
    {
        return SystemJobs.IsSystemGroup(group)
            || group.StartsWith(SystemJobs.SystemGroup + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGroupMatch(string candidate, string targetGroup)
    {
        return string.Equals(candidate, targetGroup, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(targetGroup + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
