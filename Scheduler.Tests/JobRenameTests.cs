using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class JobRenameTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public JobRenameTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Fact]
    public async Task A1_RenameJob_PreservesSettingsTriggersNextFireTime_MigratesHistoryAndWrites145()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string oldGroup = $"A1Old\\{uid}";
        string oldName = "DailyReport";
        string newGroup = $"A1New\\{uid}";
        string newName = "RenamedReport";

        var futureStart = DateTimeOffset.Now.AddMinutes(30);
        var req = new ScheduleRequest
        {
            JobName = oldName,
            JobGroup = oldGroup,
            Description = "原始描述",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            SuccessExitCodes = "0-2",
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 15,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = $"T_{uid}",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 8 * * ?",
                    StartAt = futureStart
                }
            }
        };

        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        // 先手動觸發一次以產生歷程與摘要
        (await _client.PostAsync($"/api/jobs/{Uri.EscapeDataString(oldGroup)}/{Uri.EscapeDataString(oldName)}/trigger", null)).EnsureSuccessStatusCode();
        await WaitForEventAsync(oldGroup, oldName, SchedulerEventIds.ActionCompleted);

        var beforeJobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var beforeJob = Assert.Single(beforeJobs!, j => j.JobGroup == oldGroup && j.JobName == oldName);
        var expectedNextFire = beforeJob.Triggers[0].NextFireTime;

        var renameResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{Uri.EscapeDataString(oldGroup)}/{Uri.EscapeDataString(oldName)}/rename",
            new RenameJobRequest { NewGroup = newGroup, NewName = newName });
        renameResp.EnsureSuccessStatusCode();

        var afterJob = await renameResp.Content.ReadFromJsonAsync<JobInfo>();
        Assert.NotNull(afterJob);
        Assert.Equal(newGroup, afterJob!.JobGroup);
        Assert.Equal(newName, afterJob.JobName);
        Assert.Equal("原始描述", afterJob.Description);
        Assert.Equal("0-2", afterJob.SuccessExitCodes);
        Assert.Equal(expectedNextFire, afterJob.Triggers[0].NextFireTime);
        Assert.StartsWith("成功執行", afterJob.LastRunResult);

        // 舊名稱不存在、新名稱存在
        var allJobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.DoesNotContain(allJobs!, j => j.JobGroup == oldGroup && j.JobName == oldName);
        Assert.Contains(allJobs!, j => j.JobGroup == newGroup && j.JobName == newName);

        // 歷程與管理記錄已遷移且寫入 145
        var newLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/jobs/{Uri.EscapeDataString(newGroup)}/{Uri.EscapeDataString(newName)}/logs");
        Assert.Contains(newLogs!, l => l.EventId == SchedulerEventIds.ActionCompleted);

        var oldLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/jobs/{Uri.EscapeDataString(oldGroup)}/{Uri.EscapeDataString(oldName)}/logs");
        Assert.Empty(oldLogs!);

        var audits = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs?limit=200");
        var renamedAudit = audits!.FirstOrDefault(a =>
            a.EventId == SchedulerEventIds.JobRenamed && a.JobGroup == newGroup && a.JobName == newName);
        Assert.NotNull(renamedAudit);
        Assert.Contains($"{oldGroup}.{oldName}", renamedAudit!.Description);
        Assert.Contains($"{newGroup}.{newName}", renamedAudit.Description);
    }

    [Fact]
    public async Task A1_RenameDisabledJob_DoesNotFireAndDoesNotMisfire()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string oldGroup = $"A1Disabled_{uid}";
        string oldName = "PausedJob";
        string newGroup = $"A1DisabledNew_{uid}";
        string newName = "PausedJobNew";

        var req = new ScheduleRequest
        {
            JobName = oldName,
            JobGroup = oldGroup,
            FileName = "cmd.exe",
            Arguments = "/c echo should_not_run",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = $"T_Dis_{uid}",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Interval",
                    RepeatInterval = 1,
                    RepeatIntervalUnit = "Minute",
                    StartAt = DateTimeOffset.Now.AddMinutes(-2)
                }
            }
        };

        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{oldGroup}/{oldName}/pause", null)).EnsureSuccessStatusCode();

        // 為加強驗證：同時於 Quartz 掛上一個已暫停的一秒週期觸發器，確保改名過程中也不會觸發
        using (var scope = _services.CreateScope())
        {
            var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler();
            var trigKey = new TriggerKey($"T_LivePaused_{uid}", "DefaultGroup");
            var pausedTrigger = TriggerBuilder.Create()
                .WithIdentity(trigKey)
                .ForJob(new JobKey(oldName, oldGroup))
                .StartAt(DateTimeOffset.UtcNow.AddSeconds(2))
                .WithSimpleSchedule(x => x.WithIntervalInSeconds(1).RepeatForever())
                .Build();
            await scheduler.ScheduleJob(pausedTrigger);
            await scheduler.PauseTrigger(trigKey);
        }

        // 等到原 StartAt 時間已過，再執行改名，確保改名當下若沒保持 Paused 就會立刻觸發
        await Task.Delay(2200);

        var renameResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{oldGroup}/{oldName}/rename",
            new RenameJobRequest { NewGroup = newGroup, NewName = newName });
        renameResp.EnsureSuccessStatusCode();
        var info = await renameResp.Content.ReadFromJsonAsync<JobInfo>();
        Assert.Equal("已停用", info!.State);

        await Task.Delay(1500);

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{newGroup}/{newName}/logs");
        Assert.Empty(logs!);
    }

    [Fact]
    public async Task A1_RenameJob_RunningOrConflictOrSystemGroup_Returns409Or400_AndPreservesSource()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string group = $"A1Err_{uid}";

        // 1. 目標存在 -> 409
        var jobA = new ScheduleRequest { JobName = "JobA", JobGroup = group, FileName = "cmd.exe", Arguments = "/c echo a", IsHidden = true };
        var jobB = new ScheduleRequest { JobName = "JobB", JobGroup = group, FileName = "cmd.exe", Arguments = "/c echo b", IsHidden = true };
        (await _client.PostAsJsonAsync("/api/jobs", jobA)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/jobs", jobB)).EnsureSuccessStatusCode();

        var conflictResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{group}/JobA/rename",
            new RenameJobRequest { NewGroup = group, NewName = "JobB" });
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);

        // 2. System 群組 -> 400
        var sysResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{group}/JobA/rename",
            new RenameJobRequest { NewGroup = "System", NewName = "JobA" });
        Assert.Equal(HttpStatusCode.BadRequest, sysResp.StatusCode);

        // 3. 執行中 -> 409
        var runningJob = new ScheduleRequest
        {
            JobName = "RunningJob",
            JobGroup = group,
            FileName = "ping.exe",
            Arguments = "-n 5 -w 1000 127.0.0.1",
            IsHidden = true
        };
        (await _client.PostAsJsonAsync("/api/jobs", runningJob)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{group}/RunningJob/trigger", null)).EnsureSuccessStatusCode();

        // 等待進入執行中
        await Task.Delay(400);
        var runningResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{group}/RunningJob/rename",
            new RenameJobRequest { NewGroup = group, NewName = "RunningRenamed" });
        Assert.Equal(HttpStatusCode.Conflict, runningResp.StatusCode);
        Assert.Contains("排程執行中", await runningResp.Content.ReadAsStringAsync());

        // 中止清理並確認來源仍存在
        (await _client.PostAsync($"/api/jobs/{group}/RunningJob/interrupt", null)).EnsureSuccessStatusCode();
        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Contains(jobs!, j => j.JobGroup == group && j.JobName == "RunningJob");
        Assert.Contains(jobs!, j => j.JobGroup == group && j.JobName == "JobA");
    }

    [Fact]
    public async Task A1_RenameGroup_IncludesSubgroups_AllOrNothingPrecheckAndDryRun()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string srcGroup = $"GrpOld_{uid}";
        string srcSub = $"{srcGroup}\\Sub";
        string dstGroup = $"GrpNew_{uid}";

        (await _client.PostAsJsonAsync("/api/jobs", new ScheduleRequest { JobName = "J1", JobGroup = srcGroup, FileName = "cmd.exe", Arguments = "/c echo 1", IsHidden = true })).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/jobs", new ScheduleRequest { JobName = "J2", JobGroup = srcSub, FileName = "cmd.exe", Arguments = "/c echo 2", IsHidden = true })).EnsureSuccessStatusCode();
        // 先在目標放一個撞名項目造成整批衝突
        (await _client.PostAsJsonAsync("/api/jobs", new ScheduleRequest { JobName = "J2", JobGroup = $"{dstGroup}\\Sub", FileName = "cmd.exe", Arguments = "/c echo c", IsHidden = true })).EnsureSuccessStatusCode();

        var failResp = await _client.PostAsJsonAsync("/api/jobs/groups/rename", new RenameGroupRequest
        {
            OldGroup = srcGroup,
            NewGroup = dstGroup,
            DryRun = false
        });
        Assert.Equal(HttpStatusCode.Conflict, failResp.StatusCode);
        var failBody = await failResp.Content.ReadFromJsonAsync<RenameGroupResponse>();
        Assert.NotEmpty(failBody!.Failed);

        // J1 不可被部分改名
        var jobsAfterFail = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Contains(jobsAfterFail!, j => j.JobGroup == srcGroup && j.JobName == "J1");

        // 刪除衝突項目後先 dryRun=true
        (await _client.DeleteAsync($"/api/jobs/{Uri.EscapeDataString($"{dstGroup}\\Sub")}/J2")).EnsureSuccessStatusCode();

        var dryResp = await _client.PostAsJsonAsync("/api/jobs/groups/rename", new RenameGroupRequest
        {
            OldGroup = srcGroup,
            NewGroup = dstGroup,
            DryRun = true
        });
        dryResp.EnsureSuccessStatusCode();
        var dryBody = await dryResp.Content.ReadFromJsonAsync<RenameGroupResponse>();
        Assert.Equal(2, dryBody!.Renamed.Count);

        var jobsAfterDry = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Contains(jobsAfterDry!, j => j.JobGroup == srcGroup && j.JobName == "J1");
        Assert.DoesNotContain(jobsAfterDry!, j => j.JobGroup == dstGroup && j.JobName == "J1");

        // 正式執行
        var realResp = await _client.PostAsJsonAsync("/api/jobs/groups/rename", new RenameGroupRequest
        {
            OldGroup = srcGroup,
            NewGroup = dstGroup,
            DryRun = false
        });
        realResp.EnsureSuccessStatusCode();
        var realBody = await realResp.Content.ReadFromJsonAsync<RenameGroupResponse>();
        Assert.Equal(2, realBody!.Renamed.Count);

        var jobsAfterReal = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Contains(jobsAfterReal!, j => j.JobGroup == dstGroup && j.JobName == "J1");
        Assert.Contains(jobsAfterReal!, j => j.JobGroup == $"{dstGroup}\\Sub" && j.JobName == "J2");
    }

    [Fact]
    public async Task A1_RenameJob_TransfersPendingRetryAndStartupTriggers()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string oldGroup = $"A1Sys_{uid}";
        string oldName = "SysJob";
        string newGroup = $"A1SysNew_{uid}";
        string newName = "SysJobNew";
        string trigName = $"OnStart_{uid}";

        (await _client.PostAsJsonAsync("/api/jobs", new ScheduleRequest
        {
            JobName = oldName,
            JobGroup = oldGroup,
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = trigName,
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "OnStartup",
                    StartupDelaySeconds = 60
                }
            }
        })).EnsureSuccessStatusCode();

        using (var scope = _services.CreateScope())
        {
            var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler();
            var oldKey = new JobKey(oldName, oldGroup);

            var retryTrigger = TriggerBuilder.Create()
                .WithIdentity($"Retry_{uid}", SystemJobs.SystemRetryTriggerGroup)
                .ForJob(oldKey)
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(5))
                .UsingJobData("TriggerReason", "Retry")
                .Build();
            var startupTrigger = TriggerBuilder.Create()
                .WithIdentity($"{oldGroup}_{oldName}_{trigName}", SystemJobs.SystemStartupTriggerGroup)
                .ForJob(oldKey)
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(5))
                .UsingJobData("TriggerReason", "Startup")
                .Build();

            await scheduler.ScheduleJob(retryTrigger);
            await scheduler.ScheduleJob(startupTrigger);
        }

        var renameResp = await _client.PostAsJsonAsync(
            $"/api/jobs/{oldGroup}/{oldName}/rename",
            new RenameJobRequest { NewGroup = newGroup, NewName = newName });
        renameResp.EnsureSuccessStatusCode();

        using (var scope = _services.CreateScope())
        {
            var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler();
            var newKey = new JobKey(newName, newGroup);
            var triggers = await scheduler.GetTriggersOfJob(newKey);

            Assert.Contains(triggers, t => t.Key.Group == SystemJobs.SystemRetryTriggerGroup && t.Key.Name == $"Retry_{uid}");
            Assert.Contains(triggers, t =>
                t.Key.Group == SystemJobs.SystemStartupTriggerGroup
                && t.Key.Name == $"{newGroup}_{newName}_{trigName}");
            Assert.Null(await scheduler.GetTrigger(new TriggerKey($"{oldGroup}_{oldName}_{trigName}", SystemJobs.SystemStartupTriggerGroup)));
        }
    }

    private async Task WaitForEventAsync(string group, string name, int eventId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
                $"/api/jobs/{Uri.EscapeDataString(group)}/{Uri.EscapeDataString(name)}/logs");
            if (logs != null && logs.Any(l => l.EventId == eventId))
            {
                return;
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"等待事件 {eventId} 逾時。");
    }
}
