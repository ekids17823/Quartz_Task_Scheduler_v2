using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class GroupTreeTests
{
    [Fact]
    public async Task F4_BuildTree_HandlesNestedBackslashGroupsAndEmptyGroup_WithRecursiveCounts()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "J1", JobGroup = "A" },
            new() { JobName = "J2", JobGroup = "A\\B" },
            new() { JobName = "J3", JobGroup = "A\\B\\C" },
            new() { JobName = "J4", JobGroup = "A\\B\\C" },
            new() { JobName = "J5", JobGroup = "" }
        });

        var root = Assert.Single(vm.GroupTreeRoots);
        Assert.Equal("全部排程 (5)", root.DisplayText);
        Assert.Equal(2, root.Children.Count);

        var emptyNode = root.Children.First(c => c.FullPath == string.Empty);
        Assert.Equal("(未分類) (1)", emptyNode.DisplayText);

        var nodeA = root.Children.First(c => c.FullPath == "A");
        Assert.Equal("A (4)", nodeA.DisplayText);
        var nodeB = Assert.Single(nodeA.Children);
        Assert.Equal("B (3)", nodeB.DisplayText);
        Assert.Equal("A\\B", nodeB.FullPath);
        var nodeC = Assert.Single(nodeB.Children);
        Assert.Equal("C (2)", nodeC.DisplayText);
        Assert.Equal("A\\B\\C", nodeC.FullPath);
    }

    [Fact]
    public async Task F4_SelectGroupNode_CombinesWithSearchAndStatusFilter()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "JobA1", JobGroup = "A", State = "就緒", Description = "Daily" },
            new() { JobName = "JobAB1", JobGroup = "A\\B", State = "已停用", Description = "Daily" },
            new() { JobName = "JobAB2", JobGroup = "A\\B", State = "就緒", Description = "Nightly" },
            new() { JobName = "JobABC", JobGroup = "A\\B\\C", State = "就緒", Description = "Daily" },
            new() { JobName = "JobOther", JobGroup = "Other", State = "就緒", Description = "Daily" }
        });

        var nodeA = vm.GroupTreeRoots[0].Children.First(c => c.FullPath == "A");
        var nodeB = Assert.Single(nodeA.Children);

        // 點選 A\B（包含 A\B 與子群組 A\B\C）
        vm.SelectGroupNode(nodeB);
        Assert.Equal(3, vm.JobsView.Cast<JobItemViewModel>().Count());

        // 加上狀態篩選「就緒」
        vm.SelectedStatusFilter = "就緒";
        Assert.Equal(2, vm.JobsView.Cast<JobItemViewModel>().Count());

        // 加上搜尋「Daily」 -> 只剩 A\B\C 的 JobABC
        vm.SearchText = "Daily";
        vm.ApplyFilterImmediate();
        var matched = Assert.Single(vm.JobsView.Cast<JobItemViewModel>());
        Assert.Equal("JobABC", matched.JobName);
        Assert.Equal("顯示 1 / 共 5 筆", vm.FilterCountText);

        // 點選「(未分類)」只匹配空群組
        vm.SelectedStatusFilter = "全部";
        vm.SearchText = string.Empty;
        vm.ApplyFilterImmediate();
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "JobEmpty", JobGroup = "", State = "就緒" },
            new() { JobName = "JobA", JobGroup = "A", State = "就緒" }
        });
        var emptyNode = vm.GroupTreeRoots[0].Children.First(c => c.FullPath == string.Empty);
        vm.SelectGroupNode(emptyNode);
        Assert.Equal("JobEmpty", Assert.Single(vm.JobsView.Cast<JobItemViewModel>()).JobName);
    }

    [Fact]
    public async Task F4_RefreshSyncTree_PreservesExpandedStateAndSelection_FallsBackToAllWhenGroupDeleted()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "J1", JobGroup = "A\\B" },
            new() { JobName = "J2", JobGroup = "X\\Y" }
        });

        var nodeA = vm.GroupTreeRoots[0].Children.First(c => c.FullPath == "A");
        var nodeX = vm.GroupTreeRoots[0].Children.First(c => c.FullPath == "X");
        var nodeAB = Assert.Single(nodeA.Children);
        nodeA.IsExpanded = false; // 使用者手動收合 A
        nodeAB.IsSelected = true;
        vm.SelectGroupNode(nodeAB);

        // 模擬刷新：A\B 還在，X\Y 新增一個 Z
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "J1", JobGroup = "A\\B" },
            new() { JobName = "J2", JobGroup = "X\\Y" },
            new() { JobName = "J3", JobGroup = "X\\Z" }
        });

        // 保留既有節點實例、展開狀態與選取
        var refreshedA = vm.GroupTreeRoots[0].Children.First(c => c.FullPath == "A");
        Assert.Same(nodeA, refreshedA);
        Assert.False(refreshedA.IsExpanded);
        Assert.Equal("A\\B", vm.SelectedGroupPath);

        // 模擬刷新：A\B 被刪除，選取應退回「全部排程」(null)
        vm.ApplyJobsSnapshot(new List<JobInfo>
        {
            new() { JobName = "J2", JobGroup = "X\\Y" },
            new() { JobName = "J3", JobGroup = "X\\Z" }
        });

        Assert.Null(vm.SelectedGroupPath);
        Assert.True(vm.GroupTreeRoots[0].IsSelected);
        Assert.Equal("顯示 2 / 共 2 筆", vm.FilterCountText);
    }
}
