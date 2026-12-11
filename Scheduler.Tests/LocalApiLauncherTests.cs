using System.Net;
using System.Text;
using System.Text.Json;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class LocalApiLauncherTests
{
    [Fact]
    public void A8_ResolveApiExePath_FollowsConfiguredThenParentApiThenSiblingOrder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"A8_Paths_{Guid.NewGuid():N}");
        var uiDir = Path.Combine(root, "ui");
        var parentApiDir = Path.Combine(root, "api");
        var customDir = Path.Combine(root, "custom");
        Directory.CreateDirectory(uiDir);
        Directory.CreateDirectory(parentApiDir);
        Directory.CreateDirectory(customDir);

        try
        {
            Assert.Null(LocalApiLauncher.ResolveApiExePath(uiDir, ""));

            var siblingExe = Path.Combine(uiDir, LocalApiLauncher.ApiExeFileName);
            File.WriteAllText(siblingExe, "stub");
            Assert.Equal(Path.GetFullPath(siblingExe), LocalApiLauncher.ResolveApiExePath(uiDir, ""));

            var parentApiExe = Path.Combine(parentApiDir, LocalApiLauncher.ApiExeFileName);
            File.WriteAllText(parentApiExe, "stub");
            Assert.Equal(Path.GetFullPath(parentApiExe), LocalApiLauncher.ResolveApiExePath(uiDir, ""));

            var customExe = Path.Combine(customDir, "CustomApi.exe");
            File.WriteAllText(customExe, "stub");
            File.WriteAllText(Path.Combine(uiDir, "appsettings.json"), JsonSerializer.Serialize(new
            {
                SchedulerApi = new { BaseUrl = "http://127.0.0.1:5196/", ApiExePath = customExe }
            }));

            Assert.Equal(customExe, LocalApiLauncher.ReadConfiguredApiExePath(uiDir));
            Assert.Equal(Path.GetFullPath(customExe), LocalApiLauncher.ResolveApiExePath(uiDir));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task A8_MainViewModel_StartApiButton_VisibilityTimeoutAndConnectedTransitions()
    {
        // 1. 遠端位址時一律不顯示按鈕
        using var remoteApi = new SchedulerApiService("http://192.168.10.20:5196/");
        await using var remoteVm = new MainViewModel(remoteApi)
        {
            LocalApiExePath = "C:\\fake\\Scheduler.Api.exe",
            ConnectionVisualState = "Disconnected"
        };
        Assert.False(remoteVm.CanShowStartApiButton);

        // 2. 本機位址 + 找不到 exe 不顯示按鈕；找到 exe 且 Disconnected 時顯示
        bool allowHealthy = false;
        var handler = new StubHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/health", StringComparison.OrdinalIgnoreCase))
            {
                if (!allowHealthy)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new ApiHealthInfo { Status = "Healthy", ProcessId = 100 }),
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5196/") };
        using var localApi = new SchedulerApiService(httpClient);
        await using var vm = new MainViewModel(localApi)
        {
            LocalApiExePath = null,
            ConnectionVisualState = "Disconnected",
            ApiLaunchTimeout = TimeSpan.FromMilliseconds(250)
        };

        Assert.False(vm.CanShowStartApiButton);

        vm.LocalApiExePath = "C:\\fake\\Scheduler.Api.exe";
        Assert.True(vm.CanShowStartApiButton);
        Assert.True(vm.StartLocalApiCommand.CanExecute(null));

        int launchedCount = 0;
        vm.LaunchApiHandler = _ =>
        {
            launchedCount++;
            return true;
        };

        // 3. 逾時後應恢復按鈕並顯示逾時文字
        await vm.StartLocalApiCommand.ExecuteAsync(null);
        Assert.Equal(1, launchedCount);
        Assert.False(vm.IsStartingApi);
        Assert.Equal("啟動 API", vm.StartApiButtonText);
        Assert.Equal("API 未在 30 秒內回應", vm.StatusBarMessage);
        Assert.True(vm.StartLocalApiCommand.CanExecute(null));

        // 4. 啟動後健康檢查成功應自動隱藏按鈕並清空狀態列訊息
        allowHealthy = true;
        await vm.StartLocalApiCommand.ExecuteAsync(null);
        Assert.Equal(2, launchedCount);
        Assert.False(vm.IsStartingApi);
        Assert.False(vm.CanShowStartApiButton);
        Assert.Equal("Connected", vm.ConnectionVisualState);
        Assert.Equal(string.Empty, vm.StatusBarMessage);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }
}
