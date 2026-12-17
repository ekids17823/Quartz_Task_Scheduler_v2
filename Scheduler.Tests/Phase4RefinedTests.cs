using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Controls;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Xunit;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Scheduler.Tests;

[Collection("StaUi")]
public class Phase4RefinedTests
{
    [Fact]
    public async Task Item04_HighContrastThemeLoadsSystemPaletteAndDisablesMica_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase4_04_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                var app = Assert.IsType<App>(Application.Current);
                var win = new AddJobWindow(new AddJobViewModel(null, null, store), store);
                try
                {
                    win.Show();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                    app.ApplyTheme(ApplicationTheme.HighContrast);
                    Assert.Equal(WindowBackdropType.None, win.WindowBackdropType);
                    Assert.Contains(
                        app.Resources.MergedDictionaries,
                        d => d.Source != null && d.Source.OriginalString.EndsWith("Themes/HighContrast.xaml", StringComparison.OrdinalIgnoreCase));

                    // 高對比資源表中應包含完整關鍵語意筆刷，避免白底撞字
                    Assert.NotNull(app.Resources["PanelBrush"]);
                    Assert.NotNull(app.Resources["SuccessTextBrush"]);
                    Assert.NotNull(app.Resources["ErrorTextBrush"]);
                    Assert.NotNull(app.Resources["CardBackgroundFillColorDefaultBrush"]);

                    // 切回一般主題時恢復 Mica 背景效果
                    app.ApplyTheme(ApplicationTheme.Dark);
                    Assert.Equal(WindowBackdropType.Mica, win.WindowBackdropType);
                }
                finally
                {
                    app.ApplyTheme(ApplicationTheme.Light);
                    win.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Item07_TimelineWindowIsModelessSingletonPerMainViewModelAndClosesOnDispose_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase4_07_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                using var api = new SchedulerApiService("http://127.0.0.1:1/");
                var mainWin = new MainWindow(store, api);
                try
                {
                    mainWin.Show();
                    var vm = Assert.IsType<MainViewModel>(mainWin.DataContext);

                    // 第一次呼叫非模態開啟（若為模態 ShowDialog 則執行會阻塞在此不會返回）
                    vm.OpenTimelineCommand.Execute(null);
                    var first = vm.ActiveTimelineWindow;
                    Assert.NotNull(first);
                    Assert.True(first!.IsVisible);

                    // 再次開啟應重用並聚焦既有單例，不開啟第二個視窗
                    vm.OpenTimelineCommand.Execute(null);
                    Assert.Same(first, vm.ActiveTimelineWindow);

                    // DisposeAsync 應主動關閉該時間軸視窗並釋放資源
                    await vm.DisposeAsync();
                    Assert.Null(vm.ActiveTimelineWindow);
                    Assert.False(first.IsVisible);
                }
                finally
                {
                    mainWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(0.0)]      // 無垂直捲軸
    [InlineData(17.0)]     // 100% DPI 典型捲軸寬度
    [InlineData(21.25)]    // 125% DPI 捲軸寬度
    [InlineData(25.5)]     // 150% DPI 捲軸寬度
    public async Task Item10_TimelineToolTipAndDynamicAxisAlignmentAcrossDpiWidths_OnSta(double simulatedScrollbarWidth)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase4_10_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                var vm = new TimelineViewModel(new SchedulerApiService("http://127.0.0.1:1/"));
                var row = new TimelineRowViewModel
                {
                    JobGroup = "Ops\\Daily",
                    JobName = "VeryLongJobNameThatMayTruncate",
                    Occurrences = new[]
                    {
                        new UpcomingOccurrenceDto
                        {
                            JobGroup = "Ops\\Daily",
                            JobName = "VeryLongJobNameThatMayTruncate",
                            TriggerName = "T1",
                            FireTimeUtc = DateTime.UtcNow.AddMinutes(30)
                        }
                    }
                };

                // ToolTip 必須同時包含完整排程名稱與群組
                Assert.Contains("VeryLongJobNameThatMayTruncate", row.HeaderToolTip);
                Assert.Contains("Ops\\Daily", row.HeaderToolTip);

                vm.Rows.Add(row);
                var win = new TimelineWindow(vm, store) { Width = 1100, Height = 520 };
                try
                {
                    win.Show();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    win.UpdateLayout();

                    win.SyncHeaderAxisAlignment(simulatedScrollbarWidth);
                    win.UpdateLayout();

                    var headerBorder = Assert.IsType<Border>(win.FindName("HeaderBorder"));
                    var histogram = Assert.IsType<TimelineHistogramCanvas>(win.FindName("HistogramCanvas"));
                    var listBox = Assert.IsType<ListBox>(win.FindName("TimelineListBox"));

                    Assert.Equal(8.0 + simulatedScrollbarWidth, headerBorder.Padding.Right, 2);
                    var rowCanvas = FindVisualChild<TimelineRowCanvas>(listBox);
                    Assert.NotNull(rowCanvas);

                    // 由於 WPF LayoutRounding (125% DPI 下以 0.8 DIP 為步進單位)，允許 <= 0.5 DIP 布局舍入誤差
                    var diff = rowCanvas!.ActualWidth - histogram.ActualWidth;
                    Assert.InRange(diff, simulatedScrollbarWidth - 0.5, simulatedScrollbarWidth + 0.5);

                    // 若加入 30 筆資料使垂直捲軸啟用，清除模擬後應自動追蹤 ScrollContentPresenter 寬度，使上下繪圖寬度永遠對齊
                    if (simulatedScrollbarWidth == 0.0)
                    {
                        for (int i = 1; i <= 30; i++)
                        {
                            vm.Rows.Add(new TimelineRowViewModel
                            {
                                JobGroup = "Ops\\Scroll",
                                JobName = $"ScrollRow_{i:00}",
                                Occurrences = row.Occurrences
                            });
                        }

                        win.ClearSimulatedAlignmentForTest();
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                        win.UpdateLayout();
                        win.SyncHeaderAxisAlignment();
                        win.UpdateLayout();

                        var scrolledRowCanvas = FindVisualChild<TimelineRowCanvas>(listBox);
                        Assert.NotNull(scrolledRowCanvas);
                        Assert.True(headerBorder.Padding.Right >= 8.0);
                        Assert.InRange(Math.Abs(scrolledRowCanvas!.ActualWidth - histogram.ActualWidth), 0, 1.0);
                    }
                }
                finally
                {
                    win.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Item12_SystemMenuSplitAndIdentityApplySuccessBanner_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase4_12_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                var instanceId = Guid.NewGuid();
                using var api = new SchedulerApiService(new HttpClient(new StubHandler(req =>
                {
                    if (req.Method == HttpMethod.Put)
                    {
                        var info = new InstanceInfo(instanceId, "精選主機", "藍", "精選主機");
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = JsonContent.Create(info)
                        };
                    }
                    if (req.RequestUri?.AbsolutePath.Contains("api/admin/status", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = JsonContent.Create(new SystemStatusDto
                            {
                                InstanceId = instanceId,
                                DisplayName = "舊名稱",
                                AccentColor = "青灰",
                                EffectiveDisplayName = "舊名稱",
                                ApiVersion = "1.0"
                            })
                        };
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                })) { BaseAddress = new Uri("http://127.0.0.1:5296/") });

                api.SetInstance(new InstanceInfo(instanceId, "舊名稱", "青灰", "舊名稱"));

                var mainWin = new MainWindow(store, api);
                var statusWin = new SystemStatusWindow(new SystemStatusViewModel(api, null, null, store), store);
                try
                {
                    var viewMenu = Assert.IsType<ContextMenu>(mainWin.FindName("ViewMenu"));
                    var systemMenu = Assert.IsType<ContextMenu>(mainWin.FindName("SystemMenu"));
                    var viewHeaders = viewMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToList();
                    var systemHeaders = systemMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToList();

                    Assert.Equal(new[] { "執行紀錄查詢", "管理記錄", "未來排程時間軸" }, viewHeaders);
                    Assert.Equal(new[] { "系統狀態與設定", "管理連線…", "自動啟動管理" }, systemHeaders);

                    // 套用實例識別成功應顯示綠色成功訊息，且重編輯輸入框時自動收起
                    statusWin.Show();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Assert.Equal(Visibility.Collapsed, statusWin.IdentitySuccess.Visibility);

                    statusWin.IdentityName.Text = "精選主機";
                    await statusWin.ApplyIdentityAsync();
                    Assert.Equal(string.Empty, statusWin.IdentityError.Text);
                    Assert.Equal(Visibility.Visible, statusWin.IdentitySuccess.Visibility);
                    Assert.Contains("✓", statusWin.IdentitySuccess.Text);

                    statusWin.IdentityName.Text = "再次修改中";
                    Assert.Equal(Visibility.Collapsed, statusWin.IdentitySuccess.Visibility);

                    if (mainWin.DataContext is MainViewModel mvm)
                    {
                        await mvm.DisposeAsync();
                    }
                }
                finally
                {
                    statusWin.Close();
                    mainWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Item13_ConnectionListPlaceholder_FolderIcons_PrimaryImportAndThemedRenamePrompt_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"Phase4_13_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));
        store.Update(d =>
        {
            d.Connections.Add(new SavedConnection("http://127.0.0.1:5196/", string.Empty, "", DateTime.UtcNow));
            d.Connections.Add(new SavedConnection("http://127.0.0.1:5296/", "測試機", "藍", DateTime.UtcNow.AddMinutes(-5)));
        });

        try
        {
            await UiWindowConstructionTests.RunOnStaAsync(async () =>
            {
                using var api = new SchedulerApiService("http://127.0.0.1:1/");
                var mainWin = new MainWindow(store, api);
                var connDialog = new ConnectionDialog(mainWin, new ConnectionWindows(store), manage: true);
                var addWin = new AddJobWindow(new AddJobViewModel(new JobItemViewModel { JobGroup = "G", JobName = "N" }, api, store), store);
                var logWin = new LogViewerWindow("G", "N", api, store);
                var sysLogWin = new SystemLogViewerWindow(api, store);
                var importWin = new WindowsImportWindow(new WindowsImportViewModel(api));
                var renamePrompt = MainViewModel.CreateGroupRenamePrompt("OldGroup", _ => { });

                try
                {
                    connDialog.Show();
                    connDialog.UpdateLayout();
                    Assert.Contains("http://", connDialog.Address.PlaceholderText);

                    // 未命名連線的名牌 TextBlock 應 Collapsed，不留空白第一行
                    var firstItem = (ListBoxItem)connDialog.Saved.ItemContainerGenerator.ContainerFromIndex(0);
                    Assert.NotNull(firstItem);
                    var firstTextBlocks = FindVisualChildren<TextBlock>(firstItem).ToList();
                    Assert.Contains(firstTextBlocks, tb => tb.Visibility == Visibility.Collapsed);

                    // 三個日誌檢視不應再有文字 Emoji 📁，而應改為 Folder24 向量圖示（先顯示視窗並切至歷程分頁以具現化視覺樹）
                    logWin.Show();
                    logWin.UpdateLayout();
                    sysLogWin.Show();
                    sysLogWin.UpdateLayout();
                    ((AddJobViewModel)addWin.DataContext).SelectedTabIndex = 4;
                    addWin.Show();
                    addWin.UpdateLayout();

                    Assert.DoesNotContain(FindVisualChildren<TextBlock>(logWin), tb => tb.Text == "📁");
                    Assert.Contains(FindVisualChildren<SymbolIcon>(logWin), ic => ic.Symbol == SymbolRegular.Folder24);
                    Assert.Contains(FindVisualChildren<SymbolIcon>(sysLogWin), ic => ic.Symbol == SymbolRegular.Folder24);
                    Assert.Contains(FindVisualChildren<SymbolIcon>(addWin), ic => ic.Symbol == SymbolRegular.Folder24);

                    // Windows 匯入視窗主按鈕應為 Primary
                    var importBtn = Assert.IsType<Wpf.Ui.Controls.Button>(importWin.FindName("ImportButton"));
                    Assert.Equal(ControlAppearance.Primary, importBtn.Appearance);

                    // 群組重新命名對話框應綁定應用程式主題動態資源
                    Assert.NotNull(renamePrompt.ReadLocalValue(Control.BackgroundProperty));
                    Assert.NotNull(renamePrompt.ReadLocalValue(Control.ForegroundProperty));

                    if (mainWin.DataContext is MainViewModel mvm)
                    {
                        await mvm.DisposeAsync();
                    }
                }
                finally
                {
                    renamePrompt.Close();
                    importWin.Close();
                    sysLogWin.Close();
                    logWin.Close();
                    addWin.Close();
                    connDialog.Close();
                    mainWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched) return matched;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched) yield return matched;
            foreach (var grand in FindVisualChildren<T>(child)) yield return grand;
        }
    }
}
