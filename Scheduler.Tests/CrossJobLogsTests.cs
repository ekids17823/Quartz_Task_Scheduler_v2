using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class CrossJobLogsTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public CrossJobLogsTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Fact]
    public async Task A4_GetLogs_SupportsFiltersPaginationAndExcludesSystemJobs()
    {
        var logService = _services.GetRequiredService<IJobExecutionLogService>();
        string tag = Guid.NewGuid().ToString("N")[..8];
        DateTime nowUtc = DateTime.UtcNow;

        string rootGroup = $"營運_{tag}";
        string subGroup = $"營運_{tag}\\報表";
        string siblingGroup = $"營運_{tag}2";
        string jobMain = $"A4ReportMain_{tag}";
        string jobSub = $"A4SubReport_{tag}";
        string jobSibling = $"A4Other_{tag}";

        await logService.SaveAsync(SchedulerEventIds.ActionCompleted, $"c1-{tag}", jobMain, rootGroup, nowUtc.AddHours(-2), 120, true, 0, "ok", null, null);
        await logService.SaveAsync(SchedulerEventIds.ActionFailed, $"c2-{tag}", jobSub, subGroup, nowUtc.AddHours(-3), 450, false, 1, null, "boom", "fail");
        await logService.SaveAsync(SchedulerEventIds.ActionStopped, $"c3-{tag}", jobSub, subGroup, nowUtc.AddHours(-4), 200, false, null, null, null, "stopped");
        await logService.SaveAsync(SchedulerEventIds.ScheduleMissed, $"c4-{tag}", jobMain, rootGroup, nowUtc.AddHours(-5), 0, false, null, null, null, "missed");
        await logService.SaveAsync(SchedulerEventIds.ProcessCreated, $"c5-{tag}", jobMain, rootGroup, nowUtc.AddHours(-1), 0, true, null, null, null, null);
        await logService.SaveAsync(SchedulerEventIds.ActionFailed, $"c6-{tag}", jobSibling, siblingGroup, nowUtc.AddHours(-1), 99, false, 2, null, null, "sibling");
        await logService.SaveAsync(SchedulerEventIds.ActionCompleted, $"c7-{tag}", $"System_Test_{tag}", "System", nowUtc.AddHours(-1), 10, true, 0, null, null, null);
        await logService.SaveAsync(SchedulerEventIds.ActionFailed, $"c8-{tag}", jobMain, rootGroup, nowUtc.AddDays(-10), 300, false, 9, null, null, "old-fail");

        // 1. 預設查詢（最近 24 小時，onlyResults=true，不含系統群組，不含 129）
        var defaultLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/logs?name={Uri.EscapeDataString(tag)}");
        Assert.NotNull(defaultLogs);
        Assert.DoesNotContain(defaultLogs!, l => l.EventId == SchedulerEventIds.ProcessCreated);
        Assert.DoesNotContain(defaultLogs!, l => l.JobName.StartsWith("System_Test_", StringComparison.Ordinal));
        Assert.DoesNotContain(defaultLogs!, l => l.CorrelationId == $"c8-{tag}");
        Assert.Equal(5, defaultLogs!.Count);

        // 2. onlyResults=false 可查得 129，仍排除 System
        var allEventsLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/logs?name={Uri.EscapeDataString(tag)}&onlyResults=false");
        Assert.NotNull(allEventsLogs);
        Assert.Contains(allEventsLogs!, l => l.EventId == SchedulerEventIds.ProcessCreated);
        Assert.DoesNotContain(allEventsLogs!, l => string.Equals(l.JobGroup, "System", StringComparison.OrdinalIgnoreCase));

        // 3. group 比對含子群組但不含兄弟字首群組 (營運_tag vs 營運_tag2)
        var groupLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/logs?group={Uri.EscapeDataString(rootGroup)}");
        Assert.NotNull(groupLogs);
        Assert.Contains(groupLogs!, l => l.JobGroup == rootGroup);
        Assert.Contains(groupLogs!, l => l.JobGroup == subGroup);
        Assert.DoesNotContain(groupLogs!, l => l.JobGroup == siblingGroup);

        // 4. eventIds 逗號分隔 + 不分大小寫名稱過濾
        var filteredEvents = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/logs?group={Uri.EscapeDataString(rootGroup)}&name=subreport&eventIds=203,328");
        Assert.NotNull(filteredEvents);
        Assert.Equal(2, filteredEvents!.Count);
        Assert.All(filteredEvents!, l => Assert.Contains(l.EventId, new[] { 203, 328 }));

        // 5. limit 與 offset 分頁依 FireTimeUtc DESC, Id DESC 排序
        var page1 = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/logs?group={Uri.EscapeDataString(rootGroup)}&limit=2&offset=0");
        var page2 = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/logs?group={Uri.EscapeDataString(rootGroup)}&limit=2&offset=2");
        Assert.Equal(2, page1!.Count);
        Assert.Equal(2, page2!.Count);
        Assert.True(page1[0].FireTimeUtc >= page1[1].FireTimeUtc);
        Assert.True(page1[1].FireTimeUtc >= page2[0].FireTimeUtc);
        Assert.Empty(page1.Select(x => x.Id).Intersect(page2.Select(x => x.Id)));

        // 6. 跨 10 天查詢可取回 10 天前紀錄；超過 31 天回 400
        var thirtyDaysFrom = Uri.EscapeDataString(nowUtc.AddDays(-15).ToString("O"));
        var thirtyDaysTo = Uri.EscapeDataString(nowUtc.ToString("O"));
        var tenDayLogs = await _client.GetFromJsonAsync<List<JobLogEntry>>(
            $"/api/logs?fromUtc={thirtyDaysFrom}&toUtc={thirtyDaysTo}&group={Uri.EscapeDataString(rootGroup)}&name={Uri.EscapeDataString(tag)}");
        Assert.Contains(tenDayLogs!, l => l.CorrelationId == $"c8-{tag}");

        var over31From = Uri.EscapeDataString(nowUtc.AddDays(-32).ToString("O"));
        var over31Resp = await _client.GetAsync($"/api/logs?fromUtc={over31From}&toUtc={thirtyDaysTo}");
        Assert.Equal(HttpStatusCode.BadRequest, over31Resp.StatusCode);

        var badEventIdsResp = await _client.GetAsync("/api/logs?eventIds=203,abc");
        Assert.Equal(HttpStatusCode.BadRequest, badEventIdsResp.StatusCode);
    }

    [Fact]
    public async Task A4_ExecutionHistoryViewModel_FiltersOutputsPaginationAndDoubleClick_WorkCorrectly()
    {
        var requests = new List<string>();
        var page1 = Enumerable.Range(1, ExecutionHistoryViewModel.PageSize)
            .Select(i => new JobLogEntry
            {
                Id = 1000 - i,
                JobGroup = "營運\\報表",
                JobName = $"Job_{i}",
                FireTimeUtc = DateTime.UtcNow.AddMinutes(-i),
                RunTimeMs = 150,
                EventId = SchedulerEventIds.ActionFailed,
                ExitCode = 1,
                HasOutput = i == 1
            })
            .ToList();
        var page2 = new List<JobLogEntry>
        {
            new()
            {
                Id = 500,
                JobGroup = "營運",
                JobName = "Job_Last",
                FireTimeUtc = DateTime.UtcNow.AddHours(-5),
                RunTimeMs = 2000,
                EventId = SchedulerEventIds.ActionCompleted,
                ExitCode = 0,
                HasOutput = false
            }
        };

        var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.PathAndQuery;
            requests.Add(url);
            if (url.Contains("/output", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(new JobLogOutputDto { StdOut = "stdout-line", StdErr = "stderr-line" });
            }

            if (url.Contains($"offset={ExecutionHistoryViewModel.PageSize}", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk(page2);
            }

            return JsonOk(page1);
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        using var apiService = new SchedulerApiService(httpClient);

        (string Group, string Name, long Id)? openedTarget = null;
        var vm = new ExecutionHistoryViewModel(
            apiService,
            new[] { "財務", "營運\\報表", "營運" },
            (g, n, id) =>
            {
                openedTarget = (g, n, id);
                return Task.FromResult(true);
            });

        Assert.Equal(LogTimeRangeHelper.Last24Hours, vm.SelectedTimeRange);
        Assert.Equal(4, vm.GroupOptions.Count);

        vm.SelectedResultFilter = "失敗";
        vm.SelectedGroup = "營運";
        vm.NameKeyword = "Job_";

        await vm.SearchAsync();
        Assert.Equal(ExecutionHistoryViewModel.PageSize, vm.Logs.Count);
        Assert.True(vm.HasMorePages);
        Assert.Equal($"已載入 {ExecutionHistoryViewModel.PageSize} 筆（尚有下一頁）", vm.StatusText);

        // 確認未點選前未發出 output 請求
        Assert.DoesNotContain(requests, r => r.Contains("/output"));

        // 點選有輸出的第一筆才會載入輸出
        vm.SelectedLog = vm.Logs[0];
        await Task.Delay(80);
        Assert.Contains(requests, r => r.Contains("/logs/999/output"));
        Assert.Equal("stdout-line", vm.SelectedStdOut);
        Assert.Equal("stderr-line", vm.SelectedStdErr);

        // 雙擊開啟跳轉回呼
        await vm.OpenSelectedJobHistoryAsync();
        Assert.Equal(("營運\\報表", "Job_1", 999L), openedTarget);

        // 捲動載入下一頁
        await vm.LoadMoreAsync();
        Assert.Equal(ExecutionHistoryViewModel.PageSize + 1, vm.Logs.Count);
        Assert.False(vm.HasMorePages);
        Assert.Equal($"已載入 {ExecutionHistoryViewModel.PageSize + 1} 筆", vm.StatusText);
        Assert.Contains(requests, r => r.Contains($"offset={ExecutionHistoryViewModel.PageSize}"));

        // 自訂期間超過 31 天不可發送查詢
        int beforeCount = requests.Count;
        vm.SelectedTimeRange = LogTimeRangeHelper.CustomRange;
        vm.CustomFromDate = DateTime.Today.AddDays(-35);
        vm.CustomToDate = DateTime.Today;
        await vm.SearchAsync();
        Assert.Equal(beforeCount, requests.Count);
        Assert.Contains("31 天", vm.StatusText);
    }

    [Fact]
    public async Task B13_AddJobViewModel_FocusLatestExecutionResult_SelectsLatestResultAndLoadsOutput()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B13_AddJob_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            var logs = new List<JobLogEntry>
            {
                new() { Id = 105, JobGroup = "G", JobName = "N", EventId = SchedulerEventIds.WorkStarted, FireTimeUtc = DateTime.UtcNow.AddMinutes(-1) },
                new() { Id = 104, JobGroup = "G", JobName = "N", EventId = SchedulerEventIds.ActionFailed, FireTimeUtc = DateTime.UtcNow.AddMinutes(-2), HasOutput = true, ExitCode = 2 },
                new() { Id = 103, JobGroup = "G", JobName = "N", EventId = SchedulerEventIds.ActionCompleted, FireTimeUtc = DateTime.UtcNow.AddMinutes(-10), HasOutput = true, ExitCode = 0 }
            };

            var handler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.PathAndQuery.Contains("/logs/104/output"))
                {
                    return JsonOk(new JobLogOutputDto { StdOut = "latest-stdout", StdErr = "latest-stderr" });
                }

                return JsonOk(logs);
            });

            using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
            using var apiService = new SchedulerApiService(httpClient);

            var job = new JobItemViewModel
            {
                JobGroup = "G",
                JobName = "N",
                LastRunResult = "執行失敗 (2)"
            };

            var vm = new AddJobViewModel(job, apiService, store);
            int scrollTopCount = 0;
            vm.RequestScrollHistoryOutputToTop += () => scrollTopCount++;

            vm.FocusLatestExecutionResult();
            await Task.Delay(80);

            Assert.Equal(4, vm.SelectedTabIndex);
            Assert.NotNull(vm.SelectedLog);
            Assert.Equal(104, vm.SelectedLog!.Original.Id);
            Assert.Equal(SchedulerEventIds.ActionFailed, vm.SelectedLog.Original.EventId);
            Assert.Equal("latest-stdout", vm.SelectedStdOut);
            Assert.True(scrollTopCount >= 1);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B13_MainViewModel_CanViewLastOutput_ReflectsSelectionAndLastResultKind()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B13_MainVm_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            var neverRunJob = new JobItemViewModel { JobGroup = "G", JobName = "J1", LastRunResult = "(從未執行)" };
            var successJob = new JobItemViewModel { JobGroup = "G", JobName = "J2", LastRunResult = "成功執行 (0)" };
            var vm = new MainViewModel(new SchedulerApiService(new HttpClient { BaseAddress = new Uri("http://127.0.0.1:59999/") }));

            try
            {
                Assert.False(vm.ViewLastOutputCommand.CanExecute(null));

                vm.SelectedJob = neverRunJob;
                Assert.False(vm.ViewLastOutputCommand.CanExecute(null));

                vm.SelectedJob = successJob;
                Assert.True(vm.ViewLastOutputCommand.CanExecute(null));

                vm.SetSelectedJobs(new[] { neverRunJob, successJob });
                Assert.False(vm.ViewLastOutputCommand.CanExecute(null));
            }
            finally
            {
                await vm.DisposeAsync();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static HttpResponseMessage JsonOk<T>(T value)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
