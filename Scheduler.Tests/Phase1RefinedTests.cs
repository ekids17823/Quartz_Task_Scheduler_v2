using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Controls;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("StaUi")]
public class Phase1RefinedTests
{
    private sealed class SequenceHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request);
    }

    private static void RunOnSta(Action action) => UiWindowConstructionTests.RunOnSta(action);

    private static Task RunOnStaAsync(Func<Task> action) => UiWindowConstructionTests.RunOnStaAsync(action);

    [Fact]
    public async Task P1_01_AddJobWindow_ClosingInterception_AllPathsAndChoices_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var dir = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
            try
            {
                // 1. 無未儲存變更：直接關閉不詢問
                int cleanPrompts = 0;
                var cleanWin = new AddJobWindow(new AddJobViewModel(null, null, store), store)
                {
                    SaveChangesPromptHandler = _ => { cleanPrompts++; return MessageBoxResult.Cancel; }
                };
                cleanWin.Show();
                cleanWin.Close();
                Assert.Equal(0, cleanPrompts);
                Assert.False(cleanWin.IsVisible);

                // 2. 有未儲存變更 + 返回編輯 (Cancel)：維持開啟且不重複彈窗
                int dirtyPrompts = 0;
                var cancelVm = new AddJobViewModel(null, null, store) { JobName = "Dirty1", FileName = "cmd.exe" };
                var cancelWin = new AddJobWindow(cancelVm, store)
                {
                    SaveChangesPromptHandler = _ => { dirtyPrompts++; return MessageBoxResult.Cancel; }
                };
                cancelWin.Show();
                ((Button)cancelWin.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, dirtyPrompts);
                Assert.True(cancelWin.IsVisible);

                // 選擇捨棄變更 (No) 後關閉
                cancelWin.SaveChangesPromptHandler = _ => { dirtyPrompts++; return MessageBoxResult.No; };
                cancelWin.Close();
                Assert.Equal(2, dirtyPrompts);
                Assert.False(cancelWin.IsVisible);

                // 3. 選擇儲存變更 (Yes) 但儲存失敗：留在編輯視窗
                using var failingApi = new SchedulerApiService(new HttpClient(new SequenceHandler(_ =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("Save failed") })))
                { BaseAddress = new Uri("http://127.0.0.1:5296/") });
                var failVm = new AddJobViewModel(null, failingApi, store)
                {
                    JobName = "FailSave",
                    FileName = "cmd.exe",
                    ShowMessageHandler = _ => { }
                };
                var failWin = new AddJobWindow(failVm, store)
                {
                    SaveChangesPromptHandler = _ => MessageBoxResult.Yes
                };
                failWin.Show();
                failWin.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(failWin.IsVisible);
                failWin.SaveChangesPromptHandler = _ => MessageBoxResult.No;
                failWin.Close();

                // 4. 選擇儲存變更 (Yes) 且儲存成功：非同步儲存後關閉
                using var okApi = new SchedulerApiService(new HttpClient(new SequenceHandler(_ =>
                    Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") })))
                { BaseAddress = new Uri("http://127.0.0.1:5296/") });
                var okVm = new AddJobViewModel(null, okApi, store)
                {
                    JobName = "OkSave",
                    FileName = "cmd.exe",
                    ShowMessageHandler = _ => { }
                };
                var closedTcs = new TaskCompletionSource<bool>();
                var okWin = new AddJobWindow(okVm, store)
                {
                    SaveChangesPromptHandler = _ => MessageBoxResult.Yes
                };
                okWin.Closed += (_, _) => closedTcs.TrySetResult(true);
                okWin.Show();
                okWin.Close();
                var finished = await Task.WhenAny(closedTcs.Task, Task.Delay(3000));
                Assert.Same(closedTcs.Task, finished);
                Assert.False(okWin.IsVisible);
            }
            finally
            {
                dir.Delete(true);
            }
        });
    }

    [Fact]
    public async Task P1_02_RenameAndSave_UpdatesContentFirstThenRenames_AndHandlesRenameFailure()
    {
        var calls = new List<(string Path, string? Body)>();
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
        try
        {
            using var api = new SchedulerApiService(new HttpClient(new SequenceHandler(async req =>
            {
                string body = req.Content != null ? await req.Content.ReadAsStringAsync() : string.Empty;
                string path = req.RequestUri!.AbsolutePath;
                calls.Add((path, body));
                if (path == "/api/jobs" && req.Method == HttpMethod.Get)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(Array.Empty<JobInfo>())
                    };
                }
                if (path == "/api/jobs" && req.Method == HttpMethod.Post)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                }
                if (path.EndsWith("/rename", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("目標名稱已存在") };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            })) { BaseAddress = new Uri("http://127.0.0.1:5296/") });

            var existing = new JobItemViewModel();
            existing.UpdateFromInfo(new JobInfo { JobGroup = "Ops", JobName = "OldName", FileName = "cmd.exe" });
            string? shownMsg = null;
            var vm = new AddJobViewModel(existing, api, store)
            {
                JobName = "NewName",
                Description = "UpdatedDesc",
                ShowMessageHandler = msg => shownMsg = msg
            };

            bool ok = await vm.TrySaveAsync(null);
            Assert.False(ok);
            Assert.NotNull(shownMsg);
            Assert.Contains("內容已更新，但名稱變更失敗", shownMsg);

            // 驗證先送原名稱更新內容，再呼叫改名
            int postIdx = calls.FindIndex(c => c.Path == "/api/jobs" && !string.IsNullOrEmpty(c.Body));
            int renameIdx = calls.FindIndex(c => c.Path == "/api/jobs/Ops/OldName/rename");
            Assert.True(postIdx >= 0 && renameIdx > postIdx);
            using var doc = JsonDocument.Parse(calls[postIdx].Body!);
            Assert.Equal("OldName", doc.RootElement.GetProperty("jobName").GetString());
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task P1_03_LogViews_PreservePreviousDataAndShowErrorBannerOnFailure_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var dir = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
            bool shouldFail = false;
            bool outputShouldFail = false;
            var logs = new List<JobLogEntry>
            {
                new() { Id = 10, JobGroup = "G", JobName = "N", EventId = 201, FireTimeUtc = DateTime.UtcNow, HasOutput = true }
            };
            var audits = new List<AuditLogEntry>
            {
                new() { Id = 20, EventId = 106, JobGroup = "G", JobName = "N", EventTimeUtc = DateTime.UtcNow, Description = "建立測試" }
            };

            try
            {
                using var api = new SchedulerApiService(new HttpClient(new SequenceHandler(req =>
                {
                    var path = req.RequestUri!.AbsolutePath;
                    if (path.EndsWith("/output"))
                    {
                        return Task.FromResult(outputShouldFail
                            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                            : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new JobLogOutputDto { StdOut = "OUT" }) });
                    }
                    if (shouldFail)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                    }
                    if (path.EndsWith("/auditlogs"))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(audits) });
                    }
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(logs) });
                })) { BaseAddress = new Uri("http://127.0.0.1:5296/") });

                // 單排程執行紀錄視窗
                var logWin = new LogViewerWindow("G", "N", api, store);
                logWin.Show();
                await logWin.LoadLogsForTestAsync();
                Assert.Single(((DataGrid)logWin.FindName("LogsGrid")).Items);
                Assert.Equal(Visibility.Collapsed, ((UIElement)logWin.FindName("ErrorBanner")).Visibility);

                shouldFail = true;
                outputShouldFail = true;
                await logWin.LoadLogsForTestAsync();
                Assert.Single(((DataGrid)logWin.FindName("LogsGrid")).Items);
                Assert.Equal(Visibility.Visible, ((UIElement)logWin.FindName("ErrorBanner")).Visibility);

                ((DataGrid)logWin.FindName("LogsGrid")).SelectedIndex = 0;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var details = (LogDetail)logWin.FindName("DetailsView");
                Assert.Contains("無法取得標準輸出", details.OutputErrorMessage);
                logWin.Close();

                // 管理記錄視窗
                shouldFail = false;
                var sysWin = new SystemLogViewerWindow(api, store);
                sysWin.Show();
                await sysWin.LoadAuditLogsForTestAsync();
                Assert.Single(((DataGrid)sysWin.FindName("LogsGrid")).Items);

                shouldFail = true;
                await sysWin.LoadAuditLogsForTestAsync();
                Assert.Single(((DataGrid)sysWin.FindName("LogsGrid")).Items);
                Assert.Equal(Visibility.Visible, ((UIElement)sysWin.FindName("ErrorBanner")).Visibility);
                sysWin.Close();
            }
            finally
            {
                dir.Delete(true);
            }
        });
    }

    [Fact]
    public void P1_11_LogColumnsUnified_HistoryTabKeepsSaveButtonsWhenDirty_AndLogDetailFixesDescription_OnSta()
    {
        RunOnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
            try
            {
                var logWin = new LogViewerWindow("G", "N", null, store);
                var grid = (DataGrid)logWin.FindName("LogsGrid");
                Assert.Equal(7, grid.Columns.Count);
                Assert.Contains(grid.Columns, c => Equals(c.Header, "操作代碼"));
                logWin.Close();

                var detail = new LogDetail();
                Assert.NotNull(detail.FindName("DescriptionText"));
                Assert.IsType<TextBox>(detail.FindName("NativeErrorBox"));
                Assert.True(((TextBox)detail.FindName("NativeErrorBox")).IsReadOnly);

                var job = new JobItemViewModel();
                job.UpdateFromInfo(new JobInfo { JobGroup = "G", JobName = "N", FileName = "cmd.exe" });
                var vm = new AddJobViewModel(job, null, store) { SelectedTabIndex = 4 };
                Assert.False(vm.ShowSaveCancelButtons);
                Assert.True(vm.ShowHistoryCloseOnlyButton);

                vm.Description = "Modified while on history tab";
                Assert.True(vm.HasUnsavedChanges);
                Assert.True(vm.ShowSaveCancelButtons);
                Assert.False(vm.ShowHistoryCloseOnlyButton);
            }
            finally
            {
                dir.Delete(true);
            }
        });
    }
}
