using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Scheduler.Api.Controllers;
using Scheduler.Core.Models;
using Xunit;

namespace Scheduler.Tests;

[CollectionDefinition("ApiIntegration")]
public sealed class ApiIntegrationCollection : ICollectionFixture<JobsApiIntegrationFixture>
{
}

[Collection("ApiIntegration")]
public class JobsApiIntegrationTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public JobsApiIntegrationTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Theory]
    [InlineData("overwrite", "覆蓋")]
    [InlineData("skipExisting", "略過")]
    [InlineData("createOnly", "驗證失敗")]
    public async Task c2b_DuplicatePreview(string mode, string action)
    {
        var req = CreateIntervalRequest("dup_" + mode);
        var item = new JobExportItem { JobGroup = "財務 & # +", JobName = req.JobName,
            FileName = req.FileName, Triggers = req.Triggers, IsDisabled = true };
        var package = new JobExportPackage { Jobs = [item, item] };
        foreach (var dry in new[] { true, false })
        {
            using var response = await _client.PostAsJsonAsync($"/api/jobs/import?mode={mode}&dryRun={dry}", package);
            var result = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JobImportResult>();
            Assert.Equal(new[] { "新增", action }, result!.Details.Select(d => d.Action));
        }
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsImmediatelyWithoutQueryingSchedulerState()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var startedAt = DateTime.UtcNow;

        var health = await _client.GetFromJsonAsync<ApiHealthInfo>("/api/health", timeout.Token);

        Assert.NotNull(health);
        Assert.Equal("Healthy", health!.Status);
        Assert.True(health.ProcessId > 0);
        Assert.False(string.IsNullOrWhiteSpace(health.RequestId));
        Assert.InRange(health.ServerTimeUtc, startedAt.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public async Task HiddenProcess_WhenMaxRunTimeExpires_IsKilledAndLoggedAsStopped()
    {
        var request = CreateIntervalRequest("HiddenPingTimeout");
        request.FileName = "ping.exe";
        request.Arguments = "-n 10 -w 1000 127.0.0.1";
        request.MaxRunTimeSeconds = 1;
        request.IsHidden = true;
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();

        JobLogEntry? stopped = null;
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(7))
        {
            var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
            stopped = logs?.FirstOrDefault(x => x.EventId == 328);
            if (stopped != null)
            {
                break;
            }

            await Task.Delay(100);
        }

        Assert.NotNull(stopped);
        Assert.False(stopped!.IsSuccess);
        Assert.Contains("執行時間超過上限 1 秒", stopped.ErrorMessage);
        Assert.InRange(stopped.RunTimeMs, 800, 6000);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task CreateJob_ThenGetJobs_ReturnsCreatedJob()
    {
        var request = CreateIntervalRequest("CreateJob");

        var response = await _client.PostAsJsonAsync("/api/jobs", request);
        response.EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");

        var job = Assert.Single(jobs!, x => x.JobName == request.JobName && x.JobGroup == request.JobGroup);
        Assert.Equal("就緒", job.State);
        Assert.NotEmpty(job.Triggers);
        Assert.True(job.Triggers[0].NextFireTime.HasValue);
    }

    [Fact]
    public async Task DisabledJob_ManualTrigger_ReturnsConflict()
    {
        var request = CreateIntervalRequest("DisabledTrigger");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/pause", null)).EnsureSuccessStatusCode();

        var response = await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("排程已停用", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DisabledJob_Update_DoesNotAttachLiveTrigger()
    {
        var request = CreateIntervalRequest("DisabledUpdate");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/pause", null)).EnsureSuccessStatusCode();

        request.Description = "updated while disabled";
        request.Triggers[0].RepeatInterval = 2;
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, x => x.JobName == request.JobName);
        Assert.Equal("已停用", job.State);
        Assert.Null(job.Triggers[0].NextFireTime);
    }

    [Fact]
    public async Task ResumeDisabledJob_RebuildsFutureTrigger()
    {
        var request = CreateIntervalRequest("ResumeFuture");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/pause", null)).EnsureSuccessStatusCode();

        var response = await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/resume", null);
        response.EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, x => x.JobName == request.JobName);
        Assert.Equal("就緒", job.State);
        Assert.True(job.Triggers[0].NextFireTime > DateTime.Now);
    }

    [Fact]
    public async Task CreateSecondJob_DoesNotMutateExistingJob()
    {
        var first = CreateIntervalRequest("IsolationFirst");
        var second = CreateIntervalRequest("IsolationSecond");
        (await _client.PostAsJsonAsync("/api/jobs", first)).EnsureSuccessStatusCode();

        (await _client.PostAsJsonAsync("/api/jobs", second)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var firstJob = Assert.Single(jobs!, x => x.JobName == first.JobName && x.JobGroup == first.JobGroup);
        var secondJob = Assert.Single(jobs!, x => x.JobName == second.JobName && x.JobGroup == second.JobGroup);
        Assert.Equal("就緒", firstJob.State);
        Assert.Equal("就緒", secondJob.State);
        Assert.Single(firstJob.Triggers);
        Assert.True(firstJob.Triggers[0].NextFireTime.HasValue);
    }

    [Fact]
    public async Task PauseOneJob_DoesNotPauseOtherJobs()
    {
        var paused = CreateIntervalRequest("PauseOnlyThis");
        var unaffected = CreateIntervalRequest("PauseUnaffected");
        (await _client.PostAsJsonAsync("/api/jobs", paused)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/jobs", unaffected)).EnsureSuccessStatusCode();

        (await _client.PostAsync($"/api/jobs/{paused.JobGroup}/{paused.JobName}/pause", null)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var pausedJob = Assert.Single(jobs!, x => x.JobName == paused.JobName && x.JobGroup == paused.JobGroup);
        var unaffectedJob = Assert.Single(jobs!, x => x.JobName == unaffected.JobName && x.JobGroup == unaffected.JobGroup);
        Assert.Equal("已停用", pausedJob.State);
        Assert.Equal("就緒", unaffectedJob.State);
        Assert.True(unaffectedJob.Triggers[0].NextFireTime.HasValue);
    }

    [Fact]
    public async Task ResumeOneJob_DoesNotResumeOtherDisabledJobs()
    {
        var resumed = CreateIntervalRequest("ResumeOnlyThis");
        var stillDisabled = CreateIntervalRequest("ResumeUnaffected");
        (await _client.PostAsJsonAsync("/api/jobs", resumed)).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/jobs", stillDisabled)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{resumed.JobGroup}/{resumed.JobName}/pause", null)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{stillDisabled.JobGroup}/{stillDisabled.JobName}/pause", null)).EnsureSuccessStatusCode();

        (await _client.PostAsync($"/api/jobs/{resumed.JobGroup}/{resumed.JobName}/resume", null)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var resumedJob = Assert.Single(jobs!, x => x.JobName == resumed.JobName && x.JobGroup == resumed.JobGroup);
        var stillDisabledJob = Assert.Single(jobs!, x => x.JobName == stillDisabled.JobName && x.JobGroup == stillDisabled.JobGroup);
        Assert.Equal("就緒", resumedJob.State);
        Assert.Equal("已停用", stillDisabledJob.State);
    }

    [Fact]
    public async Task DuplicateTriggerKeyAcrossJobs_ReturnsBadRequest_AndKeepsExistingJobScheduled()
    {
        var first = CreateIntervalRequest("TriggerOwner");
        first.Triggers[0].TriggerName = "SharedTrigger";
        first.Triggers[0].TriggerGroup = "SharedTriggerGroup";
        (await _client.PostAsJsonAsync("/api/jobs", first)).EnsureSuccessStatusCode();

        var second = CreateIntervalRequest("TriggerConflict");
        second.Triggers[0].TriggerName = first.Triggers[0].TriggerName;
        second.Triggers[0].TriggerGroup = first.Triggers[0].TriggerGroup;
        var response = await _client.PostAsJsonAsync("/api/jobs", second);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("觸發器識別已被其他排程使用", await response.Content.ReadAsStringAsync());

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var firstJob = Assert.Single(jobs!, x => x.JobName == first.JobName && x.JobGroup == first.JobGroup);
        Assert.Equal("就緒", firstJob.State);
        Assert.True(firstJob.Triggers[0].NextFireTime.HasValue);
        Assert.DoesNotContain(jobs!, x => x.JobName == second.JobName && x.JobGroup == second.JobGroup);
    }

    [Fact]
    public async Task FailedUpdate_DoesNotDeleteExistingJob()
    {
        var request = CreateIntervalRequest("FailedUpdateKeepsOldJob");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        request.Triggers[0].CronExpression = "not a cron expression";
        request.Triggers[0].RepeatInterval = null;
        request.Triggers[0].RepeatIntervalMinutes = null;
        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var existingJob = Assert.Single(jobs!, x => x.JobName == request.JobName && x.JobGroup == request.JobGroup);
        Assert.Equal("就緒", existingJob.State);
        Assert.True(existingJob.Triggers[0].NextFireTime.HasValue);
    }

    [Fact]
    public async Task ExportJob_ReturnsImportablePackage()
    {
        var request = CreateIntervalRequest("ExportSingle");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var package = await _client.GetFromJsonAsync<JobExportPackage>($"/api/jobs/{request.JobGroup}/{request.JobName}/export");

        Assert.NotNull(package);
        Assert.Equal(1, package!.Version);
        var job = Assert.Single(package.Jobs);
        Assert.Equal(request.JobName, job.JobName);
        Assert.Equal(request.JobGroup, job.JobGroup);
        Assert.Equal(request.FileName, job.FileName);
        Assert.False(job.IsDisabled);
        Assert.NotEmpty(job.Triggers);
    }

    [Fact]
    public async Task ImportJobs_PreservesDisabledState()
    {
        var request = CreateIntervalRequest("ImportDisabled");
        var package = new JobExportPackage
        {
            Jobs = new List<JobExportItem>
            {
                new()
                {
                    JobName = request.JobName,
                    JobGroup = request.JobGroup,
                    Description = request.Description,
                    FileName = request.FileName,
                    Arguments = request.Arguments,
                    WorkingDirectory = request.WorkingDirectory,
                    MisfireActionFireAndProceed = request.MisfireActionFireAndProceed,
                    ConcurrencyRule = request.ConcurrencyRule,
                    IsHidden = request.IsHidden,
                    Author = request.Author,
                    Triggers = request.Triggers,
                    IsDisabled = true
                }
            }
        };

        var response = await _client.PostAsJsonAsync("/api/jobs/import", package);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JobImportResult>();

        Assert.NotNull(result);
        Assert.Equal(1, result!.ImportedCount);
        Assert.Equal(0, result.FailedCount);

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, x => x.JobName == request.JobName && x.JobGroup == request.JobGroup);
        Assert.Equal("已停用", job.State);
        Assert.Null(job.Triggers[0].NextFireTime);
    }

    [Fact]
    public async Task R03_UnknownUnit_Returns400()
    {
        var request = CreateIntervalRequest("R03UnknownUnit");
        request.Triggers[0].RepeatIntervalUnit = "Week";

        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("0 0 9 15 * ?")]
    [InlineData("0 0 9 ? 1,6 *")]
    [InlineData("0 0 9 ? * MON#1")]
    [InlineData("0 0 9 1/3 * ?")]
    public async Task R04_MonthlyOrNthDayWithRepeat_Returns400(string cron)
    {
        var request = CreateIntervalRequest("R04InvalidCombo");
        request.Triggers[0].CronExpression = cron;
        request.Triggers[0].RepeatInterval = 30;
        request.Triggers[0].RepeatIntervalUnit = "Minute";
        request.Triggers[0].UiTabType = "Monthly";

        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("不支援「重複工作每隔」", message);
    }

    [Fact]
    public async Task R04_RepeatDurationCrossingMidnight_Returns400()
    {
        var request = CreateIntervalRequest("R04CrossMidnight");
        request.Triggers[0].CronExpression = "0 0 22 * * ?";
        request.Triggers[0].RepeatInterval = 15;
        request.Triggers[0].RepeatIntervalUnit = "Minute";
        request.Triggers[0].RepeatDuration = 4;
        request.Triggers[0].RepeatDurationUnit = "Hour";
        request.Triggers[0].UiTabType = "Daily";

        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("跨越午夜", message);
    }

    [Fact]
    public async Task N04_InvalidTriggerValues_Return400()
    {
        var cases = new Action<TriggerDto>[]
        {
            t => t.RepeatInterval = 0,
            t => t.RepeatInterval = -5,
            t => t.WeeklyInterval = 0,
            t => t.RepeatDuration = 0,
            t => { t.StartAt = DateTimeOffset.UtcNow.AddHours(2); t.EndAt = DateTimeOffset.UtcNow.AddHours(1); },
            t => { t.RepeatInterval = null; t.CronExpression = "invalid cron"; },
            t => t.RepeatIntervalUnit = "Week",
            t => t.RepeatDurationUnit = "Second",
            t => { t.RepeatInterval = null; t.CronExpression = "0 0 9 1,L * ?"; }
        };

        foreach (var mutate in cases)
        {
            var request = CreateIntervalRequest("N04Invalid");
            mutate(request.Triggers[0]);
            var response = await _client.PostAsJsonAsync("/api/jobs", request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task R18_WeeklyWithoutDays_Returns400()
    {
        var request = CreateIntervalRequest("R18WeeklyEmpty");
        request.Triggers[0].RepeatInterval = null;
        request.Triggers[0].RepeatIntervalUnit = null;
        request.Triggers[0].CronExpression = null;
        request.Triggers[0].UiTabType = "Weekly";

        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task S6_RebuildTriggers_DryRunAndExecute_RebuildsOldDailyTriggerAndPreservesDisabled()
    {
        var activeRequest = CreateIntervalRequest("S6ActiveDaily");
        activeRequest.Triggers[0].StartAt = DateTimeOffset.UtcNow.AddMinutes(30);
        activeRequest.Triggers[0].RepeatInterval = 1;
        activeRequest.Triggers[0].RepeatIntervalUnit = "Day";
        (await _client.PostAsJsonAsync("/api/jobs", activeRequest)).EnsureSuccessStatusCode();

        // 模擬舊版資料庫中該排程被誤建為每 1 分鐘的 SimpleTrigger
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var oldTrigger = TriggerBuilder.Create()
            .WithIdentity(activeRequest.Triggers[0].TriggerName, activeRequest.Triggers[0].TriggerGroup)
            .ForJob(activeRequest.JobName, activeRequest.JobGroup)
            .StartAt(DateTimeOffset.UtcNow.AddMinutes(1))
            .WithSimpleSchedule(x => x.WithIntervalInMinutes(1).RepeatForever())
            .Build();
        await scheduler.RescheduleJob(oldTrigger.Key, oldTrigger);

        var disabledRequest = CreateIntervalRequest("S6Disabled");
        (await _client.PostAsJsonAsync("/api/jobs", disabledRequest)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{disabledRequest.JobGroup}/{disabledRequest.JobName}/pause", null)).EnsureSuccessStatusCode();

        var dryResponse = await _client.PostAsync("/api/admin/rebuild-triggers", null);
        dryResponse.EnsureSuccessStatusCode();
        var dryResult = await dryResponse.Content.ReadFromJsonAsync<RebuildTriggersResponse>();
        Assert.NotNull(dryResult);
        Assert.True(dryResult!.DryRun);
        Assert.Equal(0, dryResult.RebuiltCount);
        Assert.DoesNotContain(dryResult.Items, x => x.JobName == disabledRequest.JobName);
        var activeDry = Assert.Single(dryResult.Items, x => x.JobName == activeRequest.JobName);
        Assert.NotNull(activeDry.CurrentNextFireTime);
        Assert.NotNull(activeDry.RebuiltNextFireTime);
        Assert.True(activeDry.RebuiltNextFireTime > activeDry.CurrentNextFireTime);

        // DryRun 不可修改資料庫中既有觸發器
        var liveBeforeRebuild = await scheduler.GetTrigger(oldTrigger.Key) as ISimpleTrigger;
        Assert.Equal(TimeSpan.FromMinutes(1), liveBeforeRebuild!.RepeatInterval);

        var applyResponse = await _client.PostAsync("/api/admin/rebuild-triggers?dryRun=false", null);
        applyResponse.EnsureSuccessStatusCode();
        var applyResult = await applyResponse.Content.ReadFromJsonAsync<RebuildTriggersResponse>();
        Assert.NotNull(applyResult);
        Assert.False(applyResult!.DryRun);
        Assert.True(applyResult.RebuiltCount >= 1);

        var liveAfterRebuild = await scheduler.GetTrigger(oldTrigger.Key) as ISimpleTrigger;
        Assert.Equal(TimeSpan.FromHours(24), liveAfterRebuild!.RepeatInterval);

        var audits = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs");
        Assert.Contains(audits!, a => a.EventId == 144 && a.JobName == activeRequest.JobName);
    }

    [Fact]
    public async Task N14_MaxOutputKB_ValidationAndPersistence()
    {
        var invalidLow = CreateIntervalRequest("N14Low");
        invalidLow.MaxOutputKB = 0;
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/jobs", invalidLow)).StatusCode);

        var invalidHigh = CreateIntervalRequest("N14High");
        invalidHigh.MaxOutputKB = 1025;
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/jobs", invalidHigh)).StatusCode);

        var valid = CreateIntervalRequest("N14Valid");
        valid.MaxOutputKB = 64;
        (await _client.PostAsJsonAsync("/api/jobs", valid)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var saved = Assert.Single(jobs!, j => j.JobName == valid.JobName);
        Assert.Equal(64, saved.MaxOutputKB);

        var exportPkg = await _client.GetFromJsonAsync<JobExportPackage>($"/api/jobs/{valid.JobGroup}/{valid.JobName}/export");
        Assert.Equal(64, exportPkg!.Jobs.Single().MaxOutputKB);
    }

    [Fact]
    public async Task R12_ExitCodeNonZero_DefaultIsFailed203AndDisplaysExitCode()
    {
        var request = CreateIntervalRequest("R12DefaultFail");
        request.Arguments = "/c exit 1";
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();

        var finalLog = await WaitForFinalEventAsync(request.JobGroup, request.JobName);
        Assert.NotNull(finalLog);
        Assert.Equal(203, finalLog!.EventId);
        Assert.False(finalLog.IsSuccess);
        Assert.Equal(1, finalLog.ExitCode);

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        Assert.Equal("執行失敗 (1)", job.LastRunResult);
    }

    [Fact]
    public async Task R12_CustomSuccessExitCodesRange_MatchesAs201()
    {
        var request = CreateIntervalRequest("R12RangeSuccess");
        request.Arguments = "/c exit 3";
        request.SuccessExitCodes = "0-7";
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();

        var finalLog = await WaitForFinalEventAsync(request.JobGroup, request.JobName);
        Assert.NotNull(finalLog);
        Assert.Equal(201, finalLog!.EventId);
        Assert.True(finalLog.IsSuccess);
        Assert.Equal(3, finalLog.ExitCode);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("7-0")]
    [InlineData("0,,1")]
    public async Task R12_InvalidSuccessExitCodes_Returns400(string invalidCodes)
    {
        var request = CreateIntervalRequest("R12Invalid");
        request.SuccessExitCodes = invalidCodes;

        var response = await _client.PostAsJsonAsync("/api/jobs", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task R12_LegacyJobWithoutSuccessExitCodes_DefaultsToZero()
    {
        var request = CreateIntervalRequest("R12Legacy");
        request.Arguments = "/c exit 2";
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        // 模擬舊資料：移除 JobDataMap 中的 SuccessExitCodes
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var jobKey = new JobKey(request.JobName, request.JobGroup);
        var detail = await scheduler.GetJobDetail(jobKey);
        detail!.JobDataMap.Remove("SuccessExitCodes");
        await scheduler.AddJob(detail, replace: true, storeNonDurableWhileAwaitingScheduling: true);

        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();
        var finalLog = await WaitForFinalEventAsync(request.JobGroup, request.JobName);
        Assert.NotNull(finalLog);
        Assert.Equal(203, finalLog!.EventId);
        Assert.False(finalLog.IsSuccess);
    }

    [Fact]
    public async Task R12_MissingExecutable_ErrorMessageContainsFileNameAndWorkingDirectory()
    {
        var request = CreateIntervalRequest("R12MissingExe");
        request.FileName = "non_existent_tool_99999.exe";
        request.WorkingDirectory = Path.GetTempPath();
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null)).EnsureSuccessStatusCode();

        var finalLog = await WaitForFinalEventAsync(request.JobGroup, request.JobName);
        Assert.NotNull(finalLog);
        Assert.Equal(203, finalLog!.EventId);
        Assert.False(finalLog.IsSuccess);
        Assert.Contains("non_existent_tool_99999.exe", finalLog.ErrorMessage);
        Assert.Contains(Path.GetTempPath(), finalLog.ErrorMessage);
    }

    [Fact]
    public async Task N02_MisfiredTrigger_WritesEvent330AndIgnoresSystemCleanup()
    {
        var request = CreateIntervalRequest("N02MisfireJob");
        request.MisfireActionFireAndProceed = false;
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        using var listener = new Scheduler.Core.Services.MisfireRecorderListener(
            _services.GetRequiredService<ISchedulerFactory>(),
            _services.GetRequiredService<Scheduler.Core.Services.IJobExecutionLogService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler.Core.Services.MisfireRecorderListener>.Instance);

        var missedUtc = DateTimeOffset.UtcNow.AddMinutes(-5);
        var fakeTrigger = (Quartz.Spi.IOperableTrigger)TriggerBuilder.Create()
            .WithIdentity("N02FakeTrigger", request.JobGroup)
            .ForJob(request.JobName, request.JobGroup)
            .StartAt(missedUtc)
            .Build();
        fakeTrigger.SetNextFireTimeUtc(missedUtc);

        await listener.TriggerMisfired(fakeTrigger);

        var cleanupTrigger = (Quartz.Spi.IOperableTrigger)TriggerBuilder.Create()
            .WithIdentity("System_LogCleanup_Trigger", "System")
            .ForJob("System_LogCleanup", "System")
            .StartAt(missedUtc)
            .Build();
        cleanupTrigger.SetNextFireTimeUtc(missedUtc);
        await listener.TriggerMisfired(cleanupTrigger);
        await listener.FlushAsync();

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        var missedLog = Assert.Single(logs!, l => l.EventId == 330);
        Assert.False(missedLog.IsSuccess);
        Assert.Contains("依設定不補跑", missedLog.ErrorMessage);
        Assert.Contains(missedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"), missedLog.ErrorMessage);

        var cleanupLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>("/api/jobs/System/System_LogCleanup/logs");
        Assert.DoesNotContain(cleanupLogs!, l => l.EventId == 330);

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        Assert.Equal("錯過排程", job.LastRunResult);
    }

    [Fact]
    public void N02_AddJobViewModel_DefaultMisfireActionIsTrue()
    {
        var vm = new Scheduler.Ui.ViewModels.AddJobViewModel();
        Assert.True(vm.MisfireActionFireAndProceed);
    }

    [Fact]
    public async Task R09_QueryService_NextFireTimeSkipsOffWeek()
    {
        var todayLocal = DateTimeOffset.Now.ToLocalTime().Date;
        var thisSunday = Scheduler.Core.Helpers.WeeklyIntervalHelper.GetSundayOfWeek(todayLocal);
        var lastWeekSunday = thisSunday.AddDays(-7);

        var request = CreateIntervalRequest("R09SkipOffWeekQuery");
        request.MisfireActionFireAndProceed = false;
        request.Triggers = new List<TriggerDto>
        {
            new()
            {
                TriggerName = "R09QueryTrigger",
                TriggerGroup = "ApiTests",
                StartAt = new DateTimeOffset(lastWeekSunday.AddDays(1).AddHours(9)),
                CronExpression = "0 0 9 ? * MON,TUE,WED,THU,FRI,SAT,SUN",
                WeeklyInterval = 2,
                UiTabType = "Weekly"
            }
        };

        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        var nextFire = job.Triggers[0].NextFireTime;
        Assert.NotNull(nextFire);
        Assert.True(Scheduler.Core.Helpers.WeeklyIntervalHelper.IsActiveWeek(lastWeekSunday, 2, new DateTimeOffset(nextFire!.Value)));
    }

    [Fact]
    public async Task R09_SkippedWeeklyExecution_Writes323Without107()
    {
        var todayLocal = DateTimeOffset.Now.ToLocalTime().Date;
        var thisSunday = Scheduler.Core.Helpers.WeeklyIntervalHelper.GetSundayOfWeek(todayLocal);
        var lastWeekSunday = thisSunday.AddDays(-7);

        var request = CreateIntervalRequest("R09SkippedLog");
        request.Triggers = new List<TriggerDto>
        {
            new()
            {
                TriggerName = "R09SkippedTrigger",
                TriggerGroup = "ApiTests",
                StartAt = new DateTimeOffset(lastWeekSunday.AddDays(1).AddHours(9)),
                CronExpression = "0 0 9 ? * MON",
                WeeklyInterval = 2,
                UiTabType = "Weekly"
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var detail = await scheduler.GetJobDetail(new JobKey(request.JobName, request.JobGroup));
        var trigger = (Quartz.Spi.IOperableTrigger)(await scheduler.GetTrigger(new TriggerKey("R09SkippedTrigger", "ApiTests")))!;

        var firedBundle = new Quartz.Spi.TriggerFiredBundle(
            detail!,
            trigger,
            null,
            false,
            DateTimeOffset.UtcNow,
            new DateTimeOffset(thisSunday.AddDays(1).AddHours(9)),
            null,
            null);
        var jobContext = new Quartz.Impl.JobExecutionContextImpl(scheduler, firedBundle, null!);

        using var scope = _services.CreateScope();
        var runner = new Scheduler.Core.Jobs.ProcessRunnerJob(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Scheduler.Core.Jobs.ProcessRunnerJob>.Instance,
            scope.ServiceProvider.GetRequiredService<Scheduler.Core.Services.IJobExecutionLogService>(),
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>());
        await runner.Execute(jobContext);

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        Assert.Contains(logs!, l => l.EventId == 323 && l.ErrorMessage != null && l.ErrorMessage.Contains(lastWeekSunday.ToString("yyyy-MM-dd")));
        Assert.DoesNotContain(logs!, l => l.EventId == 107);
    }

    [Fact]
    public async Task R11_DoNotStart_ConcurrentTriggersInApi_WritesOneCompletionAndOne322WithCorrelationId()
    {
        var request = CreateIntervalRequest("R11ConcurrentApi");
        request.FileName = "ping.exe";
        request.Arguments = "-n 3 -w 500 127.0.0.1";
        request.ConcurrencyRule = "DoNotStart";
        request.IsHidden = true;
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        // 同時發出兩次手動觸發
        await Task.WhenAll(
            _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null),
            _client.PostAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/trigger", null));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        List<JobLogEntry>? logs = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
            if (logs != null && logs.Any(l => l.EventId == 201) && logs.Any(l => l.EventId == 322))
            {
                break;
            }

            await Task.Delay(150);
        }

        Assert.NotNull(logs);
        var completed = Assert.Single(logs!, l => l.EventId == 201);
        var skipped = Assert.Single(logs!, l => l.EventId == 322);
        Assert.Contains(completed.CorrelationId, skipped.ErrorMessage);
    }

    [Fact]
    public async Task N05_LastRunTime_UsesEvent100AndIgnoresConcurrencySkipped()
    {
        var request = CreateIntervalRequest("N05LastRunTime");
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var logService = _services.GetRequiredService<Scheduler.Core.Services.IJobExecutionLogService>();
        var workStartedUtc = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
        var skippedTriggerUtc = new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc);

        await logService.SaveAsync(100, "corr-100", request.JobName, request.JobGroup, workStartedUtc, 10, true, null, null, null, null);
        await logService.SaveAsync(107, "corr-skip", request.JobName, request.JobGroup, skippedTriggerUtc, 0, true, null, null, null, null);
        await logService.SaveAsync(322, "corr-skip", request.JobName, request.JobGroup, skippedTriggerUtc, 0, false, null, null, null, "依並發規則略過");

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        Assert.NotNull(job.Triggers[0].PreviousFireTime);
        Assert.Equal(workStartedUtc.ToLocalTime(), job.Triggers[0].PreviousFireTime!.Value);
    }

    [Fact]
    public async Task N03_CreateMode_ExistingJobReturns409_DefaultModeStillUpdates()
    {
        var request = CreateIntervalRequest("N03CreateMode");
        request.Description = "first";
        var createRes = await _client.PostAsJsonAsync("/api/jobs?mode=create", request);
        createRes.EnsureSuccessStatusCode();

        request.Description = "second-create";
        var dupRes = await _client.PostAsJsonAsync("/api/jobs?mode=create", request);
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);
        Assert.Contains("已存在", await dupRes.Content.ReadAsStringAsync());

        // 不帶 mode 時仍應正常更新，且不應被剛才失敗的 create 覆蓋
        var jobsAfterConflict = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Equal("first", Assert.Single(jobsAfterConflict!, j => j.JobName == request.JobName).Description);

        request.Description = "updated-default";
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();
        var jobsAfterUpdate = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Equal("updated-default", Assert.Single(jobsAfterUpdate!, j => j.JobName == request.JobName).Description);
    }

    [Fact]
    public async Task R04_JobQueryService_DisplaysCalendarIntervalTrigger()
    {
        var request = CreateIntervalRequest("R04CalQuery");
        request.Triggers = new List<TriggerDto>
        {
            new()
            {
                TriggerName = "R04CalTrigger",
                TriggerGroup = "ApiTests",
                StartAt = DateTimeOffset.UtcNow.AddDays(1),
                CronExpression = "0 30 8 * * ?",
                DailyInterval = 3,
                UiTabType = "Daily"
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        // 模擬無 OriginalTriggers 的純 live CalendarIntervalTrigger 查詢
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var detail = await scheduler.GetJobDetail(new JobKey(request.JobName, request.JobGroup));
        detail!.JobDataMap.Remove("OriginalTriggers");
        await scheduler.AddJob(detail, replace: true, storeNonDurableWhileAwaitingScheduling: true);

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        var t = Assert.Single(job.Triggers);
        Assert.Equal(3, t.DailyInterval);
        Assert.NotNull(t.CronExpression);
        Assert.Contains("每隔 3 天", t.HumanDescription);
    }

    [Fact]
    public async Task R16_PreviewApi_ReturnsNext10FireTimesWithWeeklyFilter()
    {
        var startAt = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.FromHours(8)); // 週一
        var previewReq = new TriggerPreviewRequest
        {
            Trigger = new TriggerDto
            {
                TriggerName = "PreviewBiWeekly",
                TriggerGroup = "PreviewGroup",
                StartAt = startAt,
                CronExpression = "0 0 9 ? * MON",
                WeeklyInterval = 2,
                UiTabType = "Weekly"
            },
            MisfireActionFireAndProceed = true,
            Count = 10
        };

        var res = await _client.PostAsJsonAsync("/api/triggers/preview", previewReq);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<TriggerPreviewResponse>();
        Assert.NotNull(body);
        Assert.Equal(10, body!.NextFireTimesLocal.Count);
        for (int i = 1; i < body.NextFireTimesLocal.Count; i++)
        {
            Assert.Equal(14, (body.NextFireTimesLocal[i] - body.NextFireTimesLocal[i - 1]).Days);
        }
    }

    [Fact]
    public async Task R16_PreviewApi_InvalidTriggerReturns400()
    {
        var previewReq = new TriggerPreviewRequest
        {
            Trigger = new TriggerDto
            {
                TriggerName = "InvalidPreview",
                TriggerGroup = "PreviewGroup",
                CronExpression = "invalid cron"
            }
        };

        var res = await _client.PostAsJsonAsync("/api/triggers/preview", previewReq);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task R17_CreatedAtUtc_PersistedPreservedOnUpdateAndNullForLegacy()
    {
        var req = CreateIntervalRequest("R17CreatedAt");
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        var firstJob = Assert.Single((await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs"))!, j => j.JobName == req.JobName);
        Assert.NotNull(firstJob.CreatedAtUtc);
        Assert.Null(firstJob.UpdatedAtUtc);
        var originalCreatedAt = firstJob.CreatedAtUtc!.Value;

        await Task.Delay(50);
        req.Description = "updated";
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        var updatedJob = Assert.Single((await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs"))!, j => j.JobName == req.JobName);
        Assert.Equal(originalCreatedAt, updatedJob.CreatedAtUtc);
        Assert.NotNull(updatedJob.UpdatedAtUtc);
        Assert.True(updatedJob.UpdatedAtUtc >= originalCreatedAt);

        // 匯出再刪除匯入應保留 CreatedAtUtc
        var pkg = await _client.GetFromJsonAsync<JobExportPackage>($"/api/jobs/{req.JobGroup}/{req.JobName}/export");
        Assert.Equal(originalCreatedAt, pkg!.Jobs.Single().CreatedAtUtc);
        (await _client.DeleteAsync($"/api/jobs/{req.JobGroup}/{req.JobName}")).EnsureSuccessStatusCode();
        (await _client.PostAsJsonAsync("/api/jobs/import", pkg)).EnsureSuccessStatusCode();

        var reimported = Assert.Single((await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs"))!, j => j.JobName == req.JobName);
        Assert.Equal(originalCreatedAt, reimported.CreatedAtUtc);

        // 舊資料無 CreatedAtUtc 應為 null 且 UI ViewModel 顯示空白 (null)
        var scheduler = await _services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var detail = await scheduler.GetJobDetail(new JobKey(req.JobName, req.JobGroup));
        detail!.JobDataMap.Remove("CreatedAtUtc");
        await scheduler.AddJob(detail, replace: true, storeNonDurableWhileAwaitingScheduling: true);

        var legacyJob = Assert.Single((await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs"))!, j => j.JobName == req.JobName);
        Assert.Null(legacyJob.CreatedAtUtc);
        var vm = new Scheduler.Ui.ViewModels.JobItemViewModel();
        vm.UpdateFromInfo(legacyJob);
        Assert.Null(vm.CreationDate);
    }

    [Fact]
    public async Task R20_LogOutputLoading_VerifiedViaIntegrationTest()
    {
        var req = CreateIntervalRequest("R20OutputLoad");
        req.Arguments = "/c echo R20_STDOUT_LINE";
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
        (await _client.PostAsync($"/api/jobs/{req.JobGroup}/{req.JobName}/trigger", null)).EnsureSuccessStatusCode();

        var final = await WaitForFinalEventAsync(req.JobGroup, req.JobName);
        Assert.NotNull(final);
        Assert.True(final!.HasOutput);

        var output = await _client.GetFromJsonAsync<JobLogOutputDto>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs/{final.Id}/output");
        Assert.NotNull(output);
        Assert.Contains("R20_STDOUT_LINE", output!.StdOut);
    }

    [Fact]
    public async Task R22_OutputEncoding_Utf8CapturesChineseWithoutGarbledText()
    {
        var req = CreateIntervalRequest("R22Utf8");
        req.IsHidden = true;
        req.OutputEncoding = "UTF8";
        req.FileName = "powershell.exe";
        req.Arguments = "-NoProfile -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; Write-Output 'R22_UTF8_繁體中文測試'\"";
        req.Triggers.Clear();

        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var saved = Assert.Single(jobs!, j => j.JobName == req.JobName);
        Assert.Equal("UTF8", saved.OutputEncoding);

        var exportPkg = await _client.GetFromJsonAsync<JobExportPackage>($"/api/jobs/{req.JobGroup}/{req.JobName}/export");
        Assert.Equal("UTF8", Assert.Single(exportPkg!.Jobs).OutputEncoding);

        (await _client.PostAsync($"/api/jobs/{req.JobGroup}/{req.JobName}/trigger", null)).EnsureSuccessStatusCode();
        var final = await WaitForFinalEventAsync(req.JobGroup, req.JobName);
        Assert.NotNull(final);

        var output = await _client.GetFromJsonAsync<JobLogOutputDto>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs/{final!.Id}/output");
        Assert.NotNull(output);
        Assert.Contains("R22_UTF8_繁體中文測試", output!.StdOut);
    }

    [Fact]
    public async Task R22_InvalidOutputEncoding_Returns400()
    {
        var req = CreateIntervalRequest("R22Invalid");
        req.OutputEncoding = "LATIN1";
        var res = await _client.PostAsJsonAsync("/api/jobs", req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task N10_LogsAndAuditLogs_SupportDateRangePaginationAndEventFilter()
    {
        var db = _services.GetRequiredService<Scheduler.Core.Services.ISchedulerDatabase>();
        var baseTime = DateTime.UtcNow.AddDays(-15);
        await using (var conn = db.CreateConnection())
        {
            await conn.OpenAsync();
            for (int i = 0; i < 4; i++)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT INTO JobExecutionLogs (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, ErrorMessage, CorrelationId, EventId)
                    VALUES (@JobName, @JobGroup, @FireTimeUtc, 10, 1, 0, NULL, @Corr, @EventId);";
                cmd.Parameters.AddWithValue("@JobName", "N10Job");
                cmd.Parameters.AddWithValue("@JobGroup", "N10Group");
                cmd.Parameters.AddWithValue("@FireTimeUtc", baseTime.AddHours(i));
                cmd.Parameters.AddWithValue("@Corr", $"n10_{i}");
                cmd.Parameters.AddWithValue("@EventId", i % 2 == 0 ? 100 : 201);
                await cmd.ExecuteNonQueryAsync();
            }

            for (int i = 0; i < 3; i++)
            {
                await using var acmd = conn.CreateCommand();
                acmd.CommandText = @"
                    INSERT INTO AuditLogs (EventId, EventTimeUtc, JobName, JobGroup, Description, AccountName)
                    VALUES (@EventId, @EventTimeUtc, 'N10Job', 'N10Group', @Desc, 'TEST\\user');";
                acmd.Parameters.AddWithValue("@EventId", i == 0 ? 140 : 141);
                acmd.Parameters.AddWithValue("@EventTimeUtc", baseTime.AddHours(i));
                acmd.Parameters.AddWithValue("@Desc", $"audit_{i}");
                await acmd.ExecuteNonQueryAsync();
            }
        }

        // 不帶 from 時預設只查 7 天內，故查不到 15 天前測試資料
        var defaultLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>("/api/jobs/N10Group/N10Job/logs");
        Assert.Empty(defaultLogs!);

        // 帶入 from/to 與 eventId 篩選與分頁
        var fromIso = Uri.EscapeDataString(baseTime.AddMinutes(-1).ToString("O"));
        var toIso = Uri.EscapeDataString(baseTime.AddHours(10).ToString("O"));

        var filteredLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/jobs/N10Group/N10Job/logs?from={fromIso}&to={toIso}&eventId=201");
        Assert.Equal(2, filteredLogs!.Count);
        Assert.All(filteredLogs, l => Assert.Equal(201, l.EventId));

        var pagedLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/jobs/N10Group/N10Job/logs?from={fromIso}&to={toIso}&limit=2&offset=1");
        Assert.Equal(2, pagedLogs!.Count);
        Assert.Equal("n10_2", pagedLogs[0].CorrelationId);
        Assert.Equal("n10_1", pagedLogs[1].CorrelationId);

        var filteredAudits = await _client.GetFromJsonAsync<List<AuditLogEntry>>(
            $"/api/jobs/auditlogs?from={fromIso}&to={toIso}&eventId=141&limit=1&offset=1");
        Assert.Single(filteredAudits!);
        Assert.Equal("audit_1", filteredAudits![0].Description);
    }

    [Fact]
    public async Task N11_ImportModes_OverwriteSkipCreateOnlyAndDryRun()
    {
        var existing = CreateIntervalRequest("N11Existing");
        existing.Description = "original";
        (await _client.PostAsJsonAsync("/api/jobs", existing)).EnsureSuccessStatusCode();

        static JobExportItem ToExport(ScheduleRequest req) => new()
        {
            JobName = req.JobName,
            JobGroup = req.JobGroup,
            Description = req.Description,
            FileName = req.FileName,
            Arguments = req.Arguments,
            WorkingDirectory = req.WorkingDirectory,
            MisfireActionFireAndProceed = req.MisfireActionFireAndProceed,
            ConcurrencyRule = req.ConcurrencyRule,
            IsHidden = req.IsHidden,
            Author = req.Author,
            Triggers = req.Triggers
        };

        var pkg = new JobExportPackage
        {
            Jobs = new List<JobExportItem>
            {
                ToExport(new ScheduleRequest
                {
                    JobName = "N11Existing",
                    JobGroup = existing.JobGroup,
                    Description = "modified",
                    FileName = "cmd.exe",
                    Triggers = existing.Triggers
                }),
                ToExport(CreateIntervalRequest("N11BrandNew"))
            }
        };

        // 1. 非法 mode 回 400
        var invalidRes = await _client.PostAsJsonAsync("/api/jobs/import?mode=invalidMode", pkg);
        Assert.Equal(HttpStatusCode.BadRequest, invalidRes.StatusCode);

        // 2. dryRun=true 不寫入資料庫，回報預期動作
        var dryRes = await _client.PostAsJsonAsync("/api/jobs/import?mode=overwrite&dryRun=true", pkg);
        dryRes.EnsureSuccessStatusCode();
        var dryResult = await dryRes.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.True(dryResult!.DryRun);
        Assert.Equal(2, dryResult.ImportedCount);
        Assert.Equal("覆蓋", dryResult.Details.Single(d => d.JobKey == $"{existing.JobGroup}/N11Existing").Action);
        Assert.Equal("新增", dryResult.Details.Single(d => d.JobKey == $"{existing.JobGroup}/N11BrandNew").Action);

        var jobsAfterDry = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.NotNull(jobsAfterDry);
        Assert.Equal("original", jobsAfterDry!.Single(j => j.JobName == "N11Existing").Description);
        Assert.DoesNotContain(jobsAfterDry!, j => j.JobName == "N11BrandNew");

        // 3. skipExisting：既有略過、新增寫入
        var skipRes = await _client.PostAsJsonAsync("/api/jobs/import?mode=skipExisting", pkg);
        skipRes.EnsureSuccessStatusCode();
        var skipResult = await skipRes.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, skipResult!.SkippedCount);
        Assert.Equal(1, skipResult.ImportedCount);
        Assert.Equal("略過", skipResult.Details.Single(d => d.JobKey == $"{existing.JobGroup}/N11Existing").Action);

        var jobsAfterSkip = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.NotNull(jobsAfterSkip);
        Assert.Equal("original", jobsAfterSkip!.Single(j => j.JobName == "N11Existing").Description);
        Assert.Contains(jobsAfterSkip!, j => j.JobName == "N11BrandNew");

        // 4. createOnly：既有回報失敗
        var createRes = await _client.PostAsJsonAsync("/api/jobs/import?mode=createOnly", new JobExportPackage { Jobs = new() { pkg.Jobs[0] } });
        createRes.EnsureSuccessStatusCode();
        var createResult = await createRes.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, createResult!.FailedCount);
        Assert.Equal("驗證失敗", createResult.Details.Single().Action);

        // 5. 預設 overwrite：覆蓋更新
        var overwriteRes = await _client.PostAsJsonAsync("/api/jobs/import", new JobExportPackage { Jobs = new() { pkg.Jobs[0] } });
        overwriteRes.EnsureSuccessStatusCode();
        var overwriteResult = await overwriteRes.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, overwriteResult!.ImportedCount);
        Assert.Equal("覆蓋", overwriteResult.Details.Single().Action);

        var jobsAfterOverwrite = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        Assert.Equal("modified", jobsAfterOverwrite!.Single(j => j.JobName == "N11Existing").Description);
    }

    [Fact]
    public async Task N12_AuditLog_IncludesClientUserAndMachineHeaders()
    {
        var req = CreateIntervalRequest("N12AuditHeaders");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/jobs")
        {
            Content = JsonContent.Create(req)
        };
        message.Headers.TryAddWithoutValidation("X-Client-User", @"CORP\alice");
        message.Headers.TryAddWithoutValidation("X-Client-Machine", "WORKSTATION01");

        var res = await _client.SendAsync(message);
        res.EnsureSuccessStatusCode();

        var audits = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs");
        var entry = audits!.FirstOrDefault(a => a.JobName == req.JobName);
        Assert.NotNull(entry);
        Assert.Contains(@"CORP\alice@WORKSTATION01（經由 ", entry!.AccountName);
    }

    private async Task<JobLogEntry?> WaitForFinalEventAsync(string group, string name, int timeoutSeconds = 8)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
        {
            var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{group}/{name}/logs");
            var finalEvent = logs?.FirstOrDefault(x => x.EventId is 201 or 203 or 322 or 323 or 328 or 330 or 331);
            if (finalEvent != null)
            {
                return finalEvent;
            }

            await Task.Delay(100);
        }

        return null;
    }

    [Fact]
    public async Task b3b_ConcurrentDeletesOnlyReportOneSuccess()
    {
        var req = CreateIntervalRequest("ConcurrentDelete");
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
        var url = $"/api/jobs/{req.JobGroup}/{req.JobName}";
        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => _client.DeleteAsync(url)));
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Equal(11, responses.Count(r => r.StatusCode == HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task b3a_NullBatchItemsFailIndividually()
    {
        var package = new JobExportPackage
        {
            Jobs = { null!, new JobExportItem { JobName = "Valid", JobGroup = "B3", FileName = "cmd.exe" } }
        };
        var response = await _client.PostAsJsonAsync("/api/jobs/import?dryRun=true", package);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JobImportResult>();
        Assert.Equal(1, result!.ImportedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(2, result.Details.Count);
    }

    [Fact]
    public async Task b3a_NullTriggerReturnsBadRequest()
    {
        var req = CreateIntervalRequest("NullTrigger");
        req.Triggers.Add(null!);
        var response = await _client.PostAsJsonAsync("/api/jobs", req);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task b3a_NullWindowsXmlItemReturnsIndividualResult()
    {
        var response = await _client.PostAsJsonAsync("/api/windows-tasks/convert", new object?[] { null });
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<WindowsTaskConversion>>();
        Assert.Equal("Unsupported", Assert.Single(results!).Status);
    }

    private static ScheduleRequest CreateIntervalRequest(string jobName)
    {
        return new ScheduleRequest
        {
            JobName = jobName,
            JobGroup = "ApiTests",
            Description = "integration test",
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            WorkingDirectory = "",
            MisfireActionFireAndProceed = false,
            ConcurrencyRule = "DoNotStart",
            IsHidden = true,
            Author = "test",
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = $"{jobName}_trigger",
                    TriggerGroup = "ApiTests",
                    StartAt = DateTimeOffset.UtcNow.AddMinutes(-10),
                    RepeatInterval = 1,
                    RepeatIntervalUnit = "Minute",
                    UiTabType = "Interval"
                }
            }
        };
    }

}

public sealed class JobsApiIntegrationFixture : IDisposable
{
    private readonly string _tempDir;
    private readonly string _originalCurrentDirectory;
    private readonly WebApplicationFactory<Program> _factory;

    public HttpClient Client { get; }
    public IServiceProvider Services => _factory.Services;

    public JobsApiIntegrationFixture()
    {
        _originalCurrentDirectory = Directory.GetCurrentDirectory();
        _tempDir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var repoRoot = FindRepoRoot();
        File.Copy(Path.Combine(repoRoot, "Scheduler.Api", "tables_sqlite.sql"), Path.Combine(_tempDir, "tables_sqlite.sql"));
        Directory.SetCurrentDirectory(_tempDir);

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(_tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.ConfigureServices(services =>
                {
                    var eventLogDescriptors = services
                        .Where(d => d.ServiceType == typeof(Microsoft.Extensions.Logging.ILoggerProvider)
                            && d.ImplementationType?.FullName?.Contains("EventLogLoggerProvider", StringComparison.Ordinal) == true)
                        .ToList();
                    foreach (var descriptor in eventLogDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                });
            });

        Client = _factory.CreateClient();
    }

    public void Dispose()
    {
        try
        {
            var schedulerFactory = _factory.Services.GetService<ISchedulerFactory>();
            if (schedulerFactory != null)
            {
                var scheduler = schedulerFactory.GetScheduler().GetAwaiter().GetResult();
                if (!scheduler.IsShutdown)
                {
                    scheduler.Shutdown(waitForJobsToComplete: false).GetAwaiter().GetResult();
                }
            }
        }
        catch
        {
            // Best effort shutdown before host disposal.
        }

        Client.Dispose();
        _factory.Dispose();
        Quartz.Logging.LogContext.SetCurrentLogProvider(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        Directory.SetCurrentDirectory(_originalCurrentDirectory);
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best effort cleanup; SQLite can briefly retain handles after host disposal.
        }
    }

    private static string FindRepoRoot([CallerFilePath] string? sourceFilePath = null)
    {
        var sourceDirectory = string.IsNullOrWhiteSpace(sourceFilePath)
            ? null
            : Path.GetDirectoryName(sourceFilePath);

        foreach (var startPath in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), sourceDirectory })
        {
            if (string.IsNullOrWhiteSpace(startPath))
            {
                continue;
            }

            var dir = new DirectoryInfo(startPath);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        throw new DirectoryNotFoundException("Unable to locate QuartzTaskScheduler.slnx from test output directory.");
    }
}
