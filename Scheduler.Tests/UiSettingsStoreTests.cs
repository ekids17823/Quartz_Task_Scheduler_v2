using System.ComponentModel;
using System.IO;
using System.Windows;
using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class UiSettingsStoreTests
{
    [Fact]
    public void B7_UiSettingsStore_SaveAndLoad_RoundTripsAndHandlesCorruptedFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B7_Store_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var filePath = Path.Combine(tempDir, "ui-settings.json");

        try
        {
            var store = new UiSettingsStore(filePath);

            // 檔案不存在時應回傳預設值
            var initial = store.Load();
            Assert.False(initial.ShowAdvancedSettings);
            Assert.Equal(1600, initial.MainWindow.Width);
            Assert.Equal(220, initial.MainWindow.GroupPaneWidth);

            // 保存與讀取往返
            initial.ShowAdvancedSettings = true;
            initial.LastBrowseDirectory = @"C:\Scripts";
            initial.MainWindow.Left = 120;
            initial.MainWindow.Top = 80;
            initial.MainWindow.Width = 1280;
            initial.MainWindow.Height = 760;
            initial.MainWindow.Maximized = true;
            initial.MainWindow.GroupPaneWidth = 280;
            initial.MainWindow.SortColumn = "群組";
            initial.MainWindow.SortDirection = "Descending";
            initial.MainWindow.Columns.Add(new ColumnLayoutSetting
            {
                Header = "描述",
                Width = 300,
                DisplayIndex = 2,
                Visible = false
            });
            store.Save(initial);

            var reloaded = store.Load();
            Assert.True(reloaded.ShowAdvancedSettings);
            Assert.Equal(@"C:\Scripts", reloaded.LastBrowseDirectory);
            Assert.Equal(120, reloaded.MainWindow.Left);
            Assert.Equal(80, reloaded.MainWindow.Top);
            Assert.Equal(1280, reloaded.MainWindow.Width);
            Assert.Equal(760, reloaded.MainWindow.Height);
            Assert.True(reloaded.MainWindow.Maximized);
            Assert.Equal(280, reloaded.MainWindow.GroupPaneWidth);
            Assert.Equal("群組", reloaded.MainWindow.SortColumn);
            Assert.Equal("Descending", reloaded.MainWindow.SortDirection);
            Assert.Single(reloaded.MainWindow.Columns);
            Assert.False(reloaded.MainWindow.Columns[0].Visible);

            // 檔案損毀時不可丟出例外，應安全退回預設值
            File.WriteAllText(filePath, "{ invalid json !!!");
            var fallback = store.Load();
            Assert.Equal(1600, fallback.MainWindow.Width);
            Assert.False(fallback.ShowAdvancedSettings);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void B7_WindowPlacement_OffScreenRect_FallsBackToPrimaryCenter()
    {
        var primary = new Rect(0, 0, 1920, 1040);
        var monitors = new[] { primary };

        // 模擬外接螢幕已拔除：原儲存座標 (2560, 100) 超出目前螢幕工作區
        var offScreen = new Rect(2560, 100, 1200, 800);
        var resolved = WindowPlacementHelper.ResolvePlacement(offScreen, monitors, primary);

        Assert.Equal(360, resolved.Left);
        Assert.Equal(120, resolved.Top);
        Assert.Equal(1200, resolved.Width);
        Assert.Equal(800, resolved.Height);

        // 合法座標應保持不變
        var valid = new Rect(50, 40, 1000, 700);
        var resolvedValid = WindowPlacementHelper.ResolvePlacement(valid, monitors, primary);
        Assert.Equal(valid, resolvedValid);
    }
}
