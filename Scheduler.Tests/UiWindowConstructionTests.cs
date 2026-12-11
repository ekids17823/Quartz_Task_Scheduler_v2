using System.Windows;
using System.Windows.Threading;
using Scheduler.Ui;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class UiWindowConstructionTests
{
    private static readonly Lazy<Dispatcher> StaDispatcher = new(StartStaDispatcher, isThreadSafe: true);

    private static Dispatcher StartStaDispatcher()
    {
        Dispatcher? dispatcher = null;
        Exception? startupError = null;
        using var ready = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current == null)
                {
                    var app = new App();
                    app.InitializeComponent();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }

                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                startupError = ex;
                ready.Set();
            }
        });

        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        ready.Wait();
        if (startupError != null)
        {
            throw new InvalidOperationException("無法啟動 WPF STA 測試主機", startupError);
        }

        return dispatcher!;
    }

    private static Task RunOnStaAsync(Func<Task> action)
    {
        return StaDispatcher.Value.InvokeAsync(action).Task.Unwrap();
    }

    private static void RunOnSta(Action action)
    {
        StaDispatcher.Value.Invoke(action);
    }

    [Fact]
    public void B7_MainViewModel_HasPublicParameterlessConstructor()
    {
        var ctor = typeof(MainViewModel).GetConstructor(Type.EmptyTypes);
        Assert.NotNull(ctor);
    }

    [Fact]
    public async Task B7_MainWindow_ConstructsOnSta_WithMainViewModelDataContext()
    {
        await RunOnStaAsync(async () =>
        {
            var window = new MainWindow();
            try
            {
                var vm = Assert.IsType<MainViewModel>(window.DataContext);
                await vm.DisposeAsync();
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void B7_AddJobWindow_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var window = new AddJobWindow();
            window.Close();
        });
    }

    [Fact]
    public void B7_EditTriggerWindow_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var window = new EditTriggerWindow(new EditTriggerViewModel());
            window.Close();
        });
    }

    [Fact]
    public void B7_LogViewerWindow_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var window = new LogViewerWindow("G", "N");
            window.Close();
        });
    }

    [Fact]
    public void B7_SystemLogViewerWindow_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var window = new SystemLogViewerWindow();
            window.Close();
        });
    }

    [Fact]
    public void F5_EditTriggerWindow_WithOnStartupTrigger_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var dto = new Scheduler.Core.Models.TriggerDto
            {
                UiTabType = "OnStartup",
                StartupDelaySeconds = 45
            };
            var vm = new EditTriggerViewModel(dto);
            var window = new EditTriggerWindow(vm);
            Assert.True(vm.IsOnStartup);
            Assert.False(vm.CanUseAdvancedSettingsPanel);
            window.Close();
        });
    }

    [Fact]
    public async Task F2_MainWindow_WithFilterBar_ConstructsOnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var window = new MainWindow();
            try
            {
                var vm = Assert.IsType<MainViewModel>(window.DataContext);
                Assert.NotNull(vm.JobsView);
                Assert.Equal(6, vm.StatusFilterOptions.Count);
                Assert.Equal("顯示 0 / 共 0 筆", vm.FilterCountText);
                await vm.DisposeAsync();
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task F4_MainWindow_WithGroupTree_ConstructsOnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var window = new MainWindow();
            try
            {
                var vm = Assert.IsType<MainViewModel>(window.DataContext);
                Assert.Single(vm.GroupTreeRoots);
                Assert.Equal("全部排程 (0)", vm.GroupTreeRoots[0].DisplayText);
                Assert.True(vm.IsGroupPaneVisible);
                await vm.DisposeAsync();
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void F3_AddJobWindow_DuplicateMode_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var source = new JobItemViewModel();
            source.UpdateFromInfo(new Scheduler.Core.Models.JobInfo
            {
                JobName = "SrcJob",
                JobGroup = "Ops",
                FileName = "cmd.exe",
                State = "已停用",
                Triggers =
                {
                    new Scheduler.Core.Models.TriggerDto
                    {
                        TriggerName = "old-trigger-id",
                        TriggerGroup = "DefaultGroup",
                        UiTabType = "OnStartup",
                        StartupDelaySeconds = 15
                    }
                }
            });

            var vm = AddJobViewModel.CreateForDuplicate(source, "SrcJob - 複本");
            var window = new AddJobWindow(vm);
            Assert.True(vm.IsCreationMode);
            Assert.Equal("建立新排程", vm.WindowTitle);
            Assert.Equal("SrcJob - 複本", vm.JobName);
            Assert.NotEqual("old-trigger-id", vm.Triggers[0].TriggerName);
            window.Close();
        });
    }

    [Fact]
    public void F6_WindowsImportWindow_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var window = new WindowsImportWindow();
            var vm = Assert.IsType<WindowsImportViewModel>(window.DataContext);
            Assert.Equal("停用", vm.SelectedPostImportState);
            Assert.True(vm.IsDisabledAfterImport);
            window.Close();
        });
    }

    [Fact]
    public void B10_WindowsImportWindow_LocalTaskCheckbox_TogglesSelectionWithSingleClick()
    {
        RunOnSta(() =>
        {
            var window = new WindowsImportWindow();
            var vm = Assert.IsType<WindowsImportViewModel>(window.DataContext);
            vm.LocalTasks.Add(new LocalWindowsTaskItemViewModel(new Scheduler.Core.Models.LocalWindowsTaskSummary
            {
                Path = "\\驗收\\Task1",
                Name = "Task1",
                State = "就緒"
            }));

            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(1280, 880));
            root.Arrange(new Rect(0, 0, 1280, 880));
            root.UpdateLayout();

            var grid = FindDescendants<System.Windows.Controls.DataGrid>(root)
                .First(g => ReferenceEquals(g.ItemsSource, vm.LocalTasks));
            var checkBox = FindDescendants<System.Windows.Controls.CheckBox>(grid).First();

            Assert.True(checkBox.IsHitTestVisible);
            Assert.True(checkBox.IsEnabled);

            var peer = new System.Windows.Automation.Peers.CheckBoxAutomationPeer(checkBox);
            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            Assert.True(vm.LocalTasks[0].IsSelected);

            ((System.Windows.Automation.Provider.IToggleProvider)peer).Toggle();
            Assert.False(vm.LocalTasks[0].IsSelected);

            window.Close();
        });
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindDescendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    [Fact]
    public void F6_AddJobWindow_ImportPreviewMode_ConstructsOnSta()
    {
        RunOnSta(() =>
        {
            var req = new Scheduler.Core.Models.ScheduleRequest
            {
                JobName = "ImportPreviewTask",
                JobGroup = "Windows\\Group",
                FileName = "cmd.exe",
                Arguments = "/c echo test"
            };
            var vm = AddJobViewModel.CreateForImportPreview(req);
            var window = new AddJobWindow(vm);
            Assert.True(vm.IsImportPreviewMode);
            Assert.True(vm.CanEditIdentity);
            Assert.False(vm.ShowHistoryTab);
            Assert.Equal("匯入前檢視：ImportPreviewTask", vm.WindowTitle);
            Assert.Equal("確定", vm.PrimaryActionText);
            window.Close();
        });
    }

    [Fact]
    public async Task F7_AllUiWindows_HaveProjectResourceIcon_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var mainWindow = new MainWindow();
            var addJobWindow = new AddJobWindow();
            var editTriggerWindow = new EditTriggerWindow(new EditTriggerViewModel());
            var logViewerWindow = new LogViewerWindow("G", "N");
            var systemLogViewerWindow = new SystemLogViewerWindow();
            var windowsImportWindow = new WindowsImportWindow();

            try
            {
                var windows = new Window[]
                {
                    mainWindow,
                    addJobWindow,
                    editTriggerWindow,
                    logViewerWindow,
                    systemLogViewerWindow,
                    windowsImportWindow
                };

                foreach (var win in windows)
                {
                    Assert.NotNull(win.Icon);
                    var uriText = win.Icon!.ToString();
                    Assert.Contains("scheduler-ui.ico", uriText, StringComparison.OrdinalIgnoreCase);

                    var titleBar = FindLogicalChild<Wpf.Ui.Controls.TitleBar>(win);
                    Assert.NotNull(titleBar);
                    Assert.NotNull(titleBar!.Icon);
                }

                if (mainWindow.DataContext is MainViewModel mainVm)
                {
                    await mainVm.DisposeAsync();
                }
            }
            finally
            {
                foreach (var win in new Window[] { mainWindow, addJobWindow, editTriggerWindow, logViewerWindow, systemLogViewerWindow, windowsImportWindow })
                {
                    win.Close();
                }
            }
        });
    }

    [Fact]
    public void A7_EventListWindows_HaveDescriptionColumnRightOfEventId_OnSta()
    {
        RunOnSta(() =>
        {
            var addJobWindow = new AddJobWindow();
            var logViewerWindow = new LogViewerWindow("G", "N");
            var systemLogViewerWindow = new SystemLogViewerWindow();

            try
            {
                var historyGrid = addJobWindow.FindName("HistoryLogsGrid") as System.Windows.Controls.DataGrid;
                var logGrid = logViewerWindow.FindName("LogsGrid") as System.Windows.Controls.DataGrid;
                var sysGrid = systemLogViewerWindow.FindName("LogsGrid") as System.Windows.Controls.DataGrid;

                Assert.NotNull(historyGrid);
                Assert.NotNull(logGrid);
                Assert.NotNull(sysGrid);

                AssertDescriptionRightOf(historyGrid!, "事件識別碼");
                AssertDescriptionRightOf(logGrid!, "事件識別碼");
                AssertDescriptionRightOf(sysGrid!, "事件 ID");
            }
            finally
            {
                addJobWindow.Close();
                logViewerWindow.Close();
                systemLogViewerWindow.Close();
            }
        });
    }

    private static void AssertDescriptionRightOf(System.Windows.Controls.DataGrid grid, string eventIdHeader)
    {
        var headers = grid.Columns.Select(c => c.Header?.ToString()).ToList();
        int eventIndex = headers.IndexOf(eventIdHeader);
        int descIndex = headers.IndexOf("說明");
        Assert.True(eventIndex >= 0, $"找不到欄位 {eventIdHeader}");
        Assert.Equal(eventIndex + 1, descIndex);
    }

    private static T? FindLogicalChild<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T match)
            {
                return match;
            }
            if (child is DependencyObject depChild)
            {
                var nested = FindLogicalChild<T>(depChild);
                if (nested != null)
                {
                    return nested;
                }
            }
        }
        return null;
    }
}
