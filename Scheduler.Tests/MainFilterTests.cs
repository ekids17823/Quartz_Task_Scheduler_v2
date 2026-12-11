using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class MainFilterTests
{
    [Fact]
    public async Task F2_SearchFilter_MatchesNameGroupDescriptionFileNameAndArguments_CaseInsensitive()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(BuildSampleJobs());

        Assert.Equal(5, vm.JobsView.Cast<object>().Count());
        Assert.Equal("顯示 5 / 共 5 筆", vm.FilterCountText);

        // 名稱
        vm.SearchText = "alpha";
        vm.ApplyFilterImmediate();
        Assert.Equal("顯示 1 / 共 5 筆", vm.FilterCountText);
        Assert.Equal("AlphaReport", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);

        // 群組
        vm.SearchText = "finance";
        vm.ApplyFilterImmediate();
        Assert.Equal(2, vm.JobsView.Cast<JobItemViewModel>().Count());

        // 描述
        vm.SearchText = "NIGHTLY";
        vm.ApplyFilterImmediate();
        Assert.Equal("BetaSync", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);

        // 執行檔路徑
        vm.SearchText = "powershell";
        vm.ApplyFilterImmediate();
        Assert.Equal("GammaBackup", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);

        // 引數
        vm.SearchText = "--dry-run";
        vm.ApplyFilterImmediate();
        Assert.Equal("DeltaCleanup", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);
    }

    [Fact]
    public async Task F2_StatusFilter_CoversAllSixOptions_AndCombinesWithSearch()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(BuildSampleJobs());

        vm.SelectedStatusFilter = "就緒";
        Assert.Equal(2, vm.JobsView.Cast<JobItemViewModel>().Count());

        vm.SelectedStatusFilter = "執行中";
        Assert.Equal("BetaSync", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);

        vm.SelectedStatusFilter = "已停用";
        Assert.Equal("EpsilonDisabled", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);

        vm.SelectedStatusFilter = "上次失敗";
        var failed = vm.JobsView.Cast<JobItemViewModel>().Select(x => x.JobName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "BetaSync", "GammaBackup" }, failed);

        vm.SelectedStatusFilter = "上次錯過";
        var missed = vm.JobsView.Cast<JobItemViewModel>().Select(x => x.JobName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "AlphaReport", "DeltaCleanup" }, missed);

        // 組合：上次失敗 + 搜尋 Finance
        vm.SelectedStatusFilter = "上次失敗";
        vm.SearchText = "Finance";
        vm.ApplyFilterImmediate();
        Assert.Equal("GammaBackup", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);
        Assert.Equal("顯示 1 / 共 5 筆", vm.FilterCountText);
    }

    [Fact]
    public async Task F2_RefreshUpdateFromInfo_PreservesSelectionWhenStillVisible_ClearsWhenHidden()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        var snapshot1 = BuildSampleJobs();
        vm.ApplyJobsSnapshot(snapshot1);

        vm.SelectedStatusFilter = "就緒";
        var target = vm.Jobs.First(j => j.JobName == "AlphaReport");
        vm.SelectedJob = target;

        // 模擬第 1 次刷新：目標仍為「就緒」，其他欄位變動，選取必須保留且為同一個 ViewModel 實例
        snapshot1[0].Description = "Updated Desc";
        vm.ApplyJobsSnapshot(snapshot1);
        Assert.Same(target, vm.SelectedJob);
        Assert.Equal("Updated Desc", vm.SelectedJob!.Description);

        // 模擬第 2 次刷新：目標變成「已停用」（不符合「就緒」篩選），選取應清除
        snapshot1[0].State = "已停用";
        vm.ApplyJobsSnapshot(snapshot1);
        Assert.Null(vm.SelectedJob);
        Assert.Equal("顯示 1 / 共 5 筆", vm.FilterCountText);
    }

    [Theory]
    [InlineData("成功執行 (0)", LastResultKind.Success)]
    [InlineData("執行失敗 (1)", LastResultKind.Failed)]
    [InlineData("執行失敗", LastResultKind.Failed)]
    [InlineData("已終止", LastResultKind.Failed)]
    [InlineData("錯過排程", LastResultKind.Missed)]
    [InlineData("超過補跑時間窗略過", LastResultKind.Missed)]
    [InlineData("依並發規則略過", LastResultKind.Skipped)]
    [InlineData("依每週間隔規則略過", LastResultKind.Skipped)]
    [InlineData("已停用略過", LastResultKind.Skipped)]
    [InlineData("(從未執行)", LastResultKind.NeverRun)]
    [InlineData(null, LastResultKind.NeverRun)]
    public void B5_ClassifyLastRunResult_MatchesSpecAndStatusFilter(string? resultText, LastResultKind expected)
    {
        Assert.Equal(expected, JobItemViewModel.ClassifyLastRunResult(resultText));

        var vm = new JobItemViewModel();
        vm.UpdateFromInfo(new JobInfo
        {
            JobName = "TestJob",
            JobGroup = "Default",
            State = "就緒",
            LastRunResult = resultText
        });
        Assert.Equal(expected, vm.LastResultKind);
    }

    [Fact]
    public void B9_FormatNextFireTimeDisplay_FormatsAllRangesCorrectly()
    {
        var now = new DateTime(2026, 12, 13, 5, 0, 0);

        Assert.Equal("無", JobItemViewModel.FormatNextFireTimeDisplay(null, now));
        Assert.Equal("2026/12/13 05:00:45（即將執行）", JobItemViewModel.FormatNextFireTimeDisplay(now.AddSeconds(45), now));
        Assert.Equal("2026/12/13 04:59:50（即將執行）", JobItemViewModel.FormatNextFireTimeDisplay(now.AddSeconds(-10), now));
        Assert.Equal("2026/12/13 05:15:00（15 分鐘後）", JobItemViewModel.FormatNextFireTimeDisplay(now.AddMinutes(15), now));
        Assert.Equal("2026/12/13 08:00:00（3 小時後）", JobItemViewModel.FormatNextFireTimeDisplay(now.AddHours(3), now));
        Assert.Equal("2026/12/15 05:00:00（2 天後）", JobItemViewModel.FormatNextFireTimeDisplay(now.AddDays(2), now));
    }

    private static List<JobInfo> BuildSampleJobs()
    {
        return new List<JobInfo>
        {
            new()
            {
                JobName = "AlphaReport",
                JobGroup = "Finance\\Daily",
                State = "就緒",
                Description = "Monthly summary",
                FileName = "C:\\tools\\report.exe",
                Arguments = "/run",
                LastRunResult = "錯過排程"
            },
            new()
            {
                JobName = "BetaSync",
                JobGroup = "Ops",
                State = "執行中",
                Description = "Nightly sync task",
                FileName = "cmd.exe",
                Arguments = "/c sync",
                LastRunResult = "執行失敗 (1)"
            },
            new()
            {
                JobName = "GammaBackup",
                JobGroup = "Finance\\Archive",
                State = "就緒",
                Description = "Archive job",
                FileName = "C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe",
                Arguments = "-File backup.ps1",
                LastRunResult = "已終止"
            },
            new()
            {
                JobName = "DeltaCleanup",
                JobGroup = "Ops",
                State = "等待",
                Description = "Temp cleaner",
                FileName = "cleaner.exe",
                Arguments = "--dry-run",
                LastRunResult = "超過補跑時間窗略過"
            },
            new()
            {
                JobName = "EpsilonDisabled",
                JobGroup = "HR",
                State = "已停用",
                Description = "Disabled job",
                FileName = "app.exe",
                Arguments = "",
                LastRunResult = "成功執行 (0)"
            }
        };
    }
}
