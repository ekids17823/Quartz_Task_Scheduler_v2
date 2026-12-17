using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("StaUi")]
public class Phase2RefinedTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    [Fact]
    public void P2_CoreB_RegisterScript_HasIndependentTimeTriggerAndInfiniteRepetition()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var scriptPath = Path.Combine(dir!.FullName, "scripts", "register-startup-task.ps1");
        var content = File.ReadAllText(scriptPath);

        Assert.Contains("New-ScheduledTaskTrigger -AtLogOn -User $UserId", content);
        Assert.Contains("-Trigger @($triggerLogon, $triggerKeepAlive)", content);
        Assert.Contains("New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)", content);
        Assert.Contains("StopAtDurationEnd = $false", content);
        Assert.Contains("-StartWhenAvailable", content);
        Assert.Contains("-MultipleInstances IgnoreNew", content);
        Assert.Contains("Get-ScheduledTaskInfo", content);
        Assert.Contains("NextRunTime", content);
    }

    [Fact]
    public void P2_CoreB_ManualStopFlag_IsSessionBoundAndAutoCleansOnNewSession()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string session1 = "sid=1;user=HOST\\User;logon=1000";
            string session2 = "sid=2;user=HOST\\User;logon=2000";

            Assert.False(ManualStopFlagHelper.ShouldSkipStartupAndCleanStaleFlag(dir.FullName, () => session1));

            ManualStopFlagHelper.WriteFlag(dir.FullName, () => session1);
            Assert.True(File.Exists(ManualStopFlagHelper.GetFlagPath(dir.FullName)));

            // 同登入工作階段：略過排程器巡檢拉起
            Assert.True(ManualStopFlagHelper.ShouldSkipStartupAndCleanStaleFlag(dir.FullName, () => session1));
            Assert.True(File.Exists(ManualStopFlagHelper.GetFlagPath(dir.FullName)));

            // 切換至新工作階段（重新登入或重開機）：自動刪旗標並恢復啟動
            Assert.False(ManualStopFlagHelper.ShouldSkipStartupAndCleanStaleFlag(dir.FullName, () => session2));
            Assert.False(File.Exists(ManualStopFlagHelper.GetFlagPath(dir.FullName)));

            // UI 手動啟動顯式清除旗標
            ManualStopFlagHelper.WriteFlag(dir.FullName, () => session1);
            ManualStopFlagHelper.ClearFlag(dir.FullName);
            Assert.False(File.Exists(ManualStopFlagHelper.GetFlagPath(dir.FullName)));

            // 損毀旗標自動清理
            File.WriteAllText(ManualStopFlagHelper.GetFlagPath(dir.FullName), "{bad-json");
            Assert.False(ManualStopFlagHelper.ShouldSkipStartupAndCleanStaleFlag(dir.FullName, () => session1));
            Assert.False(File.Exists(ManualStopFlagHelper.GetFlagPath(dir.FullName)));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void P2_05_LocalApiUrlHelper_IsLoopbackAddress_StrictlySeparatesLoopbackFromRemote()
    {
        Assert.True(LocalApiUrlHelper.IsLoopbackAddress("http://127.0.0.1:5296/"));
        Assert.True(LocalApiUrlHelper.IsLoopbackAddress("http://localhost:5296/"));
        Assert.True(LocalApiUrlHelper.IsLoopbackAddress("http://[::1]:5296/"));
        Assert.False(LocalApiUrlHelper.IsLoopbackAddress($"http://{Environment.MachineName}:5296/"));
        Assert.False(LocalApiUrlHelper.IsLoopbackAddress("http://192.168.1.100:5296/"));
    }

    [Fact]
    public async Task P2_05_NonDefaultLoopback_PrefillsPath_RequiresConfirm_AndShowsStartButtonWhenDisconnected()
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
        var fakeExe = Path.Combine(dir.FullName, "Scheduler.Api.exe");
        File.WriteAllText(fakeExe, "stub");

        try
        {
            const string nonDefaultUrl = "http://127.0.0.1:5599/";
            store.Update(d => d.Connections.Add(new SavedConnection(nonDefaultUrl, "第二實例", "藍", DateTime.UtcNow)));

            bool healthy = true;
            var handler = new StubHandler(req =>
            {
                var path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("/api/health"))
                {
                    return healthy
                        ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new ApiHealthInfo { Status = "Healthy", ProcessId = 1 }) }
                        : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }
                if (path.EndsWith("/api/admin/status"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new SystemStatusDto { ExecutablePath = fakeExe })
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            });

            using var http = new HttpClient(handler) { BaseAddress = new Uri(nonDefaultUrl) };
            using var api = new SchedulerApiService(http) { IsDefaultConnection = false };
            await using var vm = new MainViewModel(api, store)
            {
                ApiLaunchTimeout = TimeSpan.FromMilliseconds(200)
            };

            // 透過狀態查詢預填路徑
            await vm.LoadJobsCommand.ExecuteAsync(null);
            await Task.Delay(120);

            var saved = store.Load().Connections.Single(c => c.Url == nonDefaultUrl);
            Assert.Equal(fakeExe, saved.LocalApiExePath);
            Assert.False(saved.IsExePathConfirmed);

            // 離線後非預設本機連線也可顯示「啟動 API」
            healthy = false;
            vm.ConnectionVisualState = "Disconnected";
            Assert.True(vm.CanShowStartApiButton);

            // 未確認時若使用者取消確認，不執行啟動
            int launchCalls = 0;
            vm.LaunchApiHandler = _ => { launchCalls++; return true; };
            vm.ConfirmExePathHandler = _ => false;
            await vm.StartLocalApiCommand.ExecuteAsync(null);
            Assert.Equal(0, launchCalls);
            Assert.False(store.Load().Connections.Single(c => c.Url == nonDefaultUrl).IsExePathConfirmed);

            // 確認後保存 IsExePathConfirmed = true 並啟動
            vm.ConfirmExePathHandler = p => p == fakeExe;
            await vm.StartLocalApiCommand.ExecuteAsync(null);
            Assert.Equal(1, launchCalls);
            Assert.True(store.Load().Connections.Single(c => c.Url == nonDefaultUrl).IsExePathConfirmed);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void P2_05_ConnectionDialog_ShowsLocalLaunchPanelOnlyForLoopback_OnSta()
    {
        UiWindowConstructionTests.RunOnSta(() =>
        {
            var dir = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
            var registry = new ConnectionWindows(store);
            var fakeExe = Path.Combine(dir.FullName, "Scheduler.Api.exe");
            File.WriteAllText(fakeExe, "stub");

            store.Update(d =>
            {
                d.Connections.Add(new SavedConnection("http://127.0.0.1:5296/", "本機", "藍", DateTime.UtcNow, fakeExe, true, false));
                d.Connections.Add(new SavedConnection("http://192.168.1.99:5296/", "遠端", "綠", DateTime.UtcNow.AddMinutes(-1)));
            });

            var main = registry.Open("http://127.0.0.1:5296/");
            var dialog = new ConnectionDialog(main, registry, manage: true);
            try
            {
                dialog.Show();
                var savedList = (ListBox)dialog.FindName("Saved");
                var localPanel = (UIElement)dialog.FindName("LocalLaunchPanel");
                var exeBox = (TextBox)dialog.FindName("LocalExePathBox");
                var saveBtn = (Button)dialog.FindName("SaveLocalExeButton");

                savedList.SelectedIndex = 0;
                Assert.Equal(Visibility.Visible, localPanel.Visibility);
                Assert.Equal(fakeExe, exeBox.Text);

                // 套用路徑後標記已確認
                saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(registry.GetSaved("http://127.0.0.1:5296/")!.IsExePathConfirmed);

                // 選遠端連線時隱藏本機設定區
                savedList.SelectedIndex = 1;
                Assert.Equal(Visibility.Collapsed, localPanel.Visibility);
            }
            finally
            {
                dialog.Close();
                main.Close();
                dir.Delete(true);
            }
        });
    }
}
