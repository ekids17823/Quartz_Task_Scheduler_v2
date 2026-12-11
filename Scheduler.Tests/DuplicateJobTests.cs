using System.Net;
using System.Net.Http.Json;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class DuplicateJobTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public DuplicateJobTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void F3_GenerateDuplicateName_FollowsCopyAndNumberingRules()
    {
        var existing = new List<(string Group, string Name)>
        {
            ("G1", "DailySync"),
            ("G2", "DailySync - 複本") // 不同群組不影響 G1
        };

        Assert.Equal("DailySync - 複本", MainViewModel.GenerateDuplicateName("DailySync", "G1", existing));

        existing.Add(("G1", "DailySync - 複本"));
        Assert.Equal("DailySync - 複本 (2)", MainViewModel.GenerateDuplicateName("DailySync", "G1", existing));

        existing.Add(("G1", "DailySync - 複本 (2)"));
        Assert.Equal("DailySync - 複本 (3)", MainViewModel.GenerateDuplicateName("DailySync", "G1", existing));
    }

    [Fact]
    public void F3_CreateForDuplicate_CopiesAllSettingsWithNewTriggerNamesAndIncludesOnStartup()
    {
        var source = new JobItemViewModel();
        source.UpdateFromInfo(new JobInfo
        {
            JobName = "BackupTask",
            JobGroup = "Ops\\Nightly",
            Description = "Nightly backup",
            FileName = "cmd.exe",
            Arguments = "/c echo backup",
            WorkingDirectory = "C:\\Work",
            MaxRunTimeSeconds = 90,
            MisfireActionFireAndProceed = true,
            MisfireGraceMinutes = 25,
            RetryCount = 3,
            RetryDelaySeconds = 45,
            ConcurrencyRule = "DoNotStart",
            IsHidden = true,
            MaxOutputKB = 64,
            OutputEncoding = "UTF8",
            SuccessExitCodes = "0-2",
            Author = "DOMAIN\\Operator",
            State = "已停用",
            CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-5),
            UpdatedAtUtc = DateTimeOffset.UtcNow.AddDays(-1),
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "orig-t1",
                    TriggerGroup = "DefaultGroup",
                    CronExpression = "0 0 2 * * ?",
                    UiTabType = "Daily"
                },
                new TriggerDto
                {
                    TriggerName = "orig-t2",
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "OnStartup",
                    StartupDelaySeconds = 45
                }
            }
        });

        var vm = AddJobViewModel.CreateForDuplicate(source, "BackupTask - 複本");

        Assert.True(vm.IsCreationMode);
        Assert.False(vm.IsEditMode);
        Assert.Equal("建立新排程", vm.WindowTitle);
        Assert.Equal("BackupTask - 複本", vm.JobName);
        Assert.Equal("Ops\\Nightly", vm.JobGroup);
        Assert.Equal("Nightly backup", vm.Description);
        Assert.Equal("cmd.exe", vm.FileName);
        Assert.Equal("/c echo backup", vm.Arguments);
        Assert.Equal("C:\\Work", vm.WorkingDirectory);
        Assert.Equal(90, vm.ComputeMaxRunTimeSeconds());
        Assert.True(vm.MisfireActionFireAndProceed);
        Assert.Equal(25, vm.MisfireGraceMinutes);
        Assert.Equal(3, vm.RetryCount);
        Assert.Equal(45, vm.RetryDelaySeconds);
        Assert.Equal("不要啟動新執行個體", vm.SelectedConcurrency);
        Assert.True(vm.IsHidden);
        Assert.Equal(64, vm.MaxOutputKB);
        Assert.Equal("UTF8", vm.OutputEncoding);
        Assert.Equal("0-2", vm.SuccessExitCodes);
        Assert.Equal("DOMAIN\\Operator", vm.Author);
        Assert.Empty(vm.Logs);

        Assert.Equal(2, vm.Triggers.Count);
        Assert.NotEqual("orig-t1", vm.Triggers[0].TriggerName);
        Assert.NotEqual("orig-t2", vm.Triggers[1].TriggerName);
        Assert.NotEqual(vm.Triggers[0].TriggerName, vm.Triggers[1].TriggerName);
        Assert.True(Guid.TryParse(vm.Triggers[0].TriggerName, out _));
        Assert.Equal("OnStartup", vm.Triggers[1].UiTabType);
        Assert.Equal(45, vm.Triggers[1].StartupDelaySeconds);
    }

    [Fact]
    public async Task F3_DuplicateApiCreateMode_DoesNotModifySource_AndReturns409OnDuplicateName()
    {
        var sourceReq = new ScheduleRequest
        {
            JobName = $"F3Source_{Guid.NewGuid():N}",
            JobGroup = "F3Group",
            Description = "Source job",
            FileName = "cmd.exe",
            Arguments = "/c echo src",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = "DefaultGroup",
                    StartAt = DateTimeOffset.UtcNow.AddMinutes(20),
                    UiTabType = "OneTime"
                }
            }
        };

        (await _fixture.Client.PostAsJsonAsync("/api/jobs", sourceReq)).EnsureSuccessStatusCode();
        (await _fixture.Client.PostAsync($"/api/jobs/{sourceReq.JobGroup}/{sourceReq.JobName}/pause", null)).EnsureSuccessStatusCode();

        // 同名送出 mode=create 應回 409 且不覆蓋停用狀態
        var conflictResp = await _fixture.Client.PostAsJsonAsync("/api/jobs?mode=create", sourceReq);
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);

        // 產生複本並更換 TriggerName，送出 mode=create 應成功建立為啟用狀態，且來源維持已停用
        var dupReq = new ScheduleRequest
        {
            JobName = $"{sourceReq.JobName} - 複本",
            JobGroup = sourceReq.JobGroup,
            Description = sourceReq.Description,
            FileName = sourceReq.FileName,
            Arguments = sourceReq.Arguments,
            IsHidden = sourceReq.IsHidden,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = Guid.NewGuid().ToString(),
                    TriggerGroup = sourceReq.Triggers[0].TriggerGroup,
                    StartAt = sourceReq.Triggers[0].StartAt,
                    UiTabType = sourceReq.Triggers[0].UiTabType
                }
            }
        };
        var createDupResp = await _fixture.Client.PostAsJsonAsync("/api/jobs?mode=create", dupReq);
        createDupResp.EnsureSuccessStatusCode();

        var jobs = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var sourceJob = Assert.Single(jobs!, j => j.JobName == sourceReq.JobName);
        var dupJob = Assert.Single(jobs!, j => j.JobName == dupReq.JobName);

        Assert.Equal("已停用", sourceJob.State);
        Assert.Equal("就緒", dupJob.State);
        Assert.NotEqual(sourceJob.Triggers[0].TriggerName, dupJob.Triggers[0].TriggerName);
    }
}
