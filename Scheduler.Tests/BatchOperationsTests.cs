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
        Assert.Equal(4, result.Details.Count);
        Assert.Equal("G1.DisabledOk：成功", result.Details[0]);
        Assert.Equal("G1.AlreadyReady：略過", result.Details[1]);
        Assert.StartsWith("G1.FailJob：失敗", result.Details[2]);
        Assert.Equal("G1.DisabledOk2：成功", result.Details[3]);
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

    [Fact]
    public async Task B10_JsonImportSnapshot_ContainsOnlySuccessfullyImportedJobs()
    {
        var result = new JobImportResult
        {
            ImportedCount = 1,
            SkippedCount = 1,
            Details =
            {
                new JobImportDetail { JobKey = "G/Existing", Action = "略過" },
                new JobImportDetail { JobKey = "G/New", Action = "新增" }
            }
        };
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = System.Net.Http.Json.JsonContent.Create(_.RequestUri!.Query.Contains("dryRun=true") ? result :
                new JobImportResult { ImportedCount = 1, Details = { result.Details[1] } })
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        var package = new JobExportPackage
        {
            Jobs =
            {
                new JobExportItem { JobGroup = "G", JobName = "Existing", FileName = "cmd.exe" },
                new JobExportItem { JobGroup = "G", JobName = "New", FileName = "cmd.exe" }
            }
        };
        var vm = new JsonImportViewModel(package, new SchedulerApiService(http));

        await vm.RefreshPreviewAsync();
        await vm.ExecuteImportCommand.ExecuteAsync(null);

        Assert.Equal("New", Assert.Single(vm.ImportedItemsSnapshot).JobName);
    }

    [Fact]
    public async Task A3_JsonImportViewModel_DefaultsSkipExisting_UpdatesPreviewAndRespectsSelection()
    {
        var recordedUrls = new List<string>();
        string? lastBody = null;

        var handler = new StubHandler(req =>
        {
            recordedUrls.Add(req.RequestUri!.PathAndQuery);
            lastBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

            bool isDryRun = req.RequestUri.PathAndQuery.Contains("dryRun=true");
            var mode = req.RequestUri.PathAndQuery.Contains("overwrite") ? "覆蓋"
                : req.RequestUri.PathAndQuery.Contains("createOnly") ? "驗證失敗" : "略過";

            var result = new JobImportResult
            {
                DryRun = isDryRun,
                Details =
                {
                    new JobImportDetail { JobKey = "G/Existing", Action = mode, Message = mode == "驗證失敗" ? "排程已存在。" : "ok" },
                    new JobImportDetail { JobKey = "G/Invalid", Action = "驗證失敗", Message = "執行檔路徑為必填欄位。" }
                }
            };
            var json = System.Text.Json.JsonSerializer.Serialize(result);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        var api = new SchedulerApiService(http);

        var package = new JobExportPackage
        {
            Jobs =
            {
                new JobExportItem { JobGroup = "G", JobName = "Existing", FileName = "cmd.exe" },
                new JobExportItem { JobGroup = "G", JobName = "Invalid", FileName = "" }
            }
        };

        var vm = new JsonImportViewModel(package, api);
        Assert.Equal("略過已存在", vm.SelectedConflictMode);
        Assert.Equal("skipExisting", vm.ToApiMode());

        await vm.RefreshPreviewAsync();
        Assert.Contains("mode=skipExisting&dryRun=true", recordedUrls[0]);
        Assert.Equal("略過", vm.Items[0].PreviewStatus);
        Assert.StartsWith("錯誤：", vm.Items[1].PreviewStatus);
        Assert.False(vm.Items[1].CanSelect);
        Assert.False(vm.Items[1].IsSelected);

        // 切換同名處理為覆蓋並手動觸發預覽
        vm.SetConflictModeWithoutAutoRefresh(JsonImportViewModel.ModeOverwrite);
        await vm.RefreshPreviewAsync();
        Assert.Contains("mode=overwrite&dryRun=true", recordedUrls[1]);
        Assert.Equal("覆蓋", vm.Items[0].PreviewStatus);

        // 執行正式匯入（dryRun=false）只送出有勾選的項目
        await vm.ExecuteImportCommand.ExecuteAsync(null);
        Assert.Contains("mode=overwrite&dryRun=false", recordedUrls[2]);
        Assert.NotNull(lastBody);
        Assert.Contains("Existing", lastBody);
        Assert.DoesNotContain("Invalid", lastBody);
    }

    [Fact]
    public async Task B10_RevealJob_ClearsHidingFiltersSelectsGroupAndScrollsToTarget()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "OtherGroup", JobName = "OtherJob", State = "就緒" }
        });

        // 先套用會隱藏新排程的篩選條件
        vm.SelectGroupNode(vm.GroupTreeRoots[0].Children.First(n => n.FullPath == "OtherGroup"));
        vm.SearchText = "SomeKeywordThatDoesNotMatch";
        vm.ApplyFilterImmediate();
        vm.SelectedStatusFilter = "已停用";

        JobItemViewModel? revealed = null;
        vm.RevealJobRequested += item => revealed = item;

        // 模擬新增/複製/改名/單筆匯入後發出自動選取請求
        vm.RequestRevealJob("Target\\Sub", "BrandNewJob");
        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "OtherGroup", JobName = "OtherJob", State = "就緒" },
            new JobInfo { JobGroup = "Target\\Sub", JobName = "BrandNewJob", State = "就緒" }
        });

        Assert.NotNull(revealed);
        Assert.Equal("BrandNewJob", revealed!.JobName);
        Assert.Same(revealed, vm.SelectedJob);
        Assert.Equal("Target\\Sub", vm.SelectedGroupPath);
        Assert.Equal("全部", vm.SelectedStatusFilter);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.Contains(revealed, vm.JobsView.Cast<JobItemViewModel>());
    }

    [Fact]
    public async Task B12_GroupTreeContextMenu_ResolvesSubgroupJobsAndHidesRenameOnAll()
    {
        await using var vm = new MainViewModel(new SchedulerApiService());
        vm.ApplyJobsSnapshot(new[]
        {
            new JobInfo { JobGroup = "Corp\\Finance", JobName = "F1", State = "就緒" },
            new JobInfo { JobGroup = "Corp\\Finance\\Monthly", JobName = "F2", State = "已停用" },
            new JobInfo { JobGroup = "Other", JobName = "O1", State = "就緒" }
        });

        var allNode = vm.GroupTreeRoots[0];
        Assert.False(allNode.CanRenameGroup);

        var corpNode = allNode.Children.First(c => c.FullPath == "Corp");
        Assert.True(corpNode.CanRenameGroup);

        var financeNode = corpNode.Children.First(c => c.FullPath == "Corp\\Finance");
        Assert.True(financeNode.CanRenameGroup);

        var financeSubtree = MainViewModel.FilterJobsInGroupSubtree(vm.Jobs, financeNode.FullPath);
        Assert.Equal(2, financeSubtree.Count);
        Assert.Contains(financeSubtree, j => j.JobName == "F1");
        Assert.Contains(financeSubtree, j => j.JobName == "F2");

        var allSubtree = MainViewModel.FilterJobsInGroupSubtree(vm.Jobs, allNode.FullPath);
        Assert.Equal(3, allSubtree.Count);
    }
}

[Collection("ApiIntegration")]
public sealed class JsonImportApiTests
{
    private readonly HttpClient _client;

    public JsonImportApiTests(JobsApiIntegrationFixture fixture) => _client = fixture.Client;

    [Fact]
    public async Task A3_ImportApi_ThreeModesAndDryRun_WorkCorrectly()
    {
        string uid = Guid.NewGuid().ToString("N")[..8];
        string group = $"A3Api_{uid}";
        string existingName = "ExistJob";
        string newName = "NewJob";

        // 先建立既有排程
        var initReq = new ScheduleRequest
        {
            JobGroup = group,
            JobName = existingName,
            FileName = "cmd.exe",
            Arguments = "/c echo original",
            IsHidden = true
        };
        (await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(_client, "/api/jobs", initReq)).EnsureSuccessStatusCode();

        var pkg = new JobExportPackage
        {
            Jobs =
            {
                new JobExportItem { JobGroup = group, JobName = existingName, FileName = "cmd.exe", Arguments = "/c echo updated", IsHidden = true },
                new JobExportItem { JobGroup = group, JobName = newName, FileName = "cmd.exe", Arguments = "/c echo brandnew", IsHidden = true }
            }
        };

        // 1. skipExisting + dryRun=true 不寫入資料庫
        var dryResp = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(_client, "/api/jobs/import?mode=skipExisting&dryRun=true", pkg);
        dryResp.EnsureSuccessStatusCode();
        var dryRes = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<JobImportResult>(dryResp.Content);
        Assert.Equal(1, dryRes!.SkippedCount);
        Assert.Equal(1, dryRes.ImportedCount);

        var jobsAfterDry = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<List<JobInfo>>(_client, "/api/jobs");
        Assert.DoesNotContain(jobsAfterDry!, j => j.JobGroup == group && j.JobName == newName);

        // 2. createOnly -> Existing 失敗，New 成功
        var createResp = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(_client, "/api/jobs/import?mode=createOnly&dryRun=false", pkg);
        createResp.EnsureSuccessStatusCode();
        var createRes = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<JobImportResult>(createResp.Content);
        Assert.Equal(1, createRes!.FailedCount);
        Assert.Equal(1, createRes.ImportedCount);

        // 3. overwrite -> Existing 被覆蓋
        var overResp = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(_client, "/api/jobs/import?mode=overwrite&dryRun=false", pkg);
        overResp.EnsureSuccessStatusCode();
        var overRes = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<JobImportResult>(overResp.Content);
        Assert.Equal(2, overRes!.ImportedCount);
        var jobsAfterOver = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<List<JobInfo>>(_client, "/api/jobs");
        var updatedExist = Assert.Single(jobsAfterOver!, j => j.JobGroup == group && j.JobName == existingName);
        Assert.Equal("/c echo updated", updatedExist.Arguments);
    }
}
