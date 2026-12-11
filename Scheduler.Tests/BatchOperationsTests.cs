using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Controls;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class BatchOperationsTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public List<string> RequestedPaths { get; } = new();

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedPaths.Add(request.RequestUri?.PathAndQuery ?? string.Empty);
            return Task.FromResult(_handler(request));
        }
    }

    [Fact]
    public async Task A2_BatchOperations_SkipsInapplicable_IsolatesFailure_AndReportsCounts()
    {
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery.Contains("FailJob"))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("模擬 API 錯誤")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        var api = new SchedulerApiService(http);
        await using var vm = new MainViewModel(api);

        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "G1", JobName = "DisabledOk", State = "已停用" },
            new JobInfo { JobGroup = "G1", JobName = "AlreadyReady", State = "就緒" },
            new JobInfo { JobGroup = "G1", JobName = "FailJob", State = "已停用" },
            new JobInfo { JobGroup = "G1", JobName = "DisabledOk2", State = "已停用" }
        });

        var progressHistory = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.BatchProgressText) && !string.IsNullOrEmpty(vm.BatchProgressText))
            {
                progressHistory.Add(vm.BatchProgressText);
            }
        };

        // 批次啟用：只對已停用者執行，就緒者略過；單筆失敗不影響後續
        var result = await vm.RunBatchAsync(
            vm.Jobs.ToList(),
            j => j.IsDisabledState,
            j => api.ResumeJobAsync(j.JobGroup, j.JobName));

        Assert.Equal(2, result.Succeeded);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.Failed);
        Assert.Single(result.FailureDetails);
        Assert.Contains("G1.FailJob", result.FailureDetails[0]);
        Assert.Equal(new[] { "處理中 1/4", "處理中 2/4", "處理中 3/4", "處理中 4/4" }, progressHistory);
        Assert.Equal(string.Empty, vm.BatchProgressText);
        Assert.False(vm.IsBatchRunning);

        // 不應對就緒者送出 resume
        Assert.DoesNotContain(handler.RequestedPaths, p => p.Contains("AlreadyReady"));

        // 確認刪除確認對話框含筆數與前 10 個名稱
        var manyJobs = Enumerable.Range(1, 12)
            .Select(i => { var x = new JobItemViewModel(); x.UpdateFromInfo(new JobInfo { JobGroup = "G", JobName = $"J{i:D2}" }); return x; })
            .ToList();
        var confirmText = MainViewModel.BuildBatchDeleteConfirmMessage(manyJobs);
        Assert.Contains("確定要刪除 12 個排程嗎？", confirmText);
        Assert.Contains("G.J01", confirmText);
        Assert.Contains("G.J10", confirmText);
        Assert.DoesNotContain("G.J11", confirmText);
    }

    [Fact]
    public async Task A2_MultiSelect_DisablesSingleOnlyCommands_AndPreservesSelectionOnRefresh()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "G1", JobName = "Job1", State = "就緒" },
            new JobInfo { JobGroup = "G1", JobName = "Job2", State = "已停用" },
            new JobInfo { JobGroup = "G1", JobName = "Job3", State = "就緒" }
        });

        // 單選：單選命令與批次命令皆可用
        vm.SelectedJob = vm.Jobs[0];
        vm.SetSelectedJobs(new[] { vm.Jobs[0] });
        Assert.True(vm.EditJobCommand.CanExecute(null));
        Assert.True(vm.DuplicateJobCommand.CanExecute(null));
        Assert.True(vm.ViewLogsCommand.CanExecute(null));
        Assert.True(vm.RunJobCommand.CanExecute(null));
        Assert.True(vm.DeleteJobCommand.CanExecute(null));
        Assert.True(vm.ExportSelectedJobCommand.CanExecute(null));

        // 多選：單選限定停用；批次可用
        vm.SetSelectedJobs(new[] { vm.Jobs[0], vm.Jobs[1] });
        Assert.False(vm.EditJobCommand.CanExecute(null));
        Assert.False(vm.DuplicateJobCommand.CanExecute(null));
        Assert.False(vm.ViewLogsCommand.CanExecute(null));
        Assert.True(vm.RunJobCommand.CanExecute(null));
        Assert.True(vm.DisableJobCommand.CanExecute(null));
        Assert.True(vm.EnableJobCommand.CanExecute(null));
        Assert.True(vm.DeleteJobCommand.CanExecute(null));
        Assert.True(vm.ExportSelectedJobCommand.CanExecute(null));

        // 自動刷新後保留多筆選取（含資料更新），若某筆被移除則只保留仍在者
        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "G1", JobName = "Job1", State = "就緒", Description = "new" },
            new JobInfo { JobGroup = "G1", JobName = "Job2", State = "已停用" },
            new JobInfo { JobGroup = "G1", JobName = "Job3", State = "就緒" }
        });
        Assert.Equal(2, vm.SelectedJobs.Count);
        Assert.Contains(vm.SelectedJobs, j => j.JobName == "Job1");
        Assert.Contains(vm.SelectedJobs, j => j.JobName == "Job2");
    }
}
