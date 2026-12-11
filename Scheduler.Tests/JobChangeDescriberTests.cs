using System.Net.Http.Json;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class JobChangeDescriberTests
{
    private readonly HttpClient _client;

    public JobChangeDescriberTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
    }

    [Fact]
    public void A12_JobChangeDescriber_ReportsChangedFieldsTriggersAndTruncatesOver200Chars()
    {
        var longArg = new string('x', 240);
        var before = new JobInfo
        {
            JobName = "DiffJob",
            JobGroup = "Ops",
            Description = "舊描述",
            FileName = @"C:\Scripts\a.bat",
            Arguments = "",
            WorkingDirectory = @"C:\Scripts",
            IsHidden = false,
            MaxRunTimeSeconds = null,
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 10,
            RetryCount = 0,
            RetryDelaySeconds = 60,
            ConcurrencyRule = "Parallel",
            MaxOutputKB = 16,
            OutputEncoding = "OEM",
            SuccessExitCodes = "0",
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_Keep",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 9 * * ?"
                },
                new TriggerDto
                {
                    TriggerName = "T_Mod",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 7 * * ?"
                },
                new TriggerDto
                {
                    TriggerName = "T_Remove",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Weekly",
                    WeeklyInterval = 1,
                    CronExpression = "0 0 9 ? * MON"
                }
            }
        };

        var after = new ScheduleRequest
        {
            JobName = "DiffJob",
            JobGroup = "Ops",
            Description = "舊描述",
            FileName = @"C:\Scripts\b.bat",
            Arguments = longArg,
            WorkingDirectory = @"C:\Scripts",
            IsHidden = true,
            MaxRunTimeSeconds = 300,
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 30,
            RetryCount = 2,
            RetryDelaySeconds = 60,
            ConcurrencyRule = "DoNotStart",
            MaxOutputKB = 64,
            OutputEncoding = "UTF8",
            SuccessExitCodes = "0-7",
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_Keep",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 9 * * ?"
                },
                new TriggerDto
                {
                    TriggerName = "T_Mod",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 30 7 * * ?"
                },
                new TriggerDto
                {
                    TriggerName = "T_Add",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 8 * * ?"
                }
            }
        };

        var diff = JobChangeDescriber.Describe(before, after);
        Assert.NotNull(diff);

        Assert.Contains(@"執行檔：C:\Scripts\a.bat → C:\Scripts\b.bat", diff);
        Assert.Contains($"引數：(空白) → {new string('x', 200)}…", diff);
        Assert.Contains("隱藏視窗：否 → 是", diff);
        Assert.Contains("最大執行時間：不限 → 300", diff);
        Assert.Contains("補跑時間窗：10 → 30", diff);
        Assert.Contains("失敗重試次數：0 → 2", diff);
        Assert.Contains("並發規則：Parallel → DoNotStart", diff);
        Assert.Contains("保存輸出上限：16 → 64", diff);
        Assert.Contains("輸出編碼：OEM → UTF8", diff);
        Assert.Contains("成功代碼：0 → 0-7", diff);
        Assert.Contains("觸發程序：", diff);
        Assert.Contains("新增「", diff);
        Assert.Contains("修改「", diff);
        Assert.Contains("移除「", diff);
        Assert.DoesNotContain("描述：", diff);
        Assert.DoesNotContain("開始於：", diff);
    }

    [Fact]
    public void A12_JobChangeDescriber_ReturnsNullWhenIdentical()
    {
        var t = new TriggerDto
        {
            TriggerName = "T1",
            TriggerGroup = "DefaultGroup",
            UiTabType = "Daily",
            DailyInterval = 1,
            CronExpression = "0 0 8 * * ?",
            StartAt = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.FromHours(8))
        };

        var before = new JobInfo
        {
            JobName = "SameJob",
            JobGroup = "Ops",
            Description = "",
            FileName = "cmd.exe",
            Arguments = null,
            WorkingDirectory = null,
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 10,
            RetryCount = 0,
            RetryDelaySeconds = 60,
            ConcurrencyRule = "Parallel",
            MaxOutputKB = 16,
            OutputEncoding = "OEM",
            SuccessExitCodes = "0",
            Triggers = { t }
        };

        var after = new ScheduleRequest
        {
            JobName = "SameJob",
            JobGroup = "Ops",
            Description = "",
            FileName = "cmd.exe",
            Arguments = "",
            WorkingDirectory = "",
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = null,
            RetryCount = null,
            RetryDelaySeconds = null,
            ConcurrencyRule = "Parallel",
            MaxOutputKB = null,
            OutputEncoding = null,
            SuccessExitCodes = null,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T1",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 8 * * ?",
                    StartAt = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.FromHours(8))
                }
            }
        };

        Assert.Null(JobChangeDescriber.Describe(before, after));
    }

    [Fact]
    public async Task A12_UpdateJobApi_WritesDiffToAudit140_AndSkipsWhenNoChanges()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string group = $"A12Grp_{uid}";
        string name = "A12Job";

        var req = new ScheduleRequest
        {
            JobName = name,
            JobGroup = group,
            FileName = "cmd.exe",
            Arguments = "/c echo 1",
            IsHidden = true,
            MisfireGraceMinutes = 10
        };

        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        // 1. 無實質變更再次存檔 -> 不應產生 140
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
        var audits1 = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs?limit=200");
        Assert.DoesNotContain(audits1!, a => a.JobGroup == group && a.JobName == name && a.EventId == SchedulerEventIds.JobUpdated);

        // 2. 修改引數與補跑時間窗 -> 寫入 140 且內容含具體差異
        req.Arguments = "/c echo 2";
        req.MisfireGraceMinutes = 25;
        (await _client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        var audits2 = await _client.GetFromJsonAsync<List<AuditLogEntry>>("/api/jobs/auditlogs?limit=200");
        var updatedAudit = audits2!.FirstOrDefault(a => a.JobGroup == group && a.JobName == name && a.EventId == SchedulerEventIds.JobUpdated);
        Assert.NotNull(updatedAudit);
        Assert.Contains("引數：/c echo 1 → /c echo 2", updatedAudit!.Description);
        Assert.Contains("補跑時間窗：10 → 25", updatedAudit.Description);
    }
}
