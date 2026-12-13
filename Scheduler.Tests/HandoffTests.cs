using System.Diagnostics;
using System.IO;
using System.Windows;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed partial class UiWindowConstructionTests
{
    [Fact]
    public Task d2_ForwardReuseAndRejectInvalid_OnSta() => RunOnStaAsync(async () =>
    {
        string name = "QuartzTest-" + Guid.NewGuid();
        var root = Directory.CreateTempSubdirectory();
        var registry = new ConnectionWindows(new UiSettingsStore(Path.Combine(root.FullName,"ui-settings.json")));
        using var owner = new UiHandoff(name);
        using var client = new UiHandoff(name);
        var first = registry.Open("http://127.0.0.1:1/");
        var opened = new HashSet<MainWindow> { first };
        try
        {
            Assert.True(owner.IsPrimary);
            Assert.False(client.IsPrimary);
            owner.Listen(first.Dispatcher, url => opened.Add(registry.Open(url)));
            first.WindowState = WindowState.Minimized;
            Assert.True(await client.ForwardAsync("http://127.0.0.1:1"));
            Assert.Single(opened);
            Assert.Equal(WindowState.Normal, first.WindowState);
            Assert.False(await client.ForwardAsync("file:///invalid"));
            Assert.Single(opened);
            Assert.True(await client.ForwardAsync("http://127.0.0.1:2"));
            Assert.Equal(2, opened.Count);
        }
        finally
        {
            foreach (var w in opened) w.Close();
            root.Delete(true);
        }
    });

    [Fact]
    public Task d4a_ForwardedWindowIsOffset_OnSta() => RunOnStaAsync(() =>
    {
        var root = Directory.CreateTempSubdirectory();
        var registry = new ConnectionWindows(new UiSettingsStore(Path.Combine(root.FullName,"ui-settings.json")));
        var first = registry.Open("http://127.0.0.1:1/");
        MainWindow? second = null;
        try
        {
            first.WindowState = WindowState.Normal;
            first.Left = 100;
            first.Top = 100;
            second = registry.OpenForwarded("http://127.0.0.1:2/");
            Assert.NotSame(first, second);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(first);
            Assert.Equal(first.Left + 30 / dpi.DpiScaleX, second.Left, 3);
            Assert.Equal(first.Top + 30 / dpi.DpiScaleY, second.Top, 3);
            Assert.Same(first, registry.OpenForwarded("http://127.0.0.1:1/"));
        }
        finally
        {
            second?.Close();
            first.Close();
            root.Delete(true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public async Task d2_NoResponseFallsBack()
    {
        string name = "QuartzTest-" + Guid.NewGuid();
        using var owner = new UiHandoff(name);
        using var client = new UiHandoff(name);
        var clock = Stopwatch.StartNew();
        Assert.False(await client.ForwardAsync("http://localhost:1"));
        Assert.InRange(clock.ElapsedMilliseconds, 1800, 3000);
    }

    [Fact]
    public Task d2_LastCloseRejectsPendingRequest_OnSta() => RunOnStaAsync(async () =>
    {
        var root = Directory.CreateTempSubdirectory();
        var registry = new ConnectionWindows(new UiSettingsStore(Path.Combine(root.FullName,"ui-settings.json")));
        string name = "QuartzTest-" + Guid.NewGuid();
        using var owner = new UiHandoff(name);
        using var client = new UiHandoff(name);
        var window = registry.Open("http://127.0.0.1:1/");
        try
        {
            int calls = 0;
            registry.LastClosed += owner.Dispose;
            owner.Listen(window.Dispatcher, _ => calls++);
            Task<bool>? pending = null;
            window.Closing += (_, _) => pending = client.ForwardAsync("http://localhost:2");
            window.Close();
            Assert.False(await pending!);
            Assert.Equal(0, calls);
            using var replacement = new UiHandoff(name);
            Assert.True(replacement.IsPrimary);
        }
        finally { root.Delete(true); }
    });
}
