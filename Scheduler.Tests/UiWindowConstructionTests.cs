using System.Net.Http;
using System.Net.Http.Json;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Scheduler.Core.Models;
using Scheduler.Ui;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Xunit;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Scheduler.Tests;

[Collection("StaUi")]
public sealed partial class UiWindowConstructionTests
{
    [Theory]
    [InlineData("Interval", null)]
    [InlineData("Daily", "0 0 9 * * ?")]
    [InlineData("OneTime", null)]
    public void c3a_KeepDescription_OnSta(string type, string? cron) => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var original = new TriggerDto { UiTabType = type, CronExpression = cron,
            Description = "第二個觸發程序", RepeatInterval = type == "Interval" ? 5 : null };
        var vm = new EditTriggerViewModel(original, api);
        Assert.Equal(original.Description, vm.ToDto().Description);
    });

    [Theory]
    [InlineData("Interval", null)]
    [InlineData("Daily", "0 0 9 * * ?")]
    public void c3b_KeepSeconds_OnSta(string type, string? cron) => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var original = new TriggerDto { UiTabType = type, CronExpression = cron,
            RepeatInterval = 7, RepeatIntervalUnit = "Second" };
        var vm = new EditTriggerViewModel(original, api);
        var win = new EditTriggerWindow(vm);
        try
        {
            var result = vm.ToDto();
            Assert.Equal("Second", result.RepeatIntervalUnit);
            Assert.Equal(7, result.RepeatInterval);
            Assert.Equal(original.StartAt, result.StartAt);
            vm.StartAtDate = DateTime.Today.AddDays(1);
            Assert.NotNull(vm.ToDto().StartAt);
            Assert.Null(original.StartAt);
        }
        finally { win.Close(); }
    });

    [Fact]
    public void c3d_KeepDayRepeat_OnSta() => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var dto = new TriggerDto { UiTabType = "OneTime", RepeatInterval = 2, RepeatIntervalUnit = "Day",
            RepeatDuration = 10, RepeatDurationUnit = "Day" };
        var saved = new EditTriggerViewModel(dto, api).ToDto();
        Assert.Equal("Day", saved.RepeatIntervalUnit);
        Assert.Equal(2, saved.RepeatInterval);
        Assert.Equal(10, saved.RepeatDuration);
    });

    [Fact]
    public void c3c_DefaultDuration_OnSta() => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var vm = new EditTriggerViewModel(new TriggerDto { UiTabType = "Daily",
            CronExpression = "0 0 9 * * ?", RepeatInterval = 1, RepeatDuration = 10 }, api);
        Assert.Equal("Minute", vm.ToDto().RepeatDurationUnit);
    });

    [Fact]
    public void s10_NineResults_OnSta() => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var lines = Enumerable.Range(1, 9).Select(i => (i == 1 ? "略過（已存在）\n" : "") + $"財務.報表{i}").ToArray();
        var win = new BatchResultWindow("結果", "略過 9 筆", lines, api);
        try
        {
            win.Show();
            win.UpdateLayout();
            var scroll = FindVisualChildren<ScrollViewer>(win.ResultList).First();
            Assert.Equal(0, scroll.ScrollableHeight);
            var boxes = FindVisualChildren<TextBox>(win.ResultList).ToArray();
            Assert.Equal(9, boxes.Length);
            Assert.True(boxes[0].ActualHeight > boxes[1].ActualHeight);
            Assert.True(boxes.Last().TranslatePoint(default, win.ResultList).Y + boxes.Last().ActualHeight <= win.ResultList.ActualHeight);
            boxes.Last().SelectAll();
            Assert.Equal(lines.Last(), boxes.Last().SelectedText);
            win.Hide();
            bool closedByEscape = false;
            win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                AccessKeyManager.ProcessKey(PresentationSource.FromVisual(win), "\x1b", false);
                closedByEscape = !win.IsVisible;
                if (!closedByEscape) win.Close();
            });
            win.ShowDialog();
            Assert.True(closedByEscape);
        }
        finally { win.Close(); }
    });

    [Fact]
    public void s9_CustomDates_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var vm = new ExecutionHistoryViewModel(api)
        {
            SelectedTimeRange = LogTimeRangeHelper.CustomRange,
            CustomFromDate = new DateTime(2026, 12, 31), CustomToDate = new DateTime(2026, 12, 1)
        };
        var win = new ExecutionHistoryWindow(vm, store) { Width = 1000 };
        try
        {
            win.Show();
            win.UpdateLayout();
            Assert.Same(win.CustomFromDatePicker.Parent, win.CustomToDatePicker.Parent);
            foreach (var (picker, name) in new[] { (win.CustomFromDatePicker, "起始日期"), (win.CustomToDatePicker, "結束日期") })
            {
                Assert.Equal(185, picker.Width);
                Assert.InRange(picker.ActualWidth, 184, 186);
                Assert.Equal(name, UIElementAutomationPeer.CreatePeerForElement(picker)!.GetName());
                var input = FindVisualChildren<System.Windows.Controls.Primitives.DatePickerTextBox>(picker).Single();
                Assert.True(input.ExtentWidth <= input.ViewportWidth + 1, $"{input.Text} {input.ExtentWidth}/{input.ViewportWidth} width={input.ActualWidth}");
            }
            win.CustomFromDatePicker.IsDropDownOpen = true;
            win.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.False(win.CustomFromDatePicker.IsDropDownOpen);
            Assert.True(win.IsVisible);
        }
        finally { win.Close(); dir.Delete(true); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void s8_WeeklyPreview_OnSta(int source) => RunOnSta(() =>
    {
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var vm = new WindowsImportViewModel(api) { SelectedSourceTabIndex = source };
        vm.LocalTasks.Add(new LocalWindowsTaskItemViewModel(new LocalWindowsTaskSummary()));
        var item = new WindowsImportPreviewItemViewModel(new WindowsTaskConversion
        {
            Status = "Full", Request = new ScheduleRequest
            {
                JobName = "週報", Triggers = { new TriggerDto { CronExpression = "0 30 14 ? * MON-FRI" } }
            }
        });
        vm.PreviewItems.Add(item);
        var win = new WindowsImportWindow(vm) { Width = 1216, Height = 638 };
        try
        {
            win.Show();
            win.UpdateLayout();
            var grid = win.PreviewDataGrid;
            var text = FindVisualChildren<TextBlock>(grid).Single(t => t.Text == item.TriggerSummary);
            Assert.Contains("星期一至星期五", text.Text);
            Assert.Contains("14:30", text.Text);
            Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
            Assert.Equal(item.TriggerSummary, System.Windows.Automation.AutomationProperties.GetName(text));
            var probe = new TextBlock { Text = text.Text, TextWrapping = TextWrapping.Wrap,
                FontSize = text.FontSize, FontFamily = text.FontFamily };
            probe.Measure(new Size(text.ActualWidth, double.PositiveInfinity));
            Assert.True(probe.DesiredSize.Height <= text.ActualHeight + 1);
            var button = FindVisualChildren<Button>(grid).Single(b => Equals(b.Content, "內容..."));
            Assert.True(button.ActualHeight >= 28 && button.Focusable);
            Assert.True(button.TranslatePoint(default, grid).X + button.ActualWidth <= grid.ActualWidth);
        }
        finally { win.Close(); }
    });

    [Fact]
    public void s7_EventTitle_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        Window[] windows = [new AddJobWindow(new AddJobViewModel(null, api, store), store),
            new LogViewerWindow("G", "N", api, store),
            new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store)];
        try
        {
            foreach (var window in windows)
            {
                var detail = (Scheduler.Ui.Controls.LogDetail)window.FindName("DetailsView");
                foreach (var (id, title) in new[] { (203, "執行失敗"), (328, "已終止") })
                {
                    var log = new JobLogEntry { EventId = id, ExitCode = 7, RunTimeMs = 42, ErrorMessage = "raw" };
                    detail.DataContext = window is ExecutionHistoryWindow
                        ? new CrossJobLogEntryViewModel(log) : new JobLogEntryViewModel(log);
                    Assert.Equal($"{title} · 結束碼 7 · 42 毫秒", detail.Summary.Text);
                    Assert.Equal("raw", log.ErrorMessage);
                }
            }
        }
        finally { foreach (var window in windows) window.Close(); dir.Delete(true); }
    });

    [Fact]
    public void s6_FixedDetail_OnSta() => RunOnSta(() =>
    {
        var detail = new Scheduler.Ui.Controls.LogDetail();
        var win = new Window { Content = detail, Width = 580, Height = 240 };
        try
        {
            win.Show();
            var copy = FindVisualChildren<Button>(detail).Single(b => Equals(b.Content, "複製全文"));
            Assert.False(copy.IsEnabled);
            var entry = new JobLogEntry { Id = 1, EventId = 203 };
            detail.DataContext = new JobLogEntryViewModel(entry);
            detail.StdErr = new string('X', 12000);
            win.UpdateLayout();
            var scroll = FindVisualChildren<ScrollViewer>(detail).First();
            scroll.ScrollToBottom();
            win.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            Assert.True(copy.IsEnabled && copy.ActualHeight >= 28);
            Assert.True(copy.TranslatePoint(default, detail).Y >= 0);
            var offset = scroll.VerticalOffset;
            detail.DataContext = null;
            detail.StdErr = "";
            detail.DataContext = new JobLogEntryViewModel(entry);
            win.UpdateLayout();
            detail.StdErr = new string('X', 12000);
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(offset, scroll.VerticalOffset);
            detail.DataContext = new JobLogEntryViewModel(new JobLogEntry { Id = 2, EventId = 203 });
            win.UpdateLayout();
            Assert.Equal(0, scroll.VerticalOffset);
        }
        finally { win.Close(); }
    });

    [Theory]
    [InlineData(240)]
    [InlineData(430)]
    [InlineData(900)]
    public void s5_MeasuredTicks_OnSta(int width) => RunOnSta(() =>
    {
        var start = DateTime.UtcNow;
        var chart = new Scheduler.Ui.Controls.TimelineHistogramCanvas
        {
            WindowStartUtc = start, WindowEndUtc = start.AddDays(7)
        };
        chart.Measure(new Size(width, 60));
        chart.Arrange(new Rect(0, 0, width, 60));
        chart.Redraw();
        var ticks = chart.Children.OfType<TextBlock>().ToArray();
        Assert.True(ticks.Length >= 2);
        Assert.Equal(start.ToLocalTime().ToString("MM/dd HH:mm"), ticks.First().Text);
        Assert.Equal(start.AddDays(7).ToLocalTime().ToString("MM/dd HH:mm"), ticks.Last().Text);
        double end = 0;
        foreach (var tick in ticks)
        {
            Assert.Equal(12, tick.FontSize);
            Assert.True(Canvas.GetLeft(tick) >= end);
            end = Canvas.GetLeft(tick) + tick.DesiredSize.Width;
            Assert.True(end <= width + 0.01);
        }
        var theme = new ResourceDictionary { Source = new Uri("/Scheduler.Ui;component/Themes/Light.xaml", UriKind.Relative) };
        Assert.Equal("#FF1976D2", theme["TimelineBarBrush"].ToString());
    });

    [Fact]
    public Task s4_LatestPeriod_OnSta() => RunOnStaAsync(async () =>
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<string>();
        var start = DateTime.UtcNow;
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(async request =>
        {
            requests.Add(request.RequestUri!.Query);
            await gate.Task;
            int hours = requests.Count == 1 ? 24 : 168;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new UpcomingScheduleResponse
                {
                    FromUtc = start, ToUtc = start.AddHours(hours),
                    Items = [new UpcomingOccurrenceDto { JobName = hours.ToString(), FireTimeUtc = start }]
                })
            };
        })) { BaseAddress = new Uri("http://localhost/") });
        var vm = new TimelineViewModel(api);
        var names = new List<string>();
        vm.Rows.CollectionChanged += (_, _) => names.AddRange(vm.Rows.Select(r => r.JobName));
        var pending = vm.RefreshAsync();
        vm.SelectedHorizon = TimelineViewModel.Future6Hours;
        vm.SelectedHorizon = TimelineViewModel.Future7Days;
        gate.SetResult(true);
        await pending;
        Assert.Equal(new[] { "?hours=24", "?hours=168" }, requests);
        Assert.Equal("168", Assert.Single(names));
        Assert.Equal(start.AddDays(7), vm.WindowEndUtc);
        Assert.Contains("1 次", vm.StatusText);
    });

    [Fact]
    public void s3_RestorePoint_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        string? opened = null;
        var vm = new TimelineViewModel(api, openJobAsync: (g, n) => Task.FromResult((opened = g + n) != null));
        var start = DateTime.UtcNow;
        var win = new TimelineWindow(vm, store) { DataContext = null };
        void Reload(int count)
        {
            vm.ApplyResponse(new UpcomingScheduleResponse
            {
                FromUtc = start, ToUtc = start.AddDays(2),
                Items = Enumerable.Range(0, count).Select(i => new UpcomingOccurrenceDto
                {
                    JobGroup = "B", JobName = "Job", FireTimeUtc = start.AddMinutes(i * 15)
                }).Append(new UpcomingOccurrenceDto { JobGroup = "A", JobName = "Job", FireTimeUtc = start }).ToList()
            });
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        void Press(Key key, int index)
        {
            var row = Assert.IsType<ListBoxItem>(Keyboard.FocusedElement);
            row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.Equal(FormattableString.Invariant($"B Job {start.AddMinutes(15 * index).ToLocalTime():yyyy/MM/dd HH:mm:ss}"),
                System.Windows.Automation.AutomationProperties.GetName(row));
        }
        try
        {
            win.Show();
            win.DataContext = vm;
            Reload(96);
            ((ListBoxItem)win.TimelineListBox.ItemContainerGenerator.ContainerFromIndex(1)).Focus();
            Press(Key.End, 95);
            Reload(100);
            Press(Key.Left, 94);
            Reload(10);
            Press(Key.Enter, 9);
            Assert.Equal("BJob", opened);
            win.HorizonComboBox.Focus();
            Reload(20);
            Assert.True(win.HorizonComboBox.IsKeyboardFocusWithin);
        }
        finally { win.Close(); dir.Delete(true); }
    });

    [Fact]
    public void s2_FormNames_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var main = new MainWindow(store, api);
        var cross = new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store);
        var prompt = MainViewModel.CreateGroupRenamePrompt("A", _ => { });
        var job = new AddJobWindow(new AddJobViewModel(null, api, store), store);
        static void Check(UIElement field, string name) =>
            Assert.Equal(name, UIElementAutomationPeer.CreatePeerForElement(field)!.GetName());
        try
        {
            main.Show();
            Check(FindVisualChildren<ComboBox>(main).First(), "狀態");
            Check(cross.TimeRangeComboBox, "期間");
            Check(cross.ResultFilterComboBox, "結果");
            Check(cross.GroupComboBox, "群組");
            cross.NameFilterBox.Text = "abc";
            Check(cross.NameFilterBox, "名稱");
            prompt.Show();
            Check(FindVisualChildren<TextBox>(prompt).Single(), "新群組名稱");
            job.Show();
            AccessKeyManager.ProcessKey(PresentationSource.FromVisual(job), "D", false);
            Assert.True(job.DescriptionInput.IsKeyboardFocused);
            Assert.True(job.DescriptionInput.AcceptsReturn);
            Check(job.DescriptionInput, "描述");
        }
        finally { job.Close(); prompt.Close(); cross.Close(); main.Close(); dir.Delete(true); }
    });

    [Fact]
    public void s1_RemoveSelection_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        var registry = new ConnectionWindows(store);
        var main = registry.Open("http://127.0.0.1:1/");
        store.Update(data => data.Connections.Add(new SavedConnection("http://localhost:2/", "B", "", DateTime.UtcNow)));
        var dialog = new ConnectionDialog(main, registry, true);
        try
        {
            dialog.Show();
            Assert.False(dialog.Remove.IsEnabled);
            for (int left = 1; left >= 0; left--)
            {
                dialog.Saved.SelectedIndex = 0;
                Assert.True(dialog.Remove.IsEnabled);
                dialog.Remove.Focus();
                dialog.Remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(left, dialog.Saved.Items.Count);
                Assert.Null(dialog.Saved.SelectedItem);
                Assert.False(dialog.Remove.IsEnabled);
                Assert.True(left == 0 ? dialog.Cancel.IsFocused : dialog.Saved.IsKeyboardFocusWithin);
                Assert.True(main.IsVisible);
            }
        }
        finally { dialog.Close(); main.Close(); dir.Delete(true); }
    });

    [Theory]
    [InlineData("http://127.0.0.1:2/", " · :1", " · :2")]
    [InlineData("http://localhost:1/", " · 127.0.0.1:1", " · localhost:1")]
    public void r12_Names_OnSta(string url, string firstLabel, string secondLabel) => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        var registry = new ConnectionWindows(store);
        var info = new InstanceInfo(Guid.NewGuid(), "北區", "紫", "北區");
        var a = registry.Open("http://127.0.0.1:1/", verified: info);
        var job = new JobItemViewModel { JobGroup = "財務", JobName = "訂單" };
        var child = new AddJobWindow(new AddJobViewModel(job, a.Connection, store), store);
        var b = registry.Open(url, verified: info);
        var confirm = new DeleteConfirmationWindow("確認刪除", "財務.訂單");
        b.Connection.TrackWindow(confirm, "確認刪除");
        try
        {
            child.Show();
            Assert.StartsWith("北區" + firstLabel + " — ", a.Title);
            Assert.Equal("北區" + firstLabel + " — 財務.訂單 內容", child.Title);
            Assert.Equal("北區" + secondLabel + " — 確認刪除", confirm.Title);
            b.Connection.SetJobsOffline(true);
            Assert.Contains(firstLabel, child.Title);
            b.Connection.SetInstance(new InstanceInfo(Guid.NewGuid(), "南區", "紫", "南區"));
            Assert.StartsWith("北區 — ", child.Title);
            b.Connection.SetInstance(info);
            Assert.Contains(firstLabel, child.Title);
            b.Close();
            Assert.StartsWith("北區 — ", child.Title);
        }
        finally { if (b.IsVisible) b.Close(); child.Close(); a.Close(); dir.Delete(true); }
    });

    [Theory]
    [InlineData("new")]
    [InlineData("duplicate")]
    [InlineData("import")]
    [InlineData("edit")]
    public Task r11_SavedHistory_OnSta(string mode) => RunOnStaAsync(async () =>
    {
        var paths = new List<string>();
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(req =>
        {
            var path = Uri.UnescapeDataString(req.RequestUri!.AbsolutePath);
            paths.Add(path);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = path.EndsWith("output") ? JsonContent.Create(new { StdOut = "ok" }) :
                    JsonContent.Create(new[] { new JobLogEntry { Id = 5, HasOutput = true } })
            });
        })) { BaseAddress = new Uri("http://localhost/") });
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        var job = new JobItemViewModel();
        job.UpdateFromInfo(new JobInfo { JobGroup = "財務", JobName = "訂單" });
        var vm = mode switch
        {
            "edit" => new AddJobViewModel(job, api, store),
            "duplicate" => AddJobViewModel.CreateForDuplicate(job, "副本", api),
            "import" => AddJobViewModel.CreateForImportPreview(new ScheduleRequest(), api, store),
            _ => new AddJobViewModel(null, api, store)
        };
        var window = new AddJobWindow(vm, store);
        try
        {
            vm.JobGroup = "交換";
            vm.JobName = "草稿";
            await vm.LoadLogsAsync();
            Assert.Equal(mode == "edit", vm.ShowHistoryTab);
            if (mode != "edit") Assert.Empty(paths);
            else
            {
                vm.SelectedLog = Assert.Single(vm.Logs);
                Assert.Contains(paths, path => path.EndsWith("/output"));
                Assert.All(paths, path => Assert.Contains("財務/訂單", path));
            }
        }
        finally { window.Close(); dir.Delete(true); }
    });

    [Theory]
    [InlineData(true, "財務")]
    [InlineData(false, "交換")]
    public Task r10_ConfirmTarget_OnSta(bool delete, string group) => RunOnStaAsync(async () =>
    {
        int writes = 0;
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(request =>
        {
            if (request.Method != HttpMethod.Get) writes++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        })) { BaseAddress = new Uri("http://localhost/") });
        await using var vm = new MainViewModel(api);
        vm.ApplyJobsSnapshot(new[] { "財務", "交換" }.Select(g =>
            new JobInfo { JobGroup = g, JobName = "訂單同步", State = "執行中" }).ToArray());
        vm.SelectedJob = vm.Jobs.Single(j => j.JobGroup == group);
        vm.SetSelectedJobs([vm.SelectedJob]);
        string? message = null;
        bool safe = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<DeleteConfirmationWindow>().FirstOrDefault(w => w.IsVisible);
            if (dialog == null) return;
            var no = (Button)dialog.FindName("NoButton");
            message = ((TextBlock)dialog.FindName("Message")).Text;
            safe = no.IsDefault && no.IsCancel && FocusManager.GetFocusedElement(dialog) == no;
            timer.Stop();
            ((System.Windows.Automation.Provider.IInvokeProvider)new ButtonAutomationPeer(no)).Invoke();
        };
        timer.Start();
        try { await (delete ? vm.DeleteJobCommand : vm.EndJobCommand).ExecuteAsync(null); }
        finally { timer.Stop(); }
        Assert.Equal(0, writes);
        Assert.True(safe);
        Assert.Contains(group + ".訂單同步", message);
    });

    [Fact]
    public Task b4a_ClosingDuringProbe_OnSta() => RunOnStaAsync(async () =>
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>();
        var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ => reply.Task))
            { BaseAddress = new Uri("http://localhost:15296/") });
        var vm = new MainViewModel(api);
        var changes = new List<string?>();
        await vm.DisposeAsync();
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        reply.SetException(new HttpRequestException());
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await vm.LoadJobsCommand.ExecuteAsync(null);
        Assert.Empty(changes);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task b4a_ClosedLogsIgnoreLateResponse_OnSta(bool audit) => RunOnStaAsync(async () =>
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>();
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ => reply.Task))
            { BaseAddress = new Uri("http://localhost:15296/") });
        Window window = audit ? new SystemLogViewerWindow(api) : new LogViewerWindow("G", "J", api);
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var grid = (DataGrid)window.FindName("LogsGrid");
        window.Close();
        var before = grid.ItemsSource;
        reply.SetResult(new HttpResponseMessage { Content = JsonContent.Create(new[] { new { Id = 1 } }) });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Same(before, grid.ItemsSource);
    });

    [Fact]
    public Task b5a_WindowLifetime_OnSta() => RunOnStaAsync(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("Quartz-B5-");
        var store = new UiSettingsStore(Path.Combine(folder.FullName, "settings.json"));
        var report = Path.Combine(AppContext.BaseDirectory, "b5-results.txt");
        var refs = new List<WeakReference>();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        async Task Cycle()
        {
            var api = new SchedulerApiService(new HttpClient(new PreviewHandler(req =>
                Task.FromResult(new HttpResponseMessage
                {
                    Content = req.RequestUri!.AbsolutePath.EndsWith("/jobs")
                        ? JsonContent.Create(Array.Empty<JobInfo>()) : JsonContent.Create(new { ProcessId = 1 })
                }))) { BaseAddress = new Uri("http://localhost:15296/") });
            var main = new MainWindow(store, api) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            var timeline = new TimelineWindow(new TimelineViewModel(api), store)
                { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
            refs.Add(new WeakReference(main));
            refs.Add(new WeakReference(timeline));
            try
            {
                main.Show();
                timeline.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            finally { timeline.Close(); main.Close(); }
        }

        async Task<int> Measure(int count)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            File.AppendAllText(report, $"{count}: {Sample(process)} alive={refs.Count(r => r.IsAlive)}{Environment.NewLine}");
            return process.HandleCount;
        }

        try
        {
            File.WriteAllText(report, "");
            for (int i = 0; i < 5; i++) await Cycle();
            int baseline = await Measure(0);
            for (int i = 1; i <= 200; i++)
            {
                await Cycle();
                if (i % 50 == 0) await Measure(i);
            }
            Assert.True(await Measure(200) < baseline + 80, File.ReadAllText(report));
            Assert.True(refs.Count(r => r.IsAlive) <= 4, File.ReadAllText(report));
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task b5b_ActionDisposesResponse(bool success)
    {
        using var content = new StringContent("test");
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
            Task.FromResult(new HttpResponseMessage(success ? System.Net.HttpStatusCode.OK :
                System.Net.HttpStatusCode.BadRequest) { Content = content })))
            { BaseAddress = new Uri("http://localhost:15296/") });
        if (success) await api.TriggerJobAsync("G", "J");
        else Assert.NotNull(await Record.ExceptionAsync(() => api.TriggerJobAsync("G", "J")));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => content.ReadAsStringAsync());
    }

    [Fact]
    public void b7_SettingsIsolated_OnSta()
    {
        var real = UiSettingsStore.GetDefaultFilePath();
        string? Hash() => File.Exists(real)
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(real))) : null;
        var before = Hash();
        RunOnSta(() =>
        {
            Assert.NotEqual(real, UiSettingsStore.Default.FilePath, StringComparer.OrdinalIgnoreCase);
            var window = new BatchResultWindow("B7", "B7", Array.Empty<string>());
            window.Close();
            UiSettingsStore.Default.Update(data => data.ShowAdvancedSettings = false);
            Assert.True(File.Exists(UiSettingsStore.Default.FilePath));
        });
        Assert.Equal(before, Hash());
    }

    [Fact]
    public Task r9_EndpointRecovery_OnSta() => RunOnStaAsync(async () =>
    {
        bool stopped = false, listFailed = false;
        int writes = 0;
        JobInfo[] jobs = [new() { JobGroup = "G", JobName = "A", State = "執行中" },
            new() { JobGroup = "G", JobName = "B", State = "已停用" }];
        MainViewModel Open(int port)
        {
            var api = new SchedulerApiService(new HttpClient(new PreviewHandler(req =>
            {
                if (req.Method != HttpMethod.Get) writes++;
                var list = req.RequestUri!.AbsolutePath.EndsWith("/jobs");
                if (port == 5296 && (stopped || (list && listFailed))) throw new HttpRequestException();
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = list ? JsonContent.Create(jobs) : JsonContent.Create(new { ProcessId = 1 })
                });
            })) { BaseAddress = new Uri($"http://localhost:{port}/") });
            return new MainViewModel(api);
        }
        await using var a = Open(5296);
        await using var b = Open(5297);
        foreach (var vm in new[] { a, b })
        {
            await vm.LoadJobsCommand.ExecuteAsync(null);
            vm.SelectedJob = vm.Jobs[0];
            vm.SetSelectedJobs(vm.Jobs.ToArray());
            Assert.True(vm.EndJobCommand.CanExecute(null));
        }
        stopped = true;
        for (int i = 0; i < 3; i++) await a.LoadJobsCommand.ExecuteAsync(null);
        Assert.False(a.IsConnected);
        Assert.True(b.EndJobCommand.CanExecute(null));
        foreach (var cmd in new[] { a.RunJobCommand, a.EndJobCommand, a.EnableJobCommand, a.DisableJobCommand, a.DeleteJobCommand })
        {
            Assert.False(cmd.CanExecute(null));
            await cmd.ExecuteAsync(null);
        }
        stopped = false;
        listFailed = true;
        await a.LoadJobsCommand.ExecuteAsync(null);
        Assert.False(a.DeleteJobCommand.CanExecute(null));
        jobs = [jobs[0]];
        listFailed = false;
        await a.LoadJobsCommand.ExecuteAsync(null);
        Assert.Single(a.SelectedJobs);
        Assert.True(a.EndJobCommand.CanExecute(null));
        Assert.False(a.EnableJobCommand.CanExecute(null));
        Assert.Equal(0, writes);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task r7_FirstRefresh_OnSta(int count) => RunOnStaAsync(async () =>
    {
        var time = new DateTime(2030, 1, 1, 9, 0, 0);
        JobInfo Snapshot() => new()
        {
            JobGroup = "G", JobName = "N", State = "就緒",
            Triggers = Enumerable.Range(1, count).Select(i => new TriggerDto
            {
                TriggerName = i.ToString(), PreviousFireTime = time, NextFireTime = time.Date.AddDays(1)
            }).ToList()
        };
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(req =>
        {
            if (req.Method == HttpMethod.Post) time = time.AddMinutes(1);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = req.RequestUri!.AbsolutePath.EndsWith("/jobs") ? JsonContent.Create(new[] { Snapshot() }) : JsonContent.Create(new { ProcessId = 1 })
            });
        })) { BaseAddress = new Uri("http://localhost/") });
        await using var vm = new MainViewModel(api);
        vm.ApplyJobsSnapshot([Snapshot()]);
        var row = Assert.Single(vm.Jobs);
        vm.SelectedJob = row;
        vm.SetSelectedJobs([row]);
        var first = row.Triggers[0];
        await vm.RunJobCommand.ExecuteAsync(null);
        Assert.Equal(1, time.Minute);
        Assert.Same(row, vm.SelectedJob);
        Assert.Same(first, row.Triggers[0]);
        Assert.Equal(time, row.PreviousFireTime);
        Assert.All(row.Triggers, trigger => Assert.Equal(time, trigger.PreviousFireTime));
    });

    [Theory]
    [InlineData("identity")]
    [InlineData("address")]
    [InlineData("dates")]
    public Task r6_CorrectField_OnSta(string field) => RunOnStaAsync(async () =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "prefs.json"));
        int calls = 0;
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        })) { BaseAddress = new Uri("http://localhost/") });
        api.SetInstance(new InstanceInfo(Guid.NewGuid(), "A", "藍", "A"));
        var main = new MainWindow(store, api);
        var dialog = new ConnectionDialog(main, new ConnectionWindows(store), false);
        var status = new SystemStatusWindow(new SystemStatusViewModel(api, new FakeStaStartupService()), store);
        var history = new ExecutionHistoryViewModel(api) { SelectedTimeRange = LogTimeRangeHelper.CustomRange };
        var cross = new ExecutionHistoryWindow(history, store);
        try
        {
            int before = calls;
            if (field == "identity")
            {
                status.IdentityName.Text = new string('a', 41);
                await status.ApplyIdentityAsync();
                status.IdentityName.Text += "b";
                Assert.Contains("40", status.IdentityError.Text);
                status.IdentityName.Text = "北區報表";
                Assert.Empty(status.IdentityError.Text);
            }
            else if (field == "address")
            {
                dialog.Address.Text = "bad";
                dialog.Connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Address.Text = "bad2";
                Assert.NotEmpty(dialog.ErrorText.Text);
                dialog.Address.Text = "http://localhost:5296/";
                Assert.Empty(dialog.ErrorText.Text);
            }
            else
            {
                history.CustomFromDate = DateTime.Today.AddDays(2);
                await history.SearchAsync();
                history.CustomFromDate = DateTime.Today.AddDays(1);
                Assert.Contains("晚於", history.StatusText);
                history.CustomFromDate = DateTime.Today;
                Assert.DoesNotContain("晚於", history.StatusText);
            }
            Assert.Equal(before, calls);
        }
        finally { cross.Close(); status.Close(); dialog.Close(); main.Close(); dir.Delete(true); }
    });

    [Theory]
    [InlineData("single")]
    [InlineData("audit")]
    [InlineData("cross")]
    [InlineData("editor")]
    public Task r5_KeepEvent_OnSta(string mode) => RunOnStaAsync(async () =>
    {
        bool offline = false;
        int[] ids = [1, 2];
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
        {
            if (offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(ids.Select(id =>
                new { Id = id, EventId = 203, JobGroup = "G", JobName = "N" })) });
        })) { BaseAddress = new Uri("http://localhost/") });
        var folder = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(folder.FullName, "prefs.json"));
        var job = new JobItemViewModel();
        job.UpdateFromInfo(new JobInfo { JobGroup = "G", JobName = "N" });
        Window window = mode switch
        {
            "audit" => new SystemLogViewerWindow(api, store),
            "single" => new LogViewerWindow("G", "N", api, store),
            "cross" => new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store),
            _ => new AddJobWindow(new AddJobViewModel(job, api, store), store)
        };
        var grid = (DataGrid)window.FindName(mode switch
        {
            "cross" => "ExecutionLogsGrid", "editor" => "HistoryLogsGrid", _ => "LogsGrid"
        });
        async Task Reload()
        {
            if (mode == "cross") await ((ExecutionHistoryViewModel)window.DataContext).SearchAsync();
            else if (mode == "editor") await ((AddJobViewModel)window.DataContext).LoadLogsAsync();
            else await (Task)window.GetType().GetMethod(mode == "audit" ? "LoadAuditLogsAsync" : "LoadLogsAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null)!;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Reload();
            grid.SelectedIndex = 0;
            var selected = grid.SelectedItem;
            Assert.NotNull(selected);
            offline = true;
            await Reload();
            Assert.Equal(2, grid.Items.Count);
            Assert.Same(selected, grid.SelectedItem);
            offline = false;
            ids = [2, 1];
            await Reload();
            Assert.Equal(1, grid.SelectedIndex);
            ids = [];
            await Reload();
            Assert.Empty(grid.Items);
            Assert.Null(grid.SelectedItem);
        }
        finally { window.Close(); folder.Delete(true); }
    });

    [Fact]
    public Task r4_CheckedRows_OnSta() => RunOnStaAsync(async () =>
    {
        bool offline = true;
        var sent = new List<string>();
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(async request =>
        {
            if (offline) throw new HttpRequestException();
            var dry = request.RequestUri!.Query.Contains("dryRun=true");
            var items = (await request.Content!.ReadFromJsonAsync<JobExportPackage>())!.Jobs;
            var result = new JobImportResult { DryRun = dry };
            foreach (var item in items)
            {
                if (!dry) sent.Add(item.JobName);
                var action = item.JobName switch { "ok" => "新增", "skip" => "略過", _ => "未知" };
                result.Details.Add(new JobImportDetail { JobKey = $"G/{item.JobName}", Action = action });
            }
            return new HttpResponseMessage { Content = JsonContent.Create(result) };
        })) { BaseAddress = new Uri("http://localhost/") });
        var vm = new JsonImportViewModel(new JobExportPackage
        {
            Jobs = new[] { "bad", "skip", "ok" }.Select(n => new JobExportItem { JobName = n, JobGroup = "G" }).ToList()
        }, api);
        var folder = Directory.CreateTempSubdirectory();
        var window = new JsonImportWindow(vm, new UiSettingsStore(Path.Combine(folder.FullName, "prefs.json")));
        try
        {
            Assert.False(vm.ExecuteImportCommand.CanExecute(null));
            await vm.RefreshPreviewAsync();
            Assert.False(vm.ExecuteImportCommand.CanExecute(null));
            offline = false;
            await vm.RefreshPreviewAsync();
            Assert.True(vm.ExecuteImportCommand.CanExecute(null));
            api.SetJobsOffline(true);
            await vm.ExecuteImportCommand.ExecuteAsync(null);
            Assert.Empty(sent);
            api.SetJobsOffline(false);
            await vm.CurrentPreview;
            await vm.ExecuteImportCommand.ExecuteAsync(null);
            Assert.Equal("ok", Assert.Single(sent));
            Assert.Equal("ok", Assert.Single(vm.ImportedItemsSnapshot).JobName);
            Assert.Equal(1, vm.FinalResult!.SkippedCount);
        }
        finally { window.Close(); folder.Delete(true); }
    });

    [Fact]
    public Task r3_RunningOnly_OnSta() => RunOnStaAsync(async () =>
    {
        var jobs = new[]
        {
            new JobInfo { JobGroup = "G", JobName = "Ready", State = "就緒" },
            new JobInfo { JobGroup = "G", JobName = "Disabled", State = "已停用" },
            new JobInfo { JobGroup = "G", JobName = "Run", State = "執行中" },
            new JobInfo { JobGroup = "G", JobName = "Done", State = "執行中" }
        };
        var writes = new List<string>();
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(req =>
        {
            if (req.Method != HttpMethod.Get) writes.Add(req.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = req.RequestUri!.AbsolutePath.Contains("health") ? JsonContent.Create(new { }) : JsonContent.Create(jobs)
            });
        })) { BaseAddress = new Uri("http://localhost/") });
        await using var vm = new MainViewModel(api);
        vm.ApplyJobsSnapshot(jobs);
        vm.SelectedJob = vm.Jobs.First(j => j.JobName == "Ready");
        Assert.False(vm.EndJobCommand.CanExecute(null));
        vm.SetSelectedJobs(vm.Jobs.Where(j => j.State != "執行中").ToArray());
        Assert.False(vm.EndJobCommand.CanExecute(null));
        vm.SetSelectedJobs(vm.Jobs.ToArray());
        Assert.True(vm.EndJobCommand.CanExecute(null));
        string? prompt = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            foreach (var w in Application.Current.Windows.Cast<Window>().Where(w => w.IsVisible).ToArray())
            {
                if (w is DeleteConfirmationWindow confirm)
                {
                    prompt = ((TextBlock)confirm.FindName("Message")).Text;
                    jobs[3].State = "就緒";
                    confirm.DialogResult = true;
                }
                if (w is BatchResultWindow) w.Close();
            }
        };
        timer.Start();
        try { await vm.EndJobCommand.ExecuteAsync(null); }
        finally { timer.Stop(); }
        Assert.Contains("G.Run", prompt);
        Assert.DoesNotContain("Ready", prompt);
        Assert.Contains("Run", Assert.Single(writes));
    });

    [Theory]
    [InlineData("0 0/15 * * * ?")]
    [InlineData("0 0 6,18 * * ?")]
    [InlineData("0 20 * * * ?")]
    [InlineData("0 0/15 8-17 * * ?")]
    [InlineData("0 0 1,5,9,13,17 * * ?")]
    [InlineData("0/10 * * * * ?")]
    [InlineData("0 0 6 1 JAN-MAR ?")]
    [InlineData("0 0 6 1 JAN-MAR,JUN ?")]
    [InlineData("0 0 6 ? JAN MON-WED,FRI")]
    [InlineData("0 0 6 ? * SAT-MON 2030")]
    public void r2_CustomBoundary_OnSta(string cron) => RunOnSta(() =>
    {
        var vm = new EditTriggerViewModel(new TriggerDto { CronExpression = cron });
        var window = new EditTriggerWindow(vm);
        try
        {
            window.Show();
            Assert.Null(vm.ValidateInput());
            Assert.Equal(cron, vm.ToDto().CronExpression);
            Assert.Null(vm.ToDto().StartAt);
            vm.StartAtDate = new DateTime(2030, 1, 7);
            vm.StartAtTimeString = "09:20:00";
            var dto = vm.ToDto();
            Assert.Equal(cron, dto.CronExpression);
            Assert.False(((RadioButton)window.FindName("DailyRadio")).IsEnabled);
            if (cron == "0 0/15 * * * ?")
            {
                var rule = new Quartz.CronExpression(dto.CronExpression!);
                var start = dto.StartAt!.Value;
                var first = rule.GetNextValidTimeAfter(start);
                Assert.Equal(start.AddMinutes(10), first);
                Assert.Equal(start.AddMinutes(25), rule.GetNextValidTimeAfter(first!.Value));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("17 30 9 * * ?", false)]
    [InlineData("17 30 9 ? * MON-FRI", true)]
    [InlineData("17 30 9 15 * ?", false)]
    [InlineData("17 30 9 ? * MON#2", true)]
    public void r1_CronClock_OnSta(string cron, bool bounded) => RunOnSta(() =>
    {
        var dto = new TriggerDto { CronExpression = cron, StartAt = bounded ? new DateTimeOffset(DateTime.Today.AddHours(6)) : null };
        var vm = new EditTriggerViewModel(dto);
        var window = new EditTriggerWindow(vm);
        try
        {
            Assert.Equal("09:30:17", vm.StartAtTimeString);
            if (vm.IsMonthly) vm.MonthsList[0].IsSelected = false;
            if (vm.IsWeekly) vm.WeekFri = false;
            Assert.StartsWith("17 30 9 ", vm.ToDto().CronExpression);
            Assert.Equal(dto.StartAt, vm.ToDto().StartAt);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task r1_PreviewVersion_OnSta() => RunOnStaAsync(async () =>
    {
        var delay = new TaskCompletionSource<bool>();
        TriggerDto? sent = null;
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(async request =>
        {
            sent = (await request.Content!.ReadFromJsonAsync<TriggerPreviewRequest>())!.Trigger;
            await delay.Task;
            var cron = new Quartz.CronExpression(sent.CronExpression!);
            var result = new TriggerPreviewResponse();
            var cursor = new DateTimeOffset(DateTime.Today);
            for (int i = 0; i < 10; i++)
            {
                cursor = cron.GetNextValidTimeAfter(cursor)!.Value;
                result.NextFireTimesLocal.Add(cursor.LocalDateTime);
            }
            return new HttpResponseMessage { Content = JsonContent.Create(result) };
        })) { BaseAddress = new Uri("http://localhost/") });
        var vm = new EditTriggerViewModel(new TriggerDto { CronExpression = "0 30 9 ? * MON-FRI" }, api);
        var window = new EditTriggerWindow(vm);
        try
        {
            vm.PreviewTimes.Add("old");
            var pending = vm.PreviewCommand.ExecuteAsync(null);
            vm.WeekFri = false;
            bool cleared = vm.PreviewTimes.Count == 0;
            delay.SetResult(true);
            await pending;
            Assert.True(cleared);
            Assert.Empty(vm.PreviewTimes);
            await vm.PreviewCommand.ExecuteAsync(null);
            Assert.Equal("0 30 9 ? * MON,TUE,WED,THU", sent!.CronExpression);
            Assert.Equal(vm.ToDto().CronExpression, sent.CronExpression);
            Assert.Null(sent.StartAt);
            Assert.Equal(10, vm.PreviewTimes.Count);
            Assert.All(vm.PreviewTimes, s =>
            {
                Assert.EndsWith("09:30:00", s);
                Assert.InRange((int)DateTime.Parse(s).DayOfWeek, 1, 4);
            });
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("Daily", "於每天的 07:30")]
    [InlineData("Weekly", "每個星期的 星期一 的 07:30")]
    [InlineData("Monthly", "於 每個月 的 第 15 天 的 07:30")]
    public void w3_EditorSummary_OnSta(string mode, string expected) => RunOnSta(() =>
    {
        var vm = new EditTriggerViewModel(null)
        {
            IsOneTime = false, IsDaily = mode == "Daily", IsWeekly = mode == "Weekly",
            IsMonthly = mode == "Monthly", WeekMon = true, MonthlyDaysText = "15",
            StartAtDate = new DateTime(2030, 1, 7), StartAtTimeString = "07:30:00"
        };
        var window = new EditTriggerWindow(vm);
        try { Assert.Equal($"從 2030/01/07 開始，{expected}", vm.ToDto().HumanDescription); }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("0 0 9 1/3 * ?", "0 0 9 * * ?")]
    [InlineData("0 0 9 ? * *", "0 0 9 ? * *")]
    public void w1_DailyRoundTrip_OnSta(string cron, string expected) => RunOnSta(() =>
    {
        var vm = new EditTriggerViewModel(new TriggerDto
        {
            CronExpression = cron, StartAt = new DateTimeOffset(DateTime.Today.AddHours(9))
        });
        var window = new EditTriggerWindow(vm);
        try { Assert.Equal(expected, vm.ToDto().CronExpression); }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("MON-FRI", "12345")]
    [InlineData("2-6", "12345")]
    [InlineData("MON-WED,FRI", "1235")]
    [InlineData("sAt-SuN", "06")]
    public void w1_EditorRoundTrip_OnSta(string field, string expected) => RunOnSta(() =>
    {
        var cron = $"0 30 7 ? * {field}";
        var vm = new EditTriggerViewModel(new TriggerDto { CronExpression = cron });
        var window = new EditTriggerWindow(vm);
        try
        {
            Assert.True(vm.IsWeekly);
            var checks = new[] { vm.WeekSun, vm.WeekMon, vm.WeekTue, vm.WeekWed, vm.WeekThu, vm.WeekFri, vm.WeekSat };
            Assert.Equal(expected, string.Concat(Enumerable.Range(0, 7).Where(i => checks[i])));
            Assert.Equal(cron, vm.ToDto().CronExpression);
            vm.WeekSun = !vm.WeekSun;
            Assert.NotEqual(cron, vm.ToDto().CronExpression);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("0930", "09:30:00")]
    [InlineData("9:30", "09:30:00")]
    [InlineData("上午 9:30", "09:30:00")]
    [InlineData("下午 2:05", "14:05:00")]
    [InlineData("2:05:45 PM", "14:05:45")]
    [InlineData("235959", "23:59:59")]
    [InlineData("上午 12:00", "00:00:00")]
    [InlineData("下午 12:00", "12:00:00")]
    public void u22_TimePicker_OnSta(string input, string expected) => RunOnSta(() =>
    {
        var picker = new Scheduler.Ui.Controls.TimePickerControl();
        var box = (TextBox)picker.FindName("TimeTextBox");
        box.Text = input;
        box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Assert.True(picker.IsValid);
        Assert.Equal(expected, picker.Time);
        Assert.Equal(expected, box.Text);
    });

    [Fact]
    public void u22_LogSorting_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "settings.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var views = new (Window Window, string Grid, string Member)[]
        {
            (new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store), "ExecutionLogsGrid", "FireTimeUtc"),
            (new AddJobWindow(new AddJobViewModel(null, api, store), store), "HistoryLogsGrid", "FireTimeUtc"),
            (new LogViewerWindow("G", "N", api, store), "LogsGrid", "FireTimeUtc"),
            (new SystemLogViewerWindow(api, store), "LogsGrid", "EventTimeUtc")
        };
        try
        {
            var midnight = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Local);
            var ordered = new[] { midnight.AddMonths(-1).AddSeconds(-1), midnight.AddMonths(-1),
                midnight.AddDays(-1), midnight.AddSeconds(-1), midnight, midnight.AddDays(1) }
                .Select(d => d.ToUniversalTime()).ToArray();
            foreach (var (window, name, member) in views)
            {
                var grid = (DataGrid)window.FindName(name);
                var column = Assert.Single(grid.Columns.OfType<DataGridTextColumn>(),
                    c => c.Binding is System.Windows.Data.Binding { Path.Path: "EventTime" });
                Assert.Equal("Original." + member, column.SortMemberPath);
                var rows = ordered.Reverse().Select(utc =>
                {
                    var log = new JobLogEntry { FireTimeUtc = utc };
                    return window switch
                    {
                        SystemLogViewerWindow => (object)new SystemLogEntryViewModel(new AuditLogEntry { EventTimeUtc = utc }),
                        ExecutionHistoryWindow => new CrossJobLogEntryViewModel(log),
                        _ => new JobLogEntryViewModel(log)
                    };
                }).ToList();
                var view = new System.Windows.Data.ListCollectionView(rows);
                view.SortDescriptions.Add(new SortDescription(column.SortMemberPath, ListSortDirection.Ascending));
                Assert.Equal(rows.AsEnumerable().Reverse(), view.Cast<object>());
            }
        }
        finally
        {
            foreach (var item in views) item.Window.Close();
            dir.Delete(true);
        }
    });

    [Fact]
    public void u18_NearestAndDensePoints_OnSta() => RunOnSta(() =>
    {
        var start = DateTime.UtcNow;
        var canvas = new Scheduler.Ui.Controls.TimelineRowCanvas
        {
            WindowStartUtc = start, WindowEndUtc = start.AddDays(1),
            Occurrences = Enumerable.Range(0, 96).Select(i =>
                new UpcomingOccurrenceDto { FireTimeUtc = start.AddMinutes(15 * i) }).ToArray()
        };
        canvas.Arrange(new Rect(0, 0, 192, 28));
        canvas.UpdateLayout();
        for (int i = 0; i < 96; i++) Assert.Equal(i, canvas.Nearest(2 * i));
        canvas.Arrange(new Rect(0, 0, 1920, 28));
        canvas.UpdateLayout();
        Assert.Equal(0, canvas.Nearest(10));
        Assert.Equal(1, canvas.Nearest(10.01));
        Assert.Equal(95, canvas.Nearest(1912));
        Assert.Equal(-1, canvas.Nearest(1912.01));
        canvas.Arrange(new Rect(0, 0, 3840, 28));
        canvas.UpdateLayout();
        Assert.Equal(-1, canvas.Nearest(20));
    });

    [Fact]
    public void u18_KeyboardAndAutomation_OnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        string? opened = null;
        var vm = new TimelineViewModel(api, openJobAsync: (group, name) =>
        {
            opened = group + "." + name;
            return Task.FromResult(true);
        });
        var start = DateTime.UtcNow;
        vm.ApplyResponse(new UpcomingScheduleResponse
        {
            FromUtc = start, ToUtc = start.AddDays(1),
            Items = Enumerable.Range(0, 96).Reverse().Select(i => new UpcomingOccurrenceDto
            {
                JobGroup = "維運", JobName = "健康檢查", FireTimeUtc = start.AddMinutes(i * 15)
            }).ToList()
        });
        var win = new TimelineWindow(vm, new UiSettingsStore(Path.Combine(dir.FullName, "settings.json"))) { DataContext = null };
        try
        {
            win.Show();
            win.DataContext = vm;
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = FindVisualChildren<ListBoxItem>((ListBox)win.FindName("TimelineListBox")).Single();
            row.Focus();
            void Press(Key key, int index)
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row), 0, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                row.RaiseEvent(args);
                Assert.True(args.Handled);
                Assert.Equal(FormattableString.Invariant($"維運 健康檢查 {start.AddMinutes(15 * index).ToLocalTime():yyyy/MM/dd HH:mm:ss}"),
                    System.Windows.Automation.AutomationProperties.GetName(row));
            }
            Press(Key.Home, 0);
            Press(Key.Left, 0);
            Press(Key.Right, 1);
            Press(Key.End, 95);
            Press(Key.Right, 95);
            Press(Key.Left, 94);
            Press(Key.Enter, 94);
            Assert.Equal("維運.健康檢查", opened);
        }
        finally
        {
            win.Close();
            dir.Delete(true);
        }
    });

    [Fact]
    public void n5_WindowIdentity_UpdatesMainAndChildOnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
        using var api = new SchedulerApiService("http://127.0.0.1:1/");
        var main = new MainWindow(store, api);
        var child = new AddJobWindow(new AddJobViewModel(null, api, store), store);
        try
        {
            main.Show();
            child.Show();
            Assert.StartsWith("1 · 127.0.0.1 — ", main.Title);
            api.SetInstance(new InstanceInfo(Guid.NewGuid(), "報表", "紅", "報表"));
            Assert.Equal("報表", main.InstanceLabel.Text);
            foreach (var window in new Window[] { main, child })
            {
                Assert.StartsWith("報表 — ", window.Title);
                Assert.NotNull(window.TaskbarItemInfo.Overlay);
            }
            api.SetInstance(null);
            Assert.Null(main.TaskbarItemInfo.Overlay);
            Assert.StartsWith("1 · 127.0.0.1 — ", child.Title);
        }
        finally { child.Close(); main.Close(); dir.Delete(true); }
    });

    [Fact]
    public Task n6_IdentityEditor_PreservesInputAndAppliesResponseOnSta() => RunOnStaAsync(async () =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
        var id = Guid.NewGuid();
        bool fail = true;
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(request =>
            Task.FromResult(fail ? new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                : new HttpResponseMessage { Content = JsonContent.Create(new InstanceInfo(id,"報表","紫","報表")) })))
            { BaseAddress = new Uri("http://127.0.0.1:1/") });
        api.SetInstance(new InstanceInfo(id, "", "藍", "測試"));
        var status = new SystemStatusWindow(new SystemStatusViewModel(api, new FakeStaStartupService()), store);
        try
        {
            Assert.Equal(6, status.IdentityColor.Items.Count);
            status.IdentityName.Text = new string('字', 41);
            await status.ApplyIdentityAsync();
            Assert.Contains("40", status.IdentityError.Text);
            status.IdentityName.Text = " 報表 ";
            status.IdentityColor.SelectedValue = "紫";
            await status.ApplyIdentityAsync();
            Assert.Equal(" 報表 ", status.IdentityName.Text);
            Assert.StartsWith("測試 — ", status.Title);
            fail = false;
            await status.ApplyIdentityAsync();
            Assert.Equal("報表", status.IdentityName.Text);
            Assert.StartsWith("報表 — ", status.Title);
            Assert.Equal("紫", api.Instance!.AccentColor);
        }
        finally { status.Close(); dir.Delete(true); }
    });

    [Fact]
    public void n7_Arguments_RequireHttpUrl()
    {
        Assert.Equal("http://localhost:5297/", ConnectionWindows.FromArguments(["--api", "HTTP://LOCALHOST:5297"]));
        Assert.Null(ConnectionWindows.FromArguments(["--api"]));
        Assert.Null(ConnectionWindows.FromArguments(["--api", "invalid"]));
        Assert.Null(ConnectionWindows.FromArguments([]));
    }

    [Fact]
    public void n7_Connections_PersistReuseAndRouteChildrenOnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
        var registry = new ConnectionWindows(store);
        var first = registry.Open("http://127.0.0.1:1");
        var second = registry.Open("http://127.0.0.1:2/", first);
        int closed = 0;
        registry.LastClosed += () => closed++;
        try
        {
            Assert.Same(second, registry.Open("http://127.0.0.1:2", first));
            Assert.NotSame(first.Connection, second.Connection);
            Assert.False(second.Connection.IsDefaultConnection);
            second.Connection.SetInstance(new InstanceInfo(Guid.NewGuid(), "報表", "紫", "報表"));
            var saved = new UiSettingsStore(store.FilePath).Load().Connections;
            Assert.Equal(2, saved.Count);
            Assert.Contains(saved, c => c.Name == "報表" && c.Color == "紫" && c.LastUsedUtc != default);
            var child = new AddJobWindow(new AddJobViewModel(null, second.Connection, store), store);
            child.Show();
            Assert.Same(second, child.Owner);
            Assert.Same(second.Connection, ((AddJobViewModel)child.DataContext).ApiService);
            Assert.StartsWith("報表 — ", child.Title);
            child.Close();
            foreach (bool manage in new[] { true, false })
            {
                var dialog = new ConnectionDialog(second, registry, manage);
                Assert.StartsWith("報表 — ", dialog.Title);
                Assert.Same(second, dialog.Owner);
                dialog.Close();
            }
            registry.Remove(first.Connection.BaseUrl);
            Assert.Single(registry.List());
        }
        finally
        {
            first.Close();
            second.Close();
            dir.Delete(true);
        }
        Assert.Equal(1, closed);
    });

    [Fact]
    public void n7_OfflineCache_ReopensWithLastApiIdentityOnSta() => RunOnSta(() =>
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new UiSettingsStore(Path.Combine(dir.FullName, "ui-settings.json"));
            var registry = new ConnectionWindows(store);
            const string url = "http://127.0.0.1:1/";
            var window = registry.Open(url);
            window.Connection.SetInstance(new InstanceInfo(Guid.NewGuid(), "", "青灰", "彙整"));
            window.Close();
            var reopened = new ConnectionWindows(store).Open(url);
            try
            {
                Assert.StartsWith("彙整 — ", reopened.Title);
                Assert.Equal("青灰", reopened.Connection.Instance!.AccentColor);
                Assert.Equal(Guid.Empty, reopened.Connection.Instance.InstanceId);
                reopened.Connection.SetInstance(new InstanceInfo(Guid.NewGuid(), "新名稱", "紅", "新名稱"));
                Assert.Equal("新名稱", Assert.Single(registry.List()).Name);
            }
            finally { reopened.Close(); }
        }
        finally { dir.Delete(true); }
    });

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
                    app.ApplyTheme(Wpf.Ui.Appearance.ApplicationTheme.Light);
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

    internal static Task RunOnStaAsync(Func<Task> action)
    {
        return StaDispatcher.Value.InvokeAsync(action).Task.Unwrap();
    }

    internal static void RunOnSta(Action action)
    {
        StaDispatcher.Value.Invoke(action);
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u21_BatchReasonsGroupOnceAndFailuresStayFirst_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            string key = "G/" + new string('長', 120);
            var result = new JobImportResult { SkippedCount = 9, FailedCount = 2 };
            for (int i = 1; i <= 9; i++)
                result.Details.Add(new JobImportDetail { JobKey = $"G/J{i}", Action = "略過", Message = "排程已存在。" });
            foreach (string name in new[] { key, "G/Bad" })
                result.Details.Add(new JobImportDetail { JobKey = name, Action = "驗證失敗", Message = "原始原因" });
            var window = JsonImportWindow.CreateResultDialog(result);
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 660, 440), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var list = (ListBox)window.FindName("ResultList");
                var lines = list.Items.Cast<string>().ToArray();
                Assert.Equal(result.SkippedCount + result.FailedCount, lines.Length);
                Assert.Equal($"{key}：驗證失敗（原始原因）", lines[0]);
                Assert.Equal("G/Bad：驗證失敗（原始原因）", lines[1]);
                Assert.Single(lines, line => line.Contains("排程已存在。"));
                for (int i = 1; i <= 9; i++) Assert.EndsWith($"G/J{i}", lines[i + 1]);
                var text = Assert.Single(FindVisualChildren<TextBox>(list), box => box.Text == lines[0]);
                Assert.True(text.IsReadOnly && text.LineCount > 1);
                text.SelectAll();
                Assert.Equal(lines[0], text.SelectedText);
                Assert.Contains(FindVisualChildren<Button>(window), b => b.IsCancel);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u20_XmlPreviewChangesPrimaryActionUntilSourceChanges_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var path = Path.Combine(directory.FullName, "Demo.xml");
            File.WriteAllText(path, "<Task/>");
            var response = new TaskCompletionSource<HttpResponseMessage>();
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ => response.Task))
                { BaseAddress = new Uri("http://localhost/") });
            var vm = new WindowsImportViewModel(api) { SelectedSourceTabIndex = 1 };
            vm.LocalTasks.Add(new LocalWindowsTaskItemViewModel(new LocalWindowsTaskSummary()));
            vm.XmlFiles.Add(new WindowsXmlFileItemViewModel(path));
            var window = new WindowsImportWindow(vm);
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1280, 880), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var convert = (Wpf.Ui.Controls.Button)window.FindName("ConvertButton");
                var import = (Wpf.Ui.Controls.Button)window.FindName("ImportButton");
                var source = (TabControl)window.FindName("SourceTabs");
                var before = source.ActualHeight;
                Assert.False(import.IsEnabled);
                var pending = vm.ConvertPreviewCommand.ExecuteAsync(null);
                vm.XmlFiles.Clear();
                HttpResponseMessage Demo() => new() { Content = JsonContent.Create(new[]
                {
                    new WindowsTaskConversion { Status = "Full", Request = new ScheduleRequest { JobName = "Demo" } }
                }) };
                response.SetResult(Demo());
                await pending;
                Assert.Empty(vm.PreviewItems);

                vm.XmlFiles.Add(new WindowsXmlFileItemViewModel(path));
                response = new();
                response.SetResult(Demo());
                await vm.ConvertPreviewCommand.ExecuteAsync(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(source.ActualHeight < before, $"{source.ActualHeight} vs {before}");
                Assert.True(import.IsEnabled);
                Assert.Equal(Wpf.Ui.Controls.ControlAppearance.Primary, import.Appearance);
                Assert.NotEqual(import.Appearance, convert.Appearance);
                var preview = (DataGrid)window.FindName("PreviewDataGrid");
                Assert.NotNull(preview.ItemContainerGenerator.ContainerFromIndex(0));
                Assert.Contains(FindVisualChildren<TextBlock>(preview), t => t.Text == "Demo");
                Assert.Contains(FindVisualChildren<TextBlock>(preview), t => t.Text == "無排程 (僅手動)");
                Assert.Contains(FindVisualChildren<ComboBox>(window), c => Equals(c.SelectedItem, "停用"));
                vm.XmlFiles[0] = new WindowsXmlFileItemViewModel("Other.xml");
                Assert.Empty(vm.PreviewItems);
                Assert.False(import.IsEnabled);
                Assert.Equal(Wpf.Ui.Controls.ControlAppearance.Primary, convert.Appearance);
                Assert.NotEqual(import.Appearance, convert.Appearance);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u19_StatusActionsStayWithSectionHeadings_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var vm = new SystemStatusViewModel();
            var window = new SystemStatusWindow(vm, store) { DataContext = null };
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1000, 700), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.DataContext = vm;
                window.UpdateLayout();
                foreach (var (name, title) in new[] { ("BackupNowButton", "資料庫與排程"), ("RegisterStartupButton", "自動啟動") })
                {
                    var button = (Wpf.Ui.Controls.Button)window.FindName(name);
                    var group = Assert.IsType<StackPanel>(button.Parent);
                    var header = Assert.IsType<WrapPanel>(group.Parent);
                    var label = Assert.IsType<TextBlock>(header.Children[0]);
                    Assert.Equal(title, label.Text);
                    Assert.True(group.TranslatePoint(new Point(), header).X >= label.ActualWidth);
                    Assert.Equal(8, button.Margin.Right);
                    foreach (var action in group.Children.Cast<Wpf.Ui.Controls.Button>())
                    {
                        Assert.False(action.IsDefault);
                        Assert.NotEqual(Wpf.Ui.Controls.ControlAppearance.Primary, action.Appearance);
                    }
                    header.Width = group.DesiredSize.Width;
                    window.UpdateLayout();
                    Assert.True(group.TranslatePoint(new Point(), header).Y >= label.ActualHeight - 1,
                        $"Header {header.RenderSize}, label {label.RenderSize}, actions {group.RenderSize} at {group.TranslatePoint(new Point(), header)}");
                }
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u1_KeyColumnsRemainReadableAndRestoreWidths_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var headers = new[] { "名稱", "群組", "狀態", "下次執行時間", "上次執行結果" };
            var minimum = new double[] { 152, 96, 80, 168, 144 };
            try
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    var window = new MainWindow(store);
                    try
                    {
                        WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1600, 900), area, area);
                        var grid = (DataGrid)window.FindName("JobsDataGrid");
                        window.Show();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        var model = (MainViewModel)window.DataContext;
                        model.ApplyJobsSnapshot(new[]
                        {
                            new JobInfo { JobName = "訂單同步", JobGroup = "資料交換", State = "就緒" },
                            new JobInfo { JobName = "舊版備份", JobGroup = "備份", State = "已停用", LastRunResult = "失敗 (7)" }
                        });
                        window.UpdateLayout();
                        Assert.Equal(headers, grid.Columns.Take(5).Select(c => c.Header));
                        Assert.Equal("描述", grid.Columns.Last().Header);
                        Assert.Equal(pass == 2 ? 0 : 1, grid.FrozenColumnCount);
                        for (int i = 0; i < headers.Length; i++)
                        {
                            Assert.Equal(minimum[i], grid.Columns[i].MinWidth);
                            Assert.True(grid.Columns[i].ActualWidth >= minimum[i]);
                        }
                        foreach (var value in new[] { "訂單同步", "資料交換", "已停用", "失敗 (7)" })
                        {
                            var cell = Assert.Single(FindVisualChildren<TextBlock>(grid), t => t.Text == value);
                            var text = new FormattedText(value, System.Globalization.CultureInfo.CurrentCulture,
                                cell.FlowDirection, new Typeface(cell.FontFamily, cell.FontStyle, cell.FontWeight, cell.FontStretch),
                                cell.FontSize, cell.Foreground, VisualTreeHelper.GetDpi(cell).PixelsPerDip);
                            Assert.True(cell.IsVisible && cell.ActualWidth >= text.Width - 1,
                                $"{pass} {value} {cell.ActualWidth} / {text.Width}");
                        }
                        if (pass == 1)
                        {
                            grid.Columns[0].Width = new DataGridLength(240);
                            grid.Columns[1].DisplayIndex = 0;
                            window.UpdateLayout();
                        }
                        if (pass == 2)
                        {
                            Assert.Equal(240, grid.Columns[0].Width.Value, 0);
                            Assert.Equal(1, grid.Columns[0].DisplayIndex);
                        }
                    }
                    finally { window.Close(); }
                    if (pass == 0)
                        store.Update(data => data.MainWindow.Columns.ForEach(c => c.Width = 22));
                }
            }
            finally { directory.Delete(true); }
        });
    }

    [Theory]
    [InlineData(5296, 1280, 672)]
    [InlineData(5396, 2048, 1104)]
    public async Task u2_SameJobShowsEndpointInBothTitles_OnSta(int port, int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            using var api = new SchedulerApiService($"http://127.0.0.1:{port}/");
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var job = new JobItemViewModel { JobName = "訂單同步", JobGroup = "資料交換" };
            var area = new Rect(0, 0, width, height);
            var prefix = $"{port} · 127.0.0.1 — ";
            var main = new MainWindow(store, api);
            Assert.Equal(api.BaseUrl, ((MainViewModel)main.DataContext).ApiHostName);
            foreach (var window in new Window[]
            {
                new AddJobWindow(new AddJobViewModel(job, api, store), store),
                new EditTriggerWindow(new EditTriggerViewModel(null, api, store)),
                new WindowsImportWindow(new WindowsImportViewModel(api)),
                new JsonImportWindow(new JsonImportViewModel(new JobExportPackage(), api), store),
                new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store),
                new LogViewerWindow(job.JobGroup, job.JobName, api, store),
                new SystemLogViewerWindow(api, store), new TimelineWindow(new TimelineViewModel(api), store),
                new SystemStatusWindow(new SystemStatusViewModel(api, new FakeStaStartupService(), @"C:\Demo\Scheduler.Api.exe"), store),
                new BatchResultWindow("結果", "結果", Array.Empty<string>(), api), main
            })
            {
                try
                {
                    WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, window.Width, window.Height), area, area);
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.StartsWith(prefix, window.Title);
                    if (window is AddJobWindow or LogViewerWindow)
                        Assert.Contains(job.JobName, window.Title);
                    if (window is not BatchResultWindow)
                        Assert.Equal(window.Title, Assert.Single(FindVisualChildren<Wpf.Ui.Controls.TitleBar>(window)).Title);
                }
                finally { window.Close(); }
            }
            directory.Delete(true);
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u4_SelectionAndActionCountsFollowFilterAndRefresh_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var window = new MainWindow(store, new SchedulerApiService("http://127.0.0.1:1/"));
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1600, 900), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var model = (MainViewModel)window.DataContext;
                var grid = (DataGrid)window.FindName("JobsDataGrid");
                var jobs = Enumerable.Range(1, 9).Select(i => new JobInfo
                {
                    JobGroup = i > 6 ? "資料交換" : "其他", JobName = $"Job{i}", State = i == 9 ? "已停用" : "就緒"
                }).ToArray();
                model.ApplyJobsSnapshot(jobs);
                grid.SelectAll();
                var buttons = FindVisualChildren<Wpf.Ui.Controls.Button>(window);
                var enable = buttons.Single(b => Equals(b.Content, "啟用"));
                var disable = buttons.Single(b => Equals(b.Content, "停用"));
                Assert.Equal("已選 9 · 顯示 9 / 9", model.FilterCountText);
                Assert.Equal("啟用 1 筆", enable.ToolTip);
                Assert.Equal("停用 8 筆", disable.ToolTip);
                model.SearchText = "資料交換";
                model.ApplyFilterImmediate();
                Assert.Equal("已選 3 · 顯示 3 / 9", model.FilterCountText);
                Assert.Equal("停用 2 筆", disable.ToolTip);
                jobs[7].State = "已停用";
                model.ApplyJobsSnapshot(jobs);
                Assert.Equal(3, grid.SelectedItems.Count);
                Assert.Equal("已選 3 · 顯示 3 / 9", model.FilterCountText);
                Assert.Equal("啟用 2 筆", enable.ToolTip);
                Assert.Equal("停用 1 筆", disable.ToolTip);
                grid.UnselectAll();
                Assert.Equal("顯示 3 / 共 9 筆", model.FilterCountText);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u3_DeleteStaysGroupedAcrossSplitterChanges_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var window = new MainWindow(store, new SchedulerApiService("http://127.0.0.1:1/"));
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, area, area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var group = (ColumnDefinition)window.FindName("GroupColumn");
                var more = (FrameworkElement)window.FindName("MoreActions");
                var wide = (StackPanel)window.FindName("WideActions");
                var menu = (ContextMenu)window.FindName("MoreMenu");
                Assert.Equal(new[] { "複製", "執行紀錄", "刪除" }, menu.Items.OfType<MenuItem>().Select(m => m.Header));
                Assert.IsType<Separator>(menu.Items[2]);
                Assert.Same(((MainViewModel)window.DataContext).DeleteJobCommand, ((MenuItem)menu.Items[3]).Command);
                foreach (var pane in new[] { 220, width - 700, 220 })
                {
                    group.Width = new GridLength(pane);
                    window.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Equal(width == 1280 || pane > 220, more.IsVisible);
                    Assert.NotEqual(more.IsVisible, wide.IsVisible);
                    if (wide.IsVisible)
                    {
                        var buttons = wide.Children.OfType<Wpf.Ui.Controls.Button>().ToList();
                        Assert.Equal("刪除", buttons.Last().Content);
                        Assert.Single(buttons.Select(b => b.TranslatePoint(new Point(), window).Y).Distinct());
                    }
                }
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData("\r", 1280, 672)]
    [InlineData("\x1b", 1280, 672)]
    [InlineData("\r", 2048, 1104)]
    [InlineData("\x1b", 2048, 1104)]
    public void u3_EnterAndEscapeDeclineDeletion_OnSta(string key, int width, int height)
    {
        RunOnSta(() =>
        {
            var dialog = new DeleteConfirmationWindow("5296 · 127.0.0.1 — 確認刪除", "訂單同步");
            var area = new Rect(0, 0, width, height);
            WindowPlacementHelper.ApplyWorkArea(dialog, new Rect(0, 0, 460, 200), area, area);
            bool focused = false, closed = false;
            dialog.ContentRendered += (_, _) =>
            {
                var no = (Button)dialog.FindName("NoButton");
                focused = no.IsKeyboardFocused && no.IsDefault && no.IsCancel;
                System.Windows.Input.AccessKeyManager.ProcessKey(PresentationSource.FromVisual(dialog), key, false);
                closed = !dialog.IsVisible;
                if (!closed) dialog.Close();
            };
            Assert.False(dialog.ShowDialog());
            Assert.True(focused);
            Assert.True(closed);
        });
    }

    [Fact]
    public void m6_PlacementFitsDefaultAndSavedBoundsOnAllWorkAreas_OnSta()
    {
        RunOnSta(() =>
        {
            foreach (var size in new[] { new Size(1280, 672), new Size(1366, 720), new Size(1280, 752), new Size(2560, 1392) })
            {
                var area = new Rect(new Point(-1300, 40), size);
                foreach (var savedSize in new[]
                {
                    new Size(1600, 900), new Size(840, 760), new Size(1280, 880), new Size(900, 780),
                    new Size(1220, 760), new Size(1180, 740), new Size(1000, 700), new Size(920, 640),
                    new Size(1100, 600), new Size(960, 640), new Size(660, 440), new Size(340, 150),
                    new Size(420, 210), new Size(2520, 1360)
                })
                {
                    var misplaced = new Rect(new Point(area.Right - 10, area.Bottom - 10), savedSize);
                    var output = WindowPlacementHelper.ResolvePlacement(misplaced, new[] { area }, area);
                    Assert.True(area.Contains(output));
                    Assert.InRange(output.Width, 1, area.Width * 0.95);
                    Assert.InRange(output.Height, 1, area.Height * 0.95);
                }
            }
        });
    }

    [Fact]
    public async Task m6_AllWindowsKeepPrimaryButtonsInside1280x672_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"m6-{Guid.NewGuid():N}");
            var store = new UiSettingsStore(Path.Combine(directory, "ui-settings.json"));
            using var api = new SchedulerApiService("http://127.0.0.1:1/");
            var systemVm = new SystemStatusViewModel(api, new FakeStaStartupService(), @"C:\Demo\Scheduler.Api.exe");
            var windowsImport = new WindowsImportViewModel(api);
            windowsImport.LocalTasks.Add(new LocalWindowsTaskItemViewModel(new LocalWindowsTaskSummary { Name = "Demo" }));
            var cases = new (Func<Window> Create, string[] Actions)[]
            {
                (() => new MainWindow(store), new[] { "新增排程" }),
                (() => new AddJobWindow(new AddJobViewModel(null, api, store), store), new[] { "建立排程", "取消" }),
                (() => new AddJobWindow(AddJobViewModel.CreateForImportPreview(new ScheduleRequest(), api, store), store), new[] { "確定", "取消" }),
                (() => new EditTriggerWindow(new EditTriggerViewModel(null, api, store) { ShowAdvancedSettings = true }), new[] { "確定", "取消" }),
                (() => new WindowsImportWindow(windowsImport), new[] { "匯入", "取消" }),
                (() => new JsonImportWindow(new JsonImportViewModel(new JobExportPackage(), api), store), new[] { "匯入", "取消" }),
                (() => new SystemStatusWindow(systemVm, store), new[] { "重新整理" }),
                (() => new TimelineWindow(new TimelineViewModel(api), store), new[] { "重新整理" }),
                (() => new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store), new[] { "查詢" }),
                (() => new LogViewerWindow("Demo", "Demo", api, store), new[] { "重新整理" }),
                (() => new SystemLogViewerWindow(api, store), new[] { "重新整理" }),
                (() => new BatchResultWindow("結果", "結果", Array.Empty<string>()), new[] { "關閉" }),
                (() => AddJobWindow.CreateSaveChangesPrompt(_ => { }), new[] { "儲存變更", "返回編輯" }),
                (() => MainViewModel.CreateGroupRenamePrompt("Demo", _ => { }), new[] { "確定", "取消" })
            };
            var workArea = new Rect(0, 0, 1280, 672);
            var ownerBounds = new Rect(850, 350, 400, 300);

            try
            {
                foreach (var (create, actions) in cases)
                {
                    var window = create();
                    try
                    {
                        Assert.InRange(window.MinWidth, 0, 1240);
                        Assert.InRange(window.MinHeight, 0, 640);
                        var desired = new Rect(900, 500, window.Width, window.Height);
                        var fit = WindowPlacementHelper.ApplyWorkArea(window, desired, workArea, ownerBounds);
                        window.WindowStartupLocation = WindowStartupLocation.Manual;
                        window.Left = fit.Left;
                        window.Top = fit.Top;
                        window.Show();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        window.UpdateLayout();
                        Assert.True(workArea.Contains(fit), window.Title);
                        Assert.InRange(window.ActualWidth, 1, workArea.Width * 0.95);
                        Assert.InRange(window.ActualHeight, 1, workArea.Height * 0.95);
                        var content = (FrameworkElement)window.Content;
                        var viewport = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
                        viewport.Inflate(0.01, 0.01); // Fractional DIP layout at scaled DPI.
                        foreach (var action in actions)
                        {
                            var button = Assert.Single(FindVisualChildren<System.Windows.Controls.Primitives.ButtonBase>(content),
                                b => b is not System.Windows.Controls.Primitives.DataGridColumnHeader
                                    && b.IsVisible && Equals(b.Content, action));
                            var position = button.TranslatePoint(new Point(), content);
                            Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0
                                && viewport.Contains(new Rect(position, button.RenderSize)), $"{window.Title} / {action}");
                        }
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        });
    }

    [Fact]
    public void m6_UiExecutableEmbedsPerMonitorV2Manifest_OnSta()
    {
        RunOnSta(() =>
        {
            var executable = Path.Combine(AppContext.BaseDirectory, "Scheduler.Ui.exe");
            var image = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(executable));
            Assert.Contains("<dpiAwareness xmlns=\"http://schemas.microsoft.com/SMI/2016/WindowsSettings\">PerMonitorV2</dpiAwareness>", image);
            Assert.Contains(">true/pm</dpiAware>", image);
        });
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

    [Fact]
    public async Task B7_MainWindow_RestoresColumnsSortVisibilityAndGroupWidth_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B7_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "ui-settings.json");

        try
        {
            await RunOnStaAsync(async () =>
            {
                var store = new UiSettingsStore(settingsPath);
                store.Save(new UiSettingsData
                {
                    MainWindow = new MainWindowLayoutSetting
                    {
                        Left = 40,
                        Top = 40,
                        Width = 1180,
                        Height = 720,
                        Maximized = false,
                        GroupPaneWidth = 265,
                        SortColumn = "名稱",
                        SortDirection = "Descending",
                        Columns =
                        {
                            new ColumnLayoutSetting { Header = "名稱", Width = 210, DisplayIndex = 0, Visible = true },
                            new ColumnLayoutSetting { Header = "作者", Width = 140, DisplayIndex = 1, Visible = false }
                        }
                    }
                });

                var win = new MainWindow(store);
                try
                {
                    var grid = (DataGrid)win.FindName("JobsDataGrid");
                    var groupCol = (ColumnDefinition)win.FindName("GroupColumn");
                    var vm = Assert.IsType<MainViewModel>(win.DataContext);

                    Assert.Equal(1180, win.Width);
                    Assert.Equal(720, win.Height);
                    Assert.Equal(265, groupCol.Width.Value);

                    var nameCol = grid.Columns.First(c => c.Header?.ToString() == "名稱");
                    var authorCol = grid.Columns.First(c => c.Header?.ToString() == "作者");
                    Assert.Equal(210, nameCol.Width.Value);
                    Assert.Equal(Visibility.Visible, nameCol.Visibility);
                    Assert.Equal(Visibility.Collapsed, authorCol.Visibility);
                    Assert.Equal(1, authorCol.DisplayIndex);

                    Assert.Single(vm.JobsView.SortDescriptions);
                    Assert.Equal("JobName", vm.JobsView.SortDescriptions[0].PropertyName);
                    Assert.Equal(ListSortDirection.Descending, vm.JobsView.SortDescriptions[0].Direction);

                    // 模擬每 2.5 秒自動刷新後仍保持排序與選取
                    vm.ApplyJobsSnapshot(new[]
                    {
                        new JobInfo { JobName = "Alpha", JobGroup = "G1", State = "就緒" },
                        new JobInfo { JobName = "Zeta", JobGroup = "G1", State = "就緒" }
                    });
                    Assert.Single(vm.JobsView.SortDescriptions);
                    var ordered = vm.JobsView.Cast<JobItemViewModel>().Select(x => x.JobName).ToList();
                    Assert.Equal(new[] { "Zeta", "Alpha" }, ordered);

                    await vm.DisposeAsync();
                }
                finally
                {
                    win.Close();
                }

                // 關閉後設定應保留
                var saved = store.Load();
                Assert.Equal("名稱", saved.MainWindow.SortColumn);
                Assert.Equal("Descending", saved.MainWindow.SortDirection);
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B4_MainWindow_SearchBox_HasExpectedPlaceholderText_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B4_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var searchBox = win.FindName("SearchTextBox") as Wpf.Ui.Controls.TextBox;
                    Assert.NotNull(searchBox);
                    Assert.Equal("搜尋名稱、群組、描述、執行檔或引數", searchBox!.PlaceholderText);

                    if (win.DataContext is MainViewModel vm)
                    {
                        await vm.DisposeAsync();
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
    public async Task B5_MainWindow_LastRunResultTemplateAndDisabledStyle_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B5_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var grid = (DataGrid)win.FindName("JobsDataGrid");
                    var lastResultCol = grid.Columns.First(c => c.Header?.ToString() == "上次執行結果");
                    var stateCol = Assert.IsType<DataGridTextColumn>(grid.Columns.First(c => c.Header?.ToString() == "狀態"));

                    Assert.IsType<DataGridTemplateColumn>(lastResultCol);
                    Assert.Equal("LastRunResult", lastResultCol.SortMemberPath);
                    Assert.NotNull(stateCol.ElementStyle);

                    if (win.DataContext is MainViewModel vm)
                    {
                        await vm.DisposeAsync();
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

    [Theory]
    [InlineData("single")]
    [InlineData("history")]
    [InlineData("audit")]
    public async Task u23_LogLevelSymbolsAndLabelsSurviveSelection_OnSta(string view)
    {
        await RunOnStaAsync(async () =>
        {
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"u23-{Guid.NewGuid():N}.json"));
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
                Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(Array.Empty<JobLogEntry>()) })))
                { BaseAddress = new Uri("http://localhost/") });
            Window window = view switch
            {
                "audit" => new SystemLogViewerWindow(api, store),
                "history" => new AddJobWindow(new AddJobViewModel(null, api, store), store),
                _ => new LogViewerWindow("group", "job", api, store)
            };
            try
            {
                var grid = (DataGrid)window.FindName(view == "history" ? "HistoryLogsGrid" : "LogsGrid");
                var cases = view == "audit"
                    ? new[] { (106, SymbolRegular.CheckmarkCircle24, "啟用/建立"), (140, SymbolRegular.Edit24, "更新"),
                              (142, SymbolRegular.Pause24, "刪除/停用"), (0, SymbolRegular.Info24, "資訊") }
                    : new[] { (201, SymbolRegular.CheckmarkCircle24, "資訊"), (203, SymbolRegular.ErrorCircle24, "錯誤"),
                              (322, SymbolRegular.Warning24, "警告"), (200, SymbolRegular.Info24, "資訊") };
                grid.ItemsSource = cases.Select(c => view == "audit"
                    ? (object)new SystemLogEntryViewModel(new AuditLogEntry { EventId = c.Item1 })
                    : new JobLogEntryViewModel(new JobLogEntry { EventId = c.Item1 })).ToArray();
                grid.Measure(new Size(1100, 350));
                grid.Arrange(new Rect(0, 0, 1100, 350));
                grid.UpdateLayout();
                for (int i = 0; i < cases.Length; i++)
                {
                    var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(i));
                    var cell = Assert.IsType<DataGridCell>(grid.Columns[0].GetCellContent(row).Parent);
                    var icon = Assert.Single(FindDescendants<Wpf.Ui.Controls.SymbolIcon>(cell));
                    var label = Assert.Single(FindDescendants<TextBlock>(cell), t => t.Text == cases[i].Item3);
                    Assert.Equal(16, icon.ActualWidth);
                    Assert.Equal(16, icon.ActualHeight);
                    Assert.Equal(16, icon.FontSize);
                    Assert.Equal(6, icon.Margin.Right);
                    // WPF rounds layout to device pixels at fractional DPI scales.
                    var gap = label.TranslatePoint(new Point(), icon).X - icon.ActualWidth;
                    Assert.True(Math.Abs(gap - 6) * VisualTreeHelper.GetDpi(icon).DpiScaleX <= 1);
                    Assert.False(icon.Focusable);
                    Assert.False(KeyboardNavigation.GetIsTabStop(icon));
                    foreach (bool selected in new[] { false, true })
                    {
                        row.IsSelected = selected;
                        await Dispatcher.Yield(DispatcherPriority.DataBind);
                        Assert.Equal(cases[i].Item2, icon.Symbol);
                        Assert.Equal(cases[i].Item3, label.Text);
                        Assert.Equal(Visibility.Visible, icon.Visibility);
                        Assert.Equal(Visibility.Visible, label.Visibility);
                        var foreground = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
                        Assert.Equal(foreground, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);
                        if (selected)
                            Assert.Equal(Assert.IsType<SolidColorBrush>(cell.Foreground).Color, foreground);
                        else if (cases[i].Item1 is 201 or 203)
                            Assert.Equal(window.FindResource(cases[i].Item1 == 201
                                ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush"), label.Foreground);
                    }
                }
            }
            finally
            {
                ((App)Application.Current).ApplyTheme(Wpf.Ui.Appearance.ApplicationTheme.Light);
                window.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    [Theory]
    [InlineData("main", "JobsDataGrid", 4)]
    [InlineData("cross", "ExecutionLogsGrid", 4)]
    [InlineData("single", "LogsGrid", 0)]
    [InlineData("history", "HistoryLogsGrid", 0)]
    public async Task u23_ResultContrastAcrossThemes_OnSta(string view, string gridName, int column)
    {
        await RunOnStaAsync(async () =>
        {
            var app = (App)Application.Current;
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"u23-{Guid.NewGuid():N}.json"));
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
                Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(Array.Empty<JobLogEntry>()) })))
                { BaseAddress = new Uri("http://localhost/") });
            Window window = view switch
            {
                "main" => new MainWindow(store, api),
                "cross" => new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store),
                "history" => new AddJobWindow(new AddJobViewModel(null, api, store), store),
                _ => new LogViewerWindow("group", "job", api, store)
            };
            try
            {
                var grid = (DataGrid)window.FindName(gridName);
                var entries = new[] { new JobLogEntry { EventId = 201 }, new JobLogEntry { EventId = 203 } };
                grid.ItemsSource = view switch
                {
                    "main" => new[] { new JobItemViewModel { JobName = "A", LastRunResult = "成功執行 (0)" },
                                      new JobItemViewModel { JobName = "B", LastRunResult = "執行失敗 (2)" } },
                    "cross" => entries.Select(e => new CrossJobLogEntryViewModel(e)).ToArray(),
                    _ => entries.Select(e => new JobLogEntryViewModel(e)).ToArray()
                };
                grid.EnableColumnVirtualization = false;
                foreach (var theme in new[] { Wpf.Ui.Appearance.ApplicationTheme.Light, Wpf.Ui.Appearance.ApplicationTheme.Dark })
                {
                    app.ApplyTheme(theme);
                    await Dispatcher.Yield(DispatcherPriority.DataBind);
                    grid.Measure(new Size(1600, 400));
                    grid.Arrange(new Rect(0, 0, 1600, 400));
                    grid.UpdateLayout();
                    Assert.Equal(theme, Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme());
                    var panel = Assert.IsType<SolidColorBrush>(grid.Background).Color;
                    Assert.Equal(theme == Wpf.Ui.Appearance.ApplicationTheme.Dark, Luminance(panel) < 0.2);
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromIndex(i));
                        var cell = Assert.IsType<DataGridCell>(grid.Columns[column].GetCellContent(row).Parent);
                        var icon = Assert.Single(FindDescendants<Wpf.Ui.Controls.SymbolIcon>(cell));
                        var label = Assert.Single(FindDescendants<TextBlock>(cell), t => Grid.GetColumn(t) == 1);
                        foreach (bool selected in new[] { false, true })
                        {
                            row.IsSelected = selected;
                            await Dispatcher.Yield(DispatcherPriority.DataBind);
                            Assert.Equal(selected, cell.IsSelected);
                            Assert.False(string.IsNullOrEmpty(label.Text));
                            Assert.Equal(i == 0 ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.ErrorCircle24, icon.Symbol);
                            var ink = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
                            Assert.Equal(ink, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);
                            var surface = cell.Background is SolidColorBrush { Color.A: > 0 } cb ? cb.Color
                                : row.Background is SolidColorBrush { Color.A: > 0 } rb ? rb.Color : panel;
                            Assert.Equal(selected, surface != panel);
                            Assert.Equal(255, surface.A);
                            Assert.Equal(255, ink.A);
                            if (selected)
                                Assert.Equal(Assert.IsType<SolidColorBrush>(cell.Foreground).Color, ink);
                            else
                                Assert.Equal(window.FindResource(i == 0
                                    ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush"), label.Foreground);
                            double a = Luminance(ink), b = Luminance(surface);
                            double ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                            Assert.True(ratio >= 4.5, $"{view} {theme} row {i} selected={selected}: {ink}/{surface} = {ratio:F2}");
                        }
                    }
                }
            }
            finally
            {
                app.ApplyTheme(Wpf.Ui.Appearance.ApplicationTheme.Light);
                if (window.DataContext is MainViewModel vm) await vm.DisposeAsync();
                window.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    [Fact]
    public async Task u23_OpenWindowsFollowSystemTheme_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var app = (App)Application.Current;
            using var api = new SchedulerApiService("http://127.0.0.1:1/");
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var job = new JobItemViewModel { JobGroup = "G", JobName = "Demo" };
            var windows = new List<Window>();

            void CheckTheme(ApplicationTheme theme)
            {
                Assert.Equal(theme, ApplicationThemeManager.GetAppTheme());
                bool dark = theme == ApplicationTheme.Dark;
                foreach (var window in windows)
                {
                    Assert.True(window.IsLoaded);
                    var background = Assert.IsType<SolidColorBrush>(window.Background).Color;
                    var foreground = Assert.IsType<SolidColorBrush>(window.Foreground).Color;
                    Assert.True(background.A == 0 || dark == (Luminance(background) < 0.2),
                        $"{window.GetType().Name} {theme} background {background}");
                    Assert.True(dark == (Luminance(foreground) > 0.5),
                        $"{window.GetType().Name} {theme} foreground {foreground}");
                    Assert.Equal(dark, Luminance(Assert.IsType<SolidColorBrush>(window.FindResource("PanelBrush")).Color) < 0.2);
                    if (window is LogViewerWindow)
                    {
                        // The detailed system log is embedded in LogDetail.
                        var detail = Assert.IsType<Scheduler.Ui.Controls.LogDetail>(window.FindName("DetailsView"));
                        var error = Assert.Single(FindVisualChildren<TextBox>(detail),
                            t => t.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "Original.ErrorMessage");
                        Assert.Same(window.FindResource("ErrorTextBrush"), error.Foreground);
                    }
                }
            }

            async Task Open(Window window)
            {
                windows.Add(window);
                if (window != windows[0])
                    window.Owner = windows[0];
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckTheme(ApplicationTheme.Dark);
            }

            try
            {
                app.SyncSystemTheme(ApplicationTheme.Dark);
                await Open(new MainWindow(store, api));
                await Open(new AddJobWindow(new AddJobViewModel(job, api, store), store));
                await Open(new AddJobWindow(new AddJobViewModel(null, api, store), store));
                await Open(new EditTriggerWindow(new EditTriggerViewModel(null, api, store)));
                await Open(new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store));
                await Open(new LogViewerWindow(job.JobGroup, job.JobName, api, store));
                await Open(new SystemLogViewerWindow(api, store));
                await Open(new TimelineWindow(new TimelineViewModel(api), store));
                await Open(new SystemStatusWindow(new SystemStatusViewModel(api, new FakeStaStartupService(), @"C:\Demo\Scheduler.Api.exe"), store));
                await Open(new JsonImportWindow(new JsonImportViewModel(new JobExportPackage(), api), store));
                await Open(new WindowsImportWindow(new WindowsImportViewModel(api)));
                await Open(new BatchResultWindow("結果", "結果", Array.Empty<string>(), api));
                await Open(new DeleteConfirmationWindow("確認刪除", job.JobName));

                foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
                {
                    app.SyncSystemTheme(theme);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    CheckTheme(theme);
                }
            }
            finally
            {
                app.ApplyTheme(ApplicationTheme.Light);
                foreach (var window in windows.AsEnumerable().Reverse())
                    window.Close();
                directory.Delete(true);
            }
        });
    }

    [Fact]
    public async Task m3_MainWindow_SelectedResultHasContrastInLightAndDark_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"m3-{Guid.NewGuid():N}.json"));
            var win = new MainWindow(store);
            var vm = Assert.IsType<MainViewModel>(win.DataContext);
            try
            {
                var grid = (DataGrid)win.FindName("JobsDataGrid");
                var job = new JobItemViewModel { JobName = "Demo", LastRunResult = "執行失敗 (2)" };
                grid.ItemsSource = new[] { job };
                grid.EnableColumnVirtualization = false;
                var content = (FrameworkElement)win.Content;
                content.Measure(new Size(1600, 700));
                content.Arrange(new Rect(0, 0, 1600, 700));
                content.UpdateLayout();
                var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(job));
                var text = Assert.Single(FindVisualChildren<TextBlock>(row), t => t.Text == job.LastRunResult);
                var cell = Assert.IsType<DataGridCell>(grid.Columns.Single(c => c.SortMemberPath == "LastRunResult")
                    .GetCellContent(row).Parent);
                var icon = Assert.Single(FindVisualChildren<Wpf.Ui.Controls.SymbolIcon>(cell));

                foreach (var theme in new[] { Wpf.Ui.Appearance.ApplicationTheme.Light, Wpf.Ui.Appearance.ApplicationTheme.Dark })
                {
                    ((App)Application.Current).ApplyTheme(theme);
                    row.IsSelected = false;
                    var critical = Assert.IsType<SolidColorBrush>(win.FindResource("SystemFillColorCriticalBrush")).Color;
                    Assert.Equal(critical, Assert.IsType<SolidColorBrush>(text.Foreground).Color);
                    Assert.Equal(critical, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);

                    row.IsSelected = true;
                    var foreground = Assert.IsType<SolidColorBrush>(text.Foreground).Color;
                    Assert.Equal(foreground, Assert.IsType<SolidColorBrush>(icon.Foreground).Color);
                    var background = cell.Background is SolidColorBrush { Color.A: > 0 } cellBrush
                        ? cellBrush.Color
                        : Assert.IsType<SolidColorBrush>(row.Background).Color;
                    double foregroundLuminance = Luminance(foreground);
                    double backgroundLuminance = Luminance(background);
                    double contrast = (Math.Max(foregroundLuminance, backgroundLuminance) + 0.05)
                        / (Math.Min(foregroundLuminance, backgroundLuminance) + 0.05);
                    Assert.True(contrast >= 4.5, $"{theme}: {foreground} / {background} = {contrast:F2}");
                }
            }
            finally
            {
                ((App)Application.Current).ApplyTheme(Wpf.Ui.Appearance.ApplicationTheme.Light);
                await vm.DisposeAsync();
                win.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    private static async Task CheckThemesAsync(FrameworkElement root, Action<ApplicationTheme> check)
    {
        var app = (App)Application.Current;
        try
        {
            foreach (var theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                app.ApplyTheme(theme);
                await Dispatcher.Yield(DispatcherPriority.DataBind);
                var size = new Size(2200, 500);
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                check(theme);
            }
        }
        finally
        {
            app.ApplyTheme(ApplicationTheme.Light);
        }
    }

    // Sample the rendered surface behind a label, including template layers and selection fills.
    private static Color Surface(FrameworkElement root, FrameworkElement label)
    {
        var bounds = label.TransformToAncestor(root).TransformBounds(new Rect(label.RenderSize));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        // Composite translucent cards over the application surface (no native Mica on the STA host).
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen())
            dc.DrawRectangle((Brush)root.FindResource("ApplicationBackgroundBrush"), null, new Rect(root.RenderSize));
        bitmap.Render(backdrop);
        bitmap.Render(root);
        var area = new Int32Rect((int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height);
        Assert.True(area.Width > 0 && area.Height > 0 && area.X >= 0 && area.Y >= 0 && area.X + area.Width <= bitmap.PixelWidth && area.Y + area.Height <= bitmap.PixelHeight, $"{area} in {root.RenderSize} {label}");
        var pixels = new uint[area.Width * area.Height];
        bitmap.CopyPixels(area, pixels, area.Width * 4, 0);
        uint pixel = pixels.GroupBy(p => p).MaxBy(g => g.Count())!.Key;
        Assert.Equal(255u, pixel >> 24);
        return Color.FromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
    }

    private static Color CheckContrast(Brush brush, Color surface, double minimum)
    {
        var ink = Assert.IsType<SolidColorBrush>(brush).Color;
        double alpha = ink.A / 255d * brush.Opacity;
        byte Blend(byte f, byte b) => (byte)Math.Round(alpha * f + (1 - alpha) * b);
        var visible = Color.FromRgb(Blend(ink.R, surface.R), Blend(ink.G, surface.G), Blend(ink.B, surface.B));
        double a = Luminance(visible), b = Luminance(surface);
        double ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        Assert.True(ratio >= minimum, $"{visible}/{surface} = {ratio:F2}");
        return visible;
    }

    [Fact]
    public Task t1_ColumnHeaderContrast_OnSta() => RunOnStaAsync(async () =>
    {
        var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"));
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
            Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(Array.Empty<JobLogEntry>()) })))
            { BaseAddress = new Uri("http://localhost/") });
        var main = new MainWindow(store, api);
        var logs = new LogViewerWindow("group", "job", api, store);
        try
        {
            var grid = (DataGrid)main.FindName("JobsDataGrid");
            var reference = (DataGrid)logs.FindName("LogsGrid");
            await CheckThemesAsync(grid, theme =>
            {
                reference.Measure(new Size(1600, 500));
                reference.Arrange(new Rect(0, 0, 1600, 500));
                reference.UpdateLayout();
                var sample = FindDescendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(reference)
                    .First(h => h.Column != null);
                var headers = FindDescendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid)
                    .Where(h => h.Column != null && h.ActualWidth > 0).ToList();
                Assert.NotEmpty(headers);
                foreach (var header in headers)
                {
                    Assert.Same(sample.Template, header.Template);
                    var label = FindDescendants<TextBlock>(header).First(t => t.Text == header.Content.ToString());
                    var surface = Surface(grid, label);
                    Assert.Equal(theme == ApplicationTheme.Dark, Luminance(surface) < .2);
                    CheckContrast(label.Foreground, surface, 4.5);
                }
                var menu = headers.First().ContextMenu;
                menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                var item = menu.Items.Cast<MenuItem>().First(i => i.IsEnabled && i.IsChecked);
                var column = grid.Columns.Single(c => Equals(c.Header, item.Header));
                foreach (bool show in new[] { false, true })
                {
                    item.IsChecked = show;
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.Equal(show ? Visibility.Visible : Visibility.Collapsed, column.Visibility);
                }
            });
        }
        finally
        {
            await ((MainViewModel)main.DataContext).DisposeAsync();
            main.Close();
            logs.Close();
            File.Delete(store.FilePath);
        }
    });

    [Fact]
    public Task t2_GroupTreeContrast_OnSta() => RunOnStaAsync(async () =>
    {
        var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json"));
        using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
            Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(Array.Empty<JobItemViewModel>()) })))
            { BaseAddress = new Uri("http://localhost/") });
        var main = new MainWindow(store, api);
        var vm = (MainViewModel)main.DataContext;
        try
        {
            GroupTreeBuilder.SyncTree(vm.GroupTreeRoots, new[] { @"財務\資料" }, null);
            var tree = (TreeView)main.FindName("GroupTreeView");
            var pane = (Border)((Grid)tree.Parent).Parent;
            await CheckThemesAsync(pane, theme =>
            {
                var nodes = FindDescendants<TreeViewItem>(tree).ToList();
                Assert.Equal(3, nodes.Count);
                foreach (var node in nodes)
                {
                    var model = (GroupTreeNodeViewModel)node.DataContext;
                    Assert.NotEmpty(node.ContextMenu.Items);
                    var label = FindDescendants<TextBlock>(node).Single(t => t.Text == model.DisplayText);
                    foreach (bool selected in new[] { false, true })
                    {
                        (selected ? node : nodes.First(n => n != node)).IsSelected = true;
                        pane.UpdateLayout();
                        Assert.Equal(selected, node.IsSelected);
                        if (selected) Assert.Equal(model.FullPath, vm.SelectedGroupPath);
                        var surface = Surface(pane, label);
                        Assert.Equal(theme == ApplicationTheme.Dark, Luminance(surface) < .2);
                        CheckContrast(label.Foreground, surface, 4.5);
                    }
                }
                nodes[0].IsExpanded = false;
                Assert.False(vm.GroupTreeRoots[0].IsExpanded);
                nodes[0].IsExpanded = true;
                Assert.True(vm.GroupTreeRoots[0].IsExpanded);
            });
        }
        finally
        {
            await vm.DisposeAsync();
            main.Close();
            File.Delete(store.FilePath);
        }
    });

    [Fact]
    public Task t3_SpinnerArrowContrast_OnSta() => RunOnStaAsync(async () =>
    {
        var picker = new Scheduler.Ui.Controls.TimePickerControl
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        await CheckThemesAsync(picker, theme =>
        {
            foreach (string name in new[] { "UpButton", "DownButton" })
            {
                var button = (System.Windows.Controls.Primitives.RepeatButton)picker.FindName(name);
                var arrow = Assert.IsType<System.Windows.Shapes.Path>(button.Content);
                Assert.True(arrow.ActualWidth > 0 && arrow.ActualHeight > 0);
                // The glyph covers much of this tiny button. Sample the gradient beneath it.
                arrow.Opacity = 0;
                var surface = Surface(picker, arrow);
                arrow.Opacity = 1;
                var ink = CheckContrast(arrow.Fill, surface, 3);
                if (theme == ApplicationTheme.Light) Assert.Equal(Colors.Black, ink);
            }
        });
    });

    [Fact]
    public Task t4_GroupBoxBorder_OnSta() => RunOnStaAsync(async () =>
    {
        var window = new EditTriggerWindow(new EditTriggerViewModel());
        try
        {
            var box = (GroupBox)window.FindName("AdvancedTriggerGroupBox");
            box.Visibility = Visibility.Visible;
            box.IsEnabled = true;
            var baseline = new GroupBox { Style = null, Header = box.Header };
            Color[] Edge(GroupBox group)
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    12, (int)group.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawRectangle((Brush)group.FindResource("ApplicationBackgroundBrush"), null, new Rect(group.RenderSize));
                bitmap.Render(visual);
                bitmap.Render(group);
                var pixels = new uint[12];
                bitmap.CopyPixels(new Int32Rect(0, bitmap.PixelHeight / 2, 12, 1), pixels, 48, 0);
                return pixels.Select(p => Color.FromRgb((byte)(p >> 16), (byte)(p >> 8), (byte)p)).ToArray();
            }
            await CheckThemesAsync(box, theme =>
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                var edge = Edge(box);
                Assert.True(edge.Distinct().Count() > 1, string.Join(",", edge));
                if (theme == ApplicationTheme.Light)
                {
                    baseline.Measure(box.RenderSize);
                    baseline.Arrange(new Rect(box.RenderSize));
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Assert.Equal(baseline.BorderBrush.ToString(), box.BorderBrush.ToString());
                    foreach (var (expected, actual) in Edge(baseline).Zip(edge))
                    {
                        Assert.InRange(Math.Abs(expected.R - actual.R), 0, 6);
                        Assert.InRange(Math.Abs(expected.G - actual.G), 0, 6);
                        Assert.InRange(Math.Abs(expected.B - actual.B), 0, 6);
                    }
                }
                else
                {
                    Assert.Equal(Color.FromRgb(96, 96, 96), Assert.IsType<SolidColorBrush>(box.BorderBrush).Color);
                    Assert.InRange(edge.Max(c => c.R), 80, 96);
                    Assert.All(edge, c => Assert.True(Luminance(c) < .2, string.Join(",", edge)));
                }
            });
        }
        finally
        {
            window.Close();
        }
    });

    private static double Luminance(Color color)
    {
        static double Linearize(byte value)
        {
            double channel = value / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    [Fact]
    public void B6_TruncatedTextToolTipBehavior_ShowsToolTipOnlyWhenTruncated_OnSta()
    {
        RunOnSta(() =>
        {
            var shortBlock = new TextBlock
            {
                Text = "短文字",
                FontSize = 14,
                Width = 300
            };
            Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.SetAutoToolTipWhenTruncated(shortBlock, true);
            shortBlock.Measure(new Size(300, 30));
            shortBlock.Arrange(new Rect(0, 0, 300, 30));
            Assert.False(Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(shortBlock));

            var longBlock = new TextBlock
            {
                Text = "這是一段非常長的排程名稱或描述文字，用來驗證寬度不足時確實被截斷並顯示完整內容 ToolTip",
                FontSize = 14,
                Width = 80
            };
            Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.SetAutoToolTipWhenTruncated(longBlock, true);
            longBlock.Measure(new Size(80, 30));
            longBlock.Arrange(new Rect(0, 0, 80, 30));
            Assert.True(Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(longBlock));
            Assert.Equal(TextTrimming.CharacterEllipsis, longBlock.TextTrimming);
        });
    }

    [Fact]
    public async Task B8_MainWindowAndLogWindows_KeyBindingsAndSearchEsc_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B8_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var main = new MainWindow(store);
                var logWin = new LogViewerWindow("G", "N", null, store);
                var sysWin = new SystemLogViewerWindow(null, store);

                try
                {
                    var mainBindings = main.InputBindings.OfType<System.Windows.Input.KeyBinding>().ToList();
                    Assert.Contains(mainBindings, b => b.Key == System.Windows.Input.Key.F5 && b.Modifiers == System.Windows.Input.ModifierKeys.None);
                    Assert.Contains(mainBindings, b => b.Key == System.Windows.Input.Key.N && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
                    Assert.Contains(mainBindings, b => b.Key == System.Windows.Input.Key.F && b.Modifiers == System.Windows.Input.ModifierKeys.Control);

                    var searchBox = (Wpf.Ui.Controls.TextBox)main.FindName("SearchTextBox");
                    var searchBindings = searchBox.InputBindings.OfType<System.Windows.Input.KeyBinding>().ToList();
                    var escBinding = Assert.Single(searchBindings, b => b.Key == System.Windows.Input.Key.Escape);

                    var vm = Assert.IsType<MainViewModel>(main.DataContext);
                    vm.SearchText = "hello";
                    vm.ApplyFilterImmediate();
                    escBinding.Command!.Execute(null);
                    Assert.Equal(string.Empty, vm.SearchText);

                    Assert.Contains(logWin.InputBindings.OfType<System.Windows.Input.KeyBinding>(), b => b.Key == System.Windows.Input.Key.F5);
                    Assert.Contains(sysWin.InputBindings.OfType<System.Windows.Input.KeyBinding>(), b => b.Key == System.Windows.Input.Key.F5);

                    await vm.DisposeAsync();
                }
                finally
                {
                    main.Close();
                    logWin.Close();
                    sysWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B9_MainWindow_NextFireTimeColumn_SortsByActualTime_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B9_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var grid = (DataGrid)win.FindName("JobsDataGrid");
                    var nextCol = Assert.IsType<DataGridTextColumn>(grid.Columns.First(c => c.Header?.ToString() == "下次執行時間"));
                    Assert.Equal("NextFireTime", nextCol.SortMemberPath);

                    var vm = Assert.IsType<MainViewModel>(win.DataContext);
                    var now = DateTime.Now;
                    vm.ApplyJobsSnapshot(new[]
                    {
                        new JobInfo
                        {
                            JobName = "Later",
                            JobGroup = "G",
                            State = "就緒",
                            Triggers = { new TriggerDto { NextFireTime = now.AddHours(5), CronExpression = "0 0 * * * ?" } }
                        },
                        new JobInfo
                        {
                            JobName = "Soon",
                            JobGroup = "G",
                            State = "就緒",
                            Triggers = { new TriggerDto { NextFireTime = now.AddMinutes(10), CronExpression = "0 0 * * * ?" } }
                        }
                    });

                    win.ApplySort("下次執行時間", ListSortDirection.Ascending);
                    var ordered = vm.JobsView.Cast<JobItemViewModel>().Select(x => x.JobName).ToList();
                    Assert.Equal(new[] { "Soon", "Later" }, ordered);

                    await vm.DisposeAsync();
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
    public void B11_LogAndAuditWindows_TimeColumnAndOperatorColumnWidths_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B11_Cols_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var addWin = new AddJobWindow(new AddJobViewModel(null, null), store);
                var logWin = new LogViewerWindow("G", "N", null, store);
                var sysWin = new SystemLogViewerWindow(null, store);

                try
                {
                    var histGrid = (DataGrid)addWin.FindName("HistoryLogsGrid");
                    var logGrid = (DataGrid)logWin.FindName("LogsGrid");
                    var sysGrid = (DataGrid)sysWin.FindName("LogsGrid");

                    var histTimeCol = histGrid.Columns.First(c => c.Header?.ToString() == "日期和時間");
                    var logTimeCol = logGrid.Columns.First(c => c.Header?.ToString() == "日期和時間");
                    var sysTimeCol = sysGrid.Columns.First(c => c.Header?.ToString() == "觸發時間");
                    var opCol = sysGrid.Columns.First(c => c.Header?.ToString() == "操作人員");

                    Assert.True(histTimeCol.Width.Value >= 220);
                    Assert.True(logTimeCol.Width.Value >= 220);
                    Assert.True(sysTimeCol.Width.Value >= 220);
                    Assert.True(opCol.Width.IsStar);
                    Assert.True(histGrid.CanUserResizeColumns);
                    Assert.True(logGrid.CanUserResizeColumns);
                    Assert.True(sysGrid.CanUserResizeColumns);

                    histTimeCol.Width = new DataGridLength(260);
                }
                finally
                {
                    addWin.Close();
                    logWin.Close();
                    sysWin.Close();
                }

                // 確認重新開啟後已保存並還原自訂欄寬
                var addWin2 = new AddJobWindow(new AddJobViewModel(null, null), store);
                try
                {
                    var histGrid2 = (DataGrid)addWin2.FindName("HistoryLogsGrid");
                    var histTimeCol2 = histGrid2.Columns.First(c => c.Header?.ToString() == "日期和時間");
                    Assert.Equal(260, histTimeCol2.Width.Value);
                }
                finally
                {
                    addWin2.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void B14_AddJobViewModel_HistoryTabTogglesButtonsAndTracksDirtyState()
    {
        var jobItem = new JobItemViewModel();
        jobItem.UpdateFromInfo(new JobInfo
        {
            JobName = "TestJob",
            JobGroup = "Ops",
            FileName = "cmd.exe",
            Description = "Init"
        });

        var vm = new AddJobViewModel(jobItem);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.IsHistoryTabSelected);
        Assert.True(vm.ShowSaveCancelButtons);

        vm.SelectedTabIndex = 4;
        Assert.True(vm.IsHistoryTabSelected);
        Assert.False(vm.ShowSaveCancelButtons);

        vm.SelectedTabIndex = 0;
        Assert.False(vm.IsHistoryTabSelected);
        Assert.True(vm.ShowSaveCancelButtons);

        vm.Description = "Changed";
        Assert.True(vm.HasUnsavedChanges);

        vm.Description = "Init";
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public void B14_AddJobWindow_HistoryTabButtonVisibility_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B14_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var jobItem = new JobItemViewModel();
                jobItem.UpdateFromInfo(new JobInfo { JobName = "HistTest", JobGroup = "Ops", FileName = "cmd.exe" });
                var vm = new AddJobViewModel(jobItem);
                var win = new AddJobWindow(vm, store);

                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(900, 780));
                        content.Arrange(new Rect(0, 0, 900, 780));
                        content.UpdateLayout();
                    }

                    var saveBtn = (Wpf.Ui.Controls.Button)win.FindName("SaveButton");
                    var cancelBtn = (Wpf.Ui.Controls.Button)win.FindName("CancelButton");
                    var closeBtn = (Wpf.Ui.Controls.Button)win.FindName("HistoryCloseButton");

                    System.Windows.Data.BindingOperations.GetBindingExpression((FrameworkElement)saveBtn.Parent, UIElement.VisibilityProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(closeBtn, UIElement.VisibilityProperty)?.UpdateTarget();

                    Assert.Equal(Visibility.Visible, ((FrameworkElement)saveBtn.Parent).Visibility);
                    Assert.Equal(Visibility.Visible, cancelBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, closeBtn.Visibility);

                    vm.SelectedTabIndex = 4;
                    Assert.Equal(Visibility.Collapsed, ((FrameworkElement)saveBtn.Parent).Visibility);
                    Assert.Equal(Visibility.Visible, closeBtn.Visibility);

                    vm.SelectedTabIndex = 1;
                    Assert.Equal(Visibility.Visible, ((FrameworkElement)saveBtn.Parent).Visibility);
                    Assert.Equal(Visibility.Collapsed, closeBtn.Visibility);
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

    [Theory]
    [InlineData("http://127.0.0.1:5196/", true)]
    [InlineData("http://localhost:5196/", true)]
    [InlineData("http://[::1]:5196/", true)]
    [InlineData("http://MY-HOST:5196/", true)]
    [InlineData("http://192.168.1.50:5196/", false)]
    [InlineData("https://scheduler.example.com/", false)]
    public void B1_LocalApiUrlHelper_IdentifiesLocalAndRemoteHosts(string url, bool expected)
    {
        Assert.Equal(expected, LocalApiUrlHelper.IsLocalAddress(url, "MY-HOST"));
    }

    [Fact]
    public void B1_AddJobViewModel_BrowseInitialDirectoryAndRemoteVisibility()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B1_Browse_{Guid.NewGuid():N}");
        var subDir = Path.Combine(tempDir, "sub");
        Directory.CreateDirectory(subDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            var localApi = new SchedulerApiService("http://127.0.0.1:5196/");
            var remoteApi = new SchedulerApiService("http://10.20.30.40:5196/");

            var localVm = new AddJobViewModel(null, localApi, store);
            var remoteVm = new AddJobViewModel(null, remoteApi, store);

            Assert.True(localVm.CanBrowseLocalFiles);
            Assert.False(remoteVm.CanBrowseLocalFiles);

            // 目前欄位為空時使用上次瀏覽目錄
            localVm.UpdateLastBrowseDirectory(tempDir);
            Assert.Equal(tempDir, localVm.ResolveInitialBrowseDirectory("", isFilePath: true));
            Assert.Equal(tempDir, localVm.ResolveInitialBrowseDirectory("", isFilePath: false));

            // 欄位已有有效路徑時優先使用欄位資料夾
            var exePath = Path.Combine(subDir, "tool.exe");
            Assert.Equal(subDir, localVm.ResolveInitialBrowseDirectory(exePath, isFilePath: true));
            Assert.Equal(subDir, localVm.ResolveInitialBrowseDirectory(subDir, isFilePath: false));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void B1_AddJobWindow_BrowseButtonsHiddenWhenRemote_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B1_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var remoteApi = new SchedulerApiService("http://remote-server:5196/");
                var vm = new AddJobViewModel(null, remoteApi, store);
                var win = new AddJobWindow(vm, store);
                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(900, 780));
                        content.Arrange(new Rect(0, 0, 900, 780));
                        content.UpdateLayout();
                    }

                    var browseFileBtn = (Wpf.Ui.Controls.Button)win.FindName("BrowseFileButton");
                    var browseDirBtn = (Wpf.Ui.Controls.Button)win.FindName("BrowseWorkingDirButton");
                    System.Windows.Data.BindingOperations.GetBindingExpression(browseFileBtn, UIElement.VisibilityProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(browseDirBtn, UIElement.VisibilityProperty)?.UpdateTarget();

                    Assert.Equal(Visibility.Collapsed, browseFileBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, browseDirBtn.Visibility);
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
    public async Task B2_AddJobViewModel_AutoExpandsWithoutOverwritingPreference_AndSubmitsHiddenValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B2_Job_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            // 1. 核心 A：排程編輯視窗「設定」分頁永遠展開全部項目，不再使用全域 ShowAdvancedSettings
            var newVm = new AddJobViewModel(null, null, store);
            Assert.True(newVm.ShowAdvancedSettings);

            // 2. 編輯含有非預設設定的排程 -> 展開且不寫入 ShowTriggerAdvancedSettings
            var existing = new JobItemViewModel();
            existing.UpdateFromInfo(new JobInfo
            {
                JobName = "AdvJob",
                JobGroup = "Ops",
                FileName = "cmd.exe",
                SuccessExitCodes = "0-7",
                MaxOutputKB = 64,
                ConcurrencyRule = "Parallel"
            });
            var editVm = new AddJobViewModel(existing, null, store);
            Assert.True(editVm.ShowAdvancedSettings);
            Assert.False(store.Load().ShowTriggerAdvancedSettings);

            // 3. 匯入預覽同樣保留所有設定欄位並照常送出
            var previewVm = AddJobViewModel.CreateForImportPreview(new ScheduleRequest
            {
                JobName = "ImportAdv",
                JobGroup = "Ops",
                FileName = "cmd.exe",
                SuccessExitCodes = "0-3",
                OutputEncoding = "UTF8",
                MaxOutputKB = 32,
                ConcurrencyRule = "StopExisting",
                MisfireActionFireAndProceed = false,
                MisfireGraceMinutes = 25
            }, null, store);

            Assert.True(await previewVm.TrySaveAsync(null));
            Assert.NotNull(previewVm.ResultRequest);
            Assert.Equal("0-3", previewVm.ResultRequest!.SuccessExitCodes);
            Assert.Equal("UTF8", previewVm.ResultRequest.OutputEncoding);
            Assert.Equal(32, previewVm.ResultRequest.MaxOutputKB);
            Assert.Equal("StopExisting", previewVm.ResultRequest.ConcurrencyRule);
            Assert.False(previewVm.ResultRequest.MisfireActionFireAndProceed);
            Assert.Equal(25, previewVm.ResultRequest.MisfireGraceMinutes);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void B2_EditTriggerViewModel_AutoExpandsAndSharesPreference()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B2_Trig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            var t1 = new EditTriggerViewModel(null, null, store);
            Assert.False(t1.ShowAdvancedSettings);

            // 既有觸發程序含 RepeatInterval -> 自動展開，不改獨立觸發器偏好
            var existingDto = new TriggerDto
            {
                UiTabType = "Daily",
                CronExpression = "0 0 8 * * ?",
                DailyInterval = 1,
                RepeatInterval = 15,
                RepeatIntervalUnit = "Minute"
            };
            var t2 = new EditTriggerViewModel(existingDto, null, store);
            Assert.True(t2.ShowAdvancedSettings);
            Assert.False(store.Load().ShowTriggerAdvancedSettings);

            // 獨立偏好：AddJobViewModel 與 EditTriggerViewModel 分離，觸發器開關只寫入 ShowTriggerAdvancedSettings
            _ = new AddJobViewModel(null, null, store);
            t1.ShowAdvancedSettings = true;
            Assert.True(store.Load().ShowTriggerAdvancedSettings);
            Assert.False(store.Load().ShowAdvancedSettings);
            var t3 = new EditTriggerViewModel(null, null, store);
            Assert.True(t3.ShowAdvancedSettings);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void B2_EditWindows_AdvancedSettingsToggle_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B2_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var jobVm = new AddJobViewModel(null, null, store);
                var jobWin = new AddJobWindow(jobVm, store);
                var trigVm = new EditTriggerViewModel(null, null, store);
                var trigWin = new EditTriggerWindow(trigVm);

                try
                {
                    jobWin.ApplyTemplate();
                    trigWin.ApplyTemplate();
                    if (jobWin.Content is FrameworkElement jc)
                    {
                        jc.Measure(new Size(900, 780));
                        jc.Arrange(new Rect(0, 0, 900, 780));
                        jc.UpdateLayout();
                    }
                    if (trigWin.Content is FrameworkElement tc)
                    {
                        tc.Measure(new Size(760, 740));
                        tc.Arrange(new Rect(0, 0, 760, 740));
                        tc.UpdateLayout();
                    }

                    var advJobPanel = (FrameworkElement)jobWin.FindName("AdvancedJobSettingsPanel");
                    var endDateRow = (FrameworkElement)trigWin.FindName("EndDateRow");
                    var advTrigBox = (FrameworkElement)trigWin.FindName("AdvancedTriggerGroupBox");

                    Assert.Null(jobWin.FindName("ShowAdvancedSettingsCheckBox"));
                    System.Windows.Data.BindingOperations.GetBindingExpression(endDateRow, UIElement.VisibilityProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(advTrigBox, UIElement.VisibilityProperty)?.UpdateTarget();

                    Assert.Equal(Visibility.Visible, advJobPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, endDateRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, advTrigBox.Visibility);

                    trigVm.ShowAdvancedSettings = true;
                    Assert.Equal(Visibility.Visible, advJobPanel.Visibility);
                    Assert.Equal(Visibility.Visible, endDateRow.Visibility);
                    Assert.Equal(Visibility.Visible, advTrigBox.Visibility);
                }
                finally
                {
                    jobWin.Close();
                    trigWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData("0930", true, "09:30:00", "09:30:00")]
    [InlineData("9:30", true, "09:30:00", "09:30:00")]
    [InlineData("09:30:00", true, "09:30:00", "09:30:00")]
    [InlineData("21:30", true, "21:30:00", "21:30:00")]
    [InlineData("下午 02:15:30", true, "14:15:30", "14:15:30")]
    [InlineData("上午 12:05:00", true, "00:05:00", "00:05:00")]
    [InlineData("25:00", false, "", "")]
    [InlineData("abc", false, "", "")]
    [InlineData("", false, "", "")]
    public void B3_TimePickerControl_ParsesFlexibleFormatsAndRejectsInvalid(
        string input,
        bool expectedValid,
        string expectedTime,
        string expectedDisplay)
    {
        var ok = Scheduler.Ui.Controls.TimePickerControl.TryParseFlexibleTime(input, out var ts);
        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.Equal(expectedTime, ts.ToString(@"hh\:mm\:ss"));
            Assert.Equal(expectedDisplay, Scheduler.Ui.Controls.TimePickerControl.FormatDisplay(ts));
        }
    }

    [Fact]
    public void B3_EditTriggerWindow_NoDuplicateLabelAndNoClippedText_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B3_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var vm = new EditTriggerViewModel(null, null, store);
                var win = new EditTriggerWindow(vm);

                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(win.Width, win.Height));
                        content.Arrange(new Rect(0, 0, win.Width, win.Height));
                        content.UpdateLayout();
                    }

                    // 1. #09 已移除只有單項的「開始工作(G):」假下拉與標籤
                    var searchRoot = (DependencyObject)win.Content;
                    var labels = FindVisualChildren<TextBlock>(searchRoot)
                        .Where(t => string.Equals(t.Text?.Trim(), "開始工作(G):", StringComparison.Ordinal))
                        .ToList();
                    Assert.Empty(labels);

                    // 2. 所有可見標籤與左側類型選項未截斷
                    foreach (var tb in FindVisualChildren<TextBlock>(searchRoot).Where(t => t.IsVisible && t.ActualWidth > 0 && !string.IsNullOrWhiteSpace(t.Text)))
                    {
                        Assert.True(tb.DesiredSize.Width <= tb.ActualWidth + 0.5,
                            $"標籤「{tb.Text}」被截斷: Desired={tb.DesiredSize.Width}, Actual={tb.ActualWidth}");
                    }

                    var onStartupRadio = (RadioButton)win.FindName("OnStartupRadio");
                    Assert.True(onStartupRadio.DesiredSize.Width <= onStartupRadio.ActualWidth + 0.5,
                        $"API 啟動時(A) 被截斷: Desired={onStartupRadio.DesiredSize.Width}, Actual={onStartupRadio.ActualWidth}");

                    var startPicker = (DatePicker)win.FindName("StartDatePicker");
                    Assert.True(startPicker.ActualWidth >= 180);

                    // 3. TimePicker 無效輸入時停用 SaveButton
                    var timePicker = (Scheduler.Ui.Controls.TimePickerControl)win.FindName("StartTimePicker");
                    var saveBtn = (Wpf.Ui.Controls.Button)win.FindName("SaveButton");
                    var timeTextBox = (TextBox)timePicker.FindName("TimeTextBox");
                    timeTextBox.Text = "99:99";
                    Assert.False(timePicker.IsValid);
                    Assert.False(vm.CanSave);
                    System.Windows.Data.BindingOperations.GetBindingExpression(saveBtn, UIElement.IsEnabledProperty)?.UpdateTarget();
                    Assert.False(saveBtn.IsEnabled);

                    // 4. 有效輸入恢復並正規化，且依游標所在時/分/秒調整
                    timeTextBox.Text = "0930";
                    Assert.True(timePicker.IsValid);
                    Assert.Equal("09:30:00", vm.StartAtTimeString);
                    timeTextBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    Assert.Equal("09:30:00", timeTextBox.Text);

                    timeTextBox.CaretIndex = 1; // "0|9:30:00" -> 小時
                    timePicker.AdjustAtCaret(1);
                    Assert.Equal("10:30:00", vm.StartAtTimeString);

                    timeTextBox.CaretIndex = 4; // "10:|30:00" -> 分鐘
                    timePicker.AdjustAtCaret(1);
                    Assert.Equal("10:31:00", vm.StartAtTimeString);

                    timeTextBox.CaretIndex = 7; // "10:31:|00" -> 秒
                    timePicker.AdjustAtCaret(1);
                    Assert.Equal("10:31:01", vm.StartAtTimeString);
                    Assert.True(vm.CanSave);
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

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    [Fact]
    public void A5_ActionTemplateBuilder_BuildsAllFiveTemplatesAndDetectsExtensions()
    {
        var bat = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.Batch, @"C:\Scripts\job.bat");
        Assert.Equal("cmd.exe", bat.FileName);
        Assert.Equal("/c \"C:\\Scripts\\job.bat\"", bat.Arguments);
        Assert.Equal(@"C:\Scripts", bat.WorkingDirectory);

        var ps1 = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.PowerShell, @"D:\Ops\run.ps1");
        Assert.Equal("powershell.exe", ps1.FileName);
        Assert.Equal("-NoProfile -ExecutionPolicy Bypass -File \"D:\\Ops\\run.ps1\"", ps1.Arguments);
        Assert.Equal(@"D:\Ops", ps1.WorkingDirectory);

        var py = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.Python, @"D:\Py\sync.py");
        Assert.Equal("python.exe", py.FileName);
        Assert.Equal("-u \"D:\\Py\\sync.py\"", py.Arguments);
        Assert.Equal(@"D:\Py", py.WorkingDirectory);
        Assert.Equal("UTF8", py.OutputEncoding);

        var exe = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.Executable, @"C:\Tools\app.exe");
        Assert.Equal(@"C:\Tools\app.exe", exe.FileName);
        Assert.Equal(string.Empty, exe.Arguments);
        Assert.Equal(@"C:\Tools", exe.WorkingDirectory);

        var robo = ActionTemplateBuilder.BuildForRobocopy(@"D:\Src", @"E:\Dst");
        Assert.Equal("robocopy.exe", robo.FileName);
        Assert.Equal("\"D:\\Src\" \"E:\\Dst\" /E /R:2 /W:5", robo.Arguments);
        Assert.Equal("0-7", robo.SuccessExitCodes);

        Assert.Equal(ActionTemplateKind.Batch, ActionTemplateBuilder.DetectFromFileExtension("a.cmd"));
        Assert.Equal(ActionTemplateKind.PowerShell, ActionTemplateBuilder.DetectFromFileExtension("b.ps1"));
        Assert.Equal(ActionTemplateKind.Python, ActionTemplateBuilder.DetectFromFileExtension("c.py"));
        Assert.Null(ActionTemplateBuilder.DetectFromFileExtension("d.exe"));
    }

    [Fact]
    public void A5_AddJobViewModel_ConfirmsOverwriteAndCancelDoesNotMutate()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A5_Tpl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            var vm = new AddJobViewModel(null, null, store);
            Assert.Equal("自訂", vm.SelectedActionTemplate);

            // 空欄位直接填入 Python 範本且輸出編碼切換為 UTF8
            var py = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.Python, @"D:\Work\etl.py");
            Assert.True(vm.ApplyTemplateResult(py));
            Assert.Equal("python.exe", vm.FileName);
            Assert.Equal("-u \"D:\\Work\\etl.py\"", vm.Arguments);
            Assert.Equal(@"D:\Work", vm.WorkingDirectory);
            Assert.Equal("UTF8", vm.OutputEncoding);

            // 已有值時，確認回傳 false 不覆蓋
            vm.ConfirmOverwriteHandler = msg =>
            {
                Assert.Equal("以範本取代目前的執行檔與引數？", msg);
                return false;
            };
            var robo = ActionTemplateBuilder.BuildForRobocopy(@"D:\Src", @"E:\Dst");
            Assert.False(vm.ApplyTemplateResult(robo));
            Assert.Equal("python.exe", vm.FileName);
            Assert.Equal("0", vm.SuccessExitCodes);

            // 確認回傳 true 時覆蓋執行檔與引數，但已填的開始於保留（規格：只填入空白欄位）
            vm.ConfirmOverwriteHandler = _ => true;
            Assert.True(vm.ApplyTemplateResult(robo));
            Assert.Equal("robocopy.exe", vm.FileName);
            Assert.Equal("\"D:\\Src\" \"E:\\Dst\" /E /R:2 /W:5", vm.Arguments);
            Assert.Equal("0-7", vm.SuccessExitCodes);

            // 編輯既有排程一律顯示「自訂」
            var existing = new JobItemViewModel();
            existing.UpdateFromInfo(new JobInfo { JobName = "E1", JobGroup = "G", FileName = "python.exe", Arguments = "-u a.py" });
            var editVm = new AddJobViewModel(existing, null, store);
            Assert.Equal("自訂", editVm.SelectedActionTemplate);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void A5_AddJobWindow_ActionTemplateComboBox_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A5_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var vm = new AddJobViewModel(null, null, store);
                var win = new AddJobWindow(vm, store);
                try
                {
                    vm.SelectedTabIndex = 2; // 動作分頁
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(900, 780));
                        content.Arrange(new Rect(0, 0, 900, 780));
                        content.UpdateLayout();
                    }

                    var combo = win.FindName("ActionTemplateComboBox") as ComboBox;
                    Assert.NotNull(combo);
                    System.Windows.Data.BindingOperations.GetBindingExpression(combo!, ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(combo!, System.Windows.Controls.Primitives.Selector.SelectedItemProperty)?.UpdateTarget();
                    Assert.Equal(6, combo!.Items.Count);
                    Assert.Equal("自訂", combo.SelectedItem);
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
    public void A1_AddJobWindow_EditModeAllowsEditingIdentity_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A1_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var existing = new JobItemViewModel();
                existing.UpdateFromInfo(new JobInfo { JobName = "OldName", JobGroup = "OldGroup", FileName = "cmd.exe" });
                var vm = new AddJobViewModel(existing, null, store);
                var win = new AddJobWindow(vm, store);

                try
                {
                    Assert.True(vm.IsEditMode);
                    Assert.True(vm.CanEditIdentity);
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
    public async Task A2_MainWindow_ExtendedSelection_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A2_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var grid = (DataGrid)win.FindName("JobsDataGrid");
                    Assert.Equal(DataGridSelectionMode.Extended, grid.SelectionMode);

                    var vm = Assert.IsType<MainViewModel>(win.DataContext);
                    vm.ApplyJobsSnapshot(new[]
                    {
                        new JobInfo { JobGroup = "G", JobName = "A", State = "就緒" },
                        new JobInfo { JobGroup = "G", JobName = "B", State = "已停用" }
                    });

                    grid.SelectedItems.Add(vm.Jobs[0]);
                    grid.SelectedItems.Add(vm.Jobs[1]);
                    Assert.Equal(2, vm.SelectedJobs.Count);
                    Assert.False(vm.EditJobCommand.CanExecute(null));
                    Assert.True(vm.DeleteJobCommand.CanExecute(null));

                    await vm.DisposeAsync();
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
    public void m2_JsonImportResultDialog_ShowsChineseConflictModeNames_OnSta()
    {
        RunOnSta(() =>
        {
            var result = new JobImportResult
            {
                SkippedCount = 1,
                FailedCount = 2,
                Details =
                {
                    new() { JobKey = "G/J1", Action = "略過", Message = "排程已存在，依 skipExisting 策略略過。" },
                    new() { JobKey = "G/J2", Action = "驗證失敗", Message = "不支援 overwrite。" },
                    new() { JobKey = "G/J3", Action = "驗證失敗", Message = "不支援 createOnly。" }
                }
            };
            var dialog = JsonImportWindow.CreateResultDialog(result);
            try
            {
                var list = (ListBox)dialog.FindName("ResultList");
                var lines = list.Items.Cast<string>().ToArray();
                Assert.Equal(new[]
                {
                    "G/J2：驗證失敗（不支援「覆蓋」。）",
                    "G/J3：驗證失敗（不支援「只新增」。）",
                    "G/J1：略過（排程已存在，依「略過已存在」策略略過。）"
                }, lines);
                foreach (var code in new[] { "overwrite", "skipExisting", "createOnly" })
                {
                    Assert.DoesNotContain(code, string.Join("\n", lines), StringComparison.OrdinalIgnoreCase);
                }
                Assert.Equal(new[] { "略過已存在", "覆蓋", "只新增" },
                    new JsonImportViewModel(new JobExportPackage()).ConflictModeOptions);
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void A3_JsonImportWindow_ConstructsOnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A3_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            RunOnSta(() =>
            {
                var pkg = new JobExportPackage
                {
                    Jobs = { new JobExportItem { JobGroup = "G", JobName = "Demo", FileName = "cmd.exe" } }
                };
                var vm = new JsonImportViewModel(pkg);
                var win = new JsonImportWindow(vm, store);

                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(960, 640));
                        content.Arrange(new Rect(0, 0, 960, 640));
                        content.UpdateLayout();
                    }

                    Assert.EndsWith(" — 匯入排程", win.Title);
                    Assert.Equal("略過已存在", vm.SelectedConflictMode);
                    var combo = win.FindName("ConflictModeComboBox") as ComboBox;
                    Assert.NotNull(combo);
                    System.Windows.Data.BindingOperations.GetBindingExpression(combo!, ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                    Assert.Equal(3, combo!.Items.Count);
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
    public async Task B12_MainWindow_GroupContextMenu_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B12_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var tree = (TreeView)win.FindName("GroupTreeView");
                    Assert.NotNull(tree.ItemContainerStyle);
                    var setter = tree.ItemContainerStyle.Setters.OfType<Setter>().FirstOrDefault(s => s.Property == FrameworkElement.ContextMenuProperty);
                    Assert.NotNull(setter);
                    var menu = Assert.IsType<ContextMenu>(setter!.Value);
                    var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()).ToList();
                    Assert.Contains("在此群組新增排程…", headers);
                    Assert.Contains("停用此群組全部排程", headers);
                    Assert.Contains("啟用此群組全部排程", headers);
                    Assert.Contains("匯出此群組…", headers);
                    Assert.Contains("重新命名群組…", headers);

                    if (win.DataContext is MainViewModel vm)
                    {
                        await vm.DisposeAsync();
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
    public async Task A2_ToolbarDropdowns_AllMenuItemsHaveBoundCommands_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A2_Toolbar_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var importExportMenu = (ContextMenu)win.FindName("ImportExportMenu");
                    var viewMenu = (ContextMenu)win.FindName("ViewMenu");
                    var systemMenu = (ContextMenu)win.FindName("SystemMenu");

                    var vm = Assert.IsType<MainViewModel>(win.DataContext);

                    var importItems = importExportMenu.Items.OfType<MenuItem>().ToList();
                    Assert.Equal(4, importItems.Count);
                    foreach (var item in importItems)
                    {
                        var binding = System.Windows.Data.BindingOperations.GetBinding(item, MenuItem.CommandProperty);
                        Assert.NotNull(binding);
                        var cmdProp = typeof(MainViewModel).GetProperty(binding!.Path.Path);
                        Assert.NotNull(cmdProp);
                        Assert.IsAssignableFrom<System.Windows.Input.ICommand>(cmdProp!.GetValue(vm));
                    }

                    var viewItems = viewMenu.Items.OfType<MenuItem>().ToList();
                    Assert.Equal(3, viewItems.Count);
                    foreach (var item in viewItems)
                    {
                        var binding = System.Windows.Data.BindingOperations.GetBinding(item, MenuItem.CommandProperty);
                        Assert.NotNull(binding);
                        var cmdProp = typeof(MainViewModel).GetProperty(binding!.Path.Path);
                        Assert.NotNull(cmdProp);
                        Assert.IsAssignableFrom<System.Windows.Input.ICommand>(cmdProp!.GetValue(vm));
                    }

                    var systemItems = systemMenu.Items.OfType<MenuItem>().ToList();
                    Assert.Equal(3, systemItems.Count);
                    foreach (var item in systemItems)
                    {
                        var binding = System.Windows.Data.BindingOperations.GetBinding(item, MenuItem.CommandProperty);
                        Assert.NotNull(binding);
                        var cmdProp = typeof(MainViewModel).GetProperty(binding!.Path.Path);
                        Assert.NotNull(cmdProp);
                        Assert.IsAssignableFrom<System.Windows.Input.ICommand>(cmdProp!.GetValue(vm));
                    }

                    await vm.DisposeAsync();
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
    public async Task A4_ExecutionHistoryWindow_ConstructsWithExpectedColumnsAndB7Persistence_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A4_ExecHist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var vm = new ExecutionHistoryViewModel(null, new[] { "營運", "財務" });
                vm.Logs.Add(new CrossJobLogEntryViewModel(new JobLogEntry
                {
                    Id = 1,
                    JobGroup = "營運",
                    JobName = "SampleJob",
                    FireTimeUtc = DateTime.UtcNow,
                    RunTimeMs = 123,
                    EventId = 203,
                    ExitCode = 1
                }));

                var win = new ExecutionHistoryWindow(vm, store);
                try
                {
                    Assert.EndsWith(" — 執行紀錄查詢", win.Title);
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(1180, 740));
                        content.Arrange(new Rect(0, 0, 1180, 740));
                        content.UpdateLayout();
                    }

                    var grid = (DataGrid)win.FindName("ExecutionLogsGrid");
                    var headers = grid.Columns.Select(c => c.Header?.ToString()).ToList();
                    Assert.Equal(new[] { "時間", "群組", "名稱", "事件", "說明", "結束代碼", "耗時" }, headers);

                    var timeRangeCombo = (ComboBox)win.FindName("TimeRangeComboBox");
                    System.Windows.Data.BindingOperations.GetBindingExpression(timeRangeCombo, ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(timeRangeCombo, System.Windows.Controls.Primitives.Selector.SelectedItemProperty)?.UpdateTarget();
                    Assert.Equal(LogTimeRangeHelper.Last24Hours, timeRangeCombo.SelectedItem);
                    Assert.Equal(LastResultKind.Failed, vm.Logs[0].ResultKind);
                    Assert.Equal("執行失敗", vm.Logs[0].EventTitle);

                    win.Width = 1280;
                    grid.Columns[0].Width = new DataGridLength(260);
                }
                finally
                {
                    win.Close();
                }

                var reloaded = new ExecutionHistoryWindow(new ExecutionHistoryViewModel(), store);
                try
                {
                    Assert.Equal(1280, reloaded.Width);
                    var reloadedGrid = (DataGrid)reloaded.FindName("ExecutionLogsGrid");
                    Assert.Equal(260, reloadedGrid.Columns[0].Width.DisplayValue);
                }
                finally
                {
                    reloaded.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task A4_SingleJobLogViews_ContainTimeRangeSelectorDefaultingToLast7Days_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A4_SingleLogs_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var addVm = new AddJobViewModel(new JobItemViewModel { JobGroup = "G", JobName = "N" }, null, store);
                var addWin = new AddJobWindow(addVm, store);
                var logWin = new LogViewerWindow("G", "N", null, store);
                try
                {
                    addVm.SelectedTabIndex = 4;
                    addWin.ApplyTemplate();
                    if (addWin.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(900, 780));
                        content.Arrange(new Rect(0, 0, 900, 780));
                        content.UpdateLayout();
                    }

                    var historyCombo = (ComboBox)addWin.FindName("HistoryTimeRangeComboBox");
                    var logCombo = (ComboBox)logWin.FindName("TimeRangeComboBox");
                    System.Windows.Data.BindingOperations.GetBindingExpression(historyCombo, ItemsControl.ItemsSourceProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(historyCombo, System.Windows.Controls.Primitives.Selector.SelectedItemProperty)?.UpdateTarget();

                    Assert.Equal(LogTimeRangeHelper.Last7Days, historyCombo.SelectedItem);
                    Assert.Equal(LogTimeRangeHelper.Last7Days, logCombo.SelectedItem);
                    Assert.Equal(4, historyCombo.Items.Count);
                    Assert.Equal(4, logCombo.Items.Count);
                }
                finally
                {
                    addWin.Close();
                    logWin.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task B13_MainWindowContextMenu_HasViewLastOutputCommandBinding_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"B13_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var grid = (DataGrid)win.FindName("JobsDataGrid");
                    var contextMenuSetter = grid.RowStyle.Setters
                        .OfType<Setter>()
                        .First(s => s.Property == FrameworkElement.ContextMenuProperty);
                    var menu = Assert.IsType<ContextMenu>(contextMenuSetter.Value);
                    var menuItem = menu.Items
                        .OfType<MenuItem>()
                        .FirstOrDefault(m => string.Equals(m.Header?.ToString(), "查看最近一次輸出(_O)", StringComparison.Ordinal));

                    Assert.NotNull(menuItem);
                    var binding = System.Windows.Data.BindingOperations.GetBinding(menuItem!, MenuItem.CommandProperty);
                    Assert.NotNull(binding);
                    Assert.Equal("PlacementTarget.Tag.ViewLastOutputCommand", binding!.Path.Path);

                    if (win.DataContext is MainViewModel vm)
                    {
                        await vm.DisposeAsync();
                    }
                }
                finally
                {
                    win.Close();
                }

                var addWin = new AddJobWindow(new AddJobViewModel(new JobItemViewModel { JobGroup = "G", JobName = "N" }, null, store), store);
                try
                {
                    var scroller = addWin.DetailsView.OutputScroll;
                    Assert.NotNull(scroller);
                }
                finally
                {
                    addWin.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task m1_SystemJobsGrid_FitsBackupNameAndShowsFullTruncatedText_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"m1-{Guid.NewGuid():N}.json"));
            var job = new SystemJobStatusItemDto
            {
                Name = "System_DatabaseBackup",
                LastResult = "(本次啟動後尚未執行)",
                LastMessage = new string('測', 100)
            };
            var vm = new SystemStatusViewModel();
            vm.ApplyStatus(new SystemStatusDto { SystemJobs = { job } });
            var win = new SystemStatusWindow(vm, store) { DataContext = null };
            try
            {
                var grid = (DataGrid)win.FindName("SystemJobsGrid");
                win.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                win.DataContext = vm;
                win.UpdateLayout();

                var name = Assert.Single(FindVisualChildren<TextBlock>(grid), t => t.Text == job.Name);
                Assert.True(name.ActualWidth > 0);
                Assert.False(Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(name));

                foreach (var text in new[] { job.LastResult, job.LastMessage })
                {
                    var cell = Assert.Single(FindVisualChildren<TextBlock>(grid), t => t.Text == text);
                    Assert.True(cell.ActualWidth > 0);
                    var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                        binder: null, args: new object[] { true }, culture: null)!;
                    cell.RaiseEvent(opening);
                    if (Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(cell))
                    {
                        Assert.False(opening.Handled);
                        Assert.Equal(text, cell.ToolTip);
                    }
                    else
                    {
                        Assert.True(opening.Handled);
                    }
                }

                double messageWidth = grid.Columns[^1].ActualWidth;
                Assert.True(messageWidth >= 100);
                win.Width += 200;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                win.UpdateLayout();
                Assert.True(grid.Columns[^1].ActualWidth > messageWidth,
                    $"Grid width {grid.ActualWidth}, message width {messageWidth} → {grid.Columns[^1].ActualWidth}");
            }
            finally
            {
                win.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    [Fact]
    public async Task m1b_SystemJobsGrid_FitsAllSixColumnsAtRestored880AndMaximized_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"m1b-{Guid.NewGuid():N}.json"));
            store.Update(data => data.Windows["SystemStatusWindow"] = new WindowLayoutSetting { Width = 880, Height = 700 });
            using var api = new SchedulerApiService("http://127.0.0.1:1/");
            var vm = new SystemStatusViewModel(api, new FakeStaStartupService(), @"C:\Demo\Scheduler.Api.exe");
            var row = new SystemJobStatusRowViewModel
            {
                Name = "System_DatabaseBackup",
                Enabled = true,
                Schedule = "每天 03:30",
                NextFireTimeDisplay = "2026/12/13 03:30:00",
                LastRunTimeDisplay = "2026/12/13 03:30:00",
                LastResult = "(本次啟動後尚未執行)",
                LastMessage = new string('測', 200)
            };
            vm.SystemJobs.Add(row);
            var win = new SystemStatusWindow(vm, store) { DataContext = null };
            try
            {
                Assert.Equal(880, win.Width);
                win.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                win.DataContext = vm;
                var grid = (DataGrid)win.FindName("SystemJobsGrid");
                var expected = new[] { row.Name, "啟用", row.Schedule, row.NextFireTimeDisplay, row.LastRunTimeDisplay, row.LastResult };

                void CheckColumns()
                {
                    win.UpdateLayout();
                    for (int i = 0; i < expected.Length; i++)
                    {
                        var column = grid.Columns[i];
                        var text = Assert.IsType<TextBlock>(column.GetCellContent(row));
                        Assert.Equal(expected[i], text.Text);
                        Assert.True(text.ActualWidth > 0 && !Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(text),
                            $"{column.Header} / {text.Text} at {text.ActualWidth:F1} DIP");
                        var position = text.TranslatePoint(new Point(), grid);
                        Assert.InRange(position.X + text.ActualWidth, 1, grid.ActualWidth + 1);
                    }
                }

                Assert.Equal(880, win.ActualWidth, precision: 0);
                CheckColumns();
                var message = Assert.IsType<TextBlock>(grid.Columns[^1].GetCellContent(row));
                Assert.True(Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.IsTextTruncated(message));
                Assert.True(Scheduler.Ui.Controls.TruncatedTextToolTipBehavior.GetAutoToolTipWhenTruncated(message));
                double normalMessageWidth = grid.Columns[^1].ActualWidth;

                win.WindowState = WindowState.Maximized;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                CheckColumns();
                Assert.True(grid.Columns[^1].ActualWidth > normalMessageWidth);
            }
            finally
            {
                win.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    [Fact]
    public async Task A13_SystemStatusWindow_ConstructsAllThreeSectionsAndVersionParallel_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A13_Win_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var vm = new SystemStatusViewModel(new SchedulerApiService(new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5196/") }));
                vm.ApplyStatus(new SystemStatusDto
                {
                    ApiVersion = "2026.12.11+oldhash",
                    StartedAtUtc = DateTime.UtcNow.AddHours(-2),
                    ProcessId = 4321,
                    WorkingSetMB = 88.5,
                    Database = new DatabaseStatusDto { Path = "C:\\data\\quartz.db", SizeMB = 12.3, WalSizeMB = 0.4, FreeDiskMB = 10240.0 },
                    Jobs = new JobsSummaryStatusDto { Total = 10, Enabled = 8, Disabled = 2, Running = 1 },
                    SystemJobs =
                    {
                        new SystemJobStatusItemDto { Name = "System_LogCleanup", Enabled = true, Schedule = "每天 03:00", LastResult = "(本次啟動後尚未執行)" },
                        new SystemJobStatusItemDto { Name = "System_DatabaseBackup", Enabled = true, Schedule = "每天 03:30", LastResult = "成功", LastMessage = "quartz.db，12.3 MB", BackupDirectory = "C:\\data\\backups", BackupCount = 3 }
                    }
                });

                var win = new SystemStatusWindow(vm, store);
                try
                {
                    Assert.EndsWith(" — 系統狀態", win.Title);
                    Assert.StartsWith("2026.12.18", vm.UiVersion, StringComparison.Ordinal);
                    Assert.Equal("2026.12.11+oldhash", vm.ApiVersion);
                    Assert.Equal(2, vm.SystemJobs.Count);

                    var openBtn = (Wpf.Ui.Controls.Button)win.FindName("OpenBackupFolderButton");
                    System.Windows.Data.BindingOperations.GetBindingExpression(openBtn, UIElement.VisibilityProperty)?.UpdateTarget();
                    Assert.Equal(Visibility.Visible, openBtn.Visibility);
                    Assert.NotNull(win.FindName("StartupTaskGroupBox"));

                    win.Width = 960;
                }
                finally
                {
                    win.Close();
                }

                var reloaded = new SystemStatusWindow(new SystemStatusViewModel(), store);
                try
                {
                    Assert.Equal(960, reloaded.Width);
                }
                finally
                {
                    reloaded.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task A8_MainWindow_StartApiButtonBindings_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A8_MainWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var win = new MainWindow(store);
                try
                {
                    var vm = Assert.IsType<MainViewModel>(win.DataContext);
                    var startBtn = (Wpf.Ui.Controls.Button)win.FindName("StartLocalApiButton");
                    var statusText = (TextBlock)win.FindName("StatusBarMessageText");

                    vm.LocalApiExePath = "C:\\fake\\Scheduler.Api.exe";
                    vm.ConnectionVisualState = "Disconnected";

                    System.Windows.Data.BindingOperations.GetBindingExpression(startBtn, UIElement.VisibilityProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(startBtn, System.Windows.Controls.ContentControl.ContentProperty)?.UpdateTarget();
                    Assert.Equal(Visibility.Visible, startBtn.Visibility);
                    Assert.Equal("啟動 API", startBtn.Content);

                    vm.StatusBarMessage = "API 未在 30 秒內回應";
                    System.Windows.Data.BindingOperations.GetBindingExpression(statusText, TextBlock.TextProperty)?.UpdateTarget();
                    Assert.Equal("API 未在 30 秒內回應", statusText.Text);

                    await vm.DisposeAsync();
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
    public async Task A9_SystemStatusWindow_StartupControlsAndButtons_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A9_SysWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var startup = new FakeStaStartupService();
                using var localApi = new SchedulerApiService("http://127.0.0.1:5196/");
                var vm = new SystemStatusViewModel(localApi, startup, @"C:\App\api\Scheduler.Api.exe");
                var win = new SystemStatusWindow(vm, store);
                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(880, 700));
                        content.Arrange(new Rect(0, 0, 880, 700));
                        content.UpdateLayout();
                    }

                    var statusText = (TextBlock)win.FindName("StartupStatusTextBlock");
                    var regBtn = (Wpf.Ui.Controls.Button)win.FindName("RegisterStartupButton");
                    var unregBtn = (Wpf.Ui.Controls.Button)win.FindName("UnregisterStartupButton");

                    System.Windows.Data.BindingOperations.GetBindingExpression(statusText, TextBlock.TextProperty)?.UpdateTarget();
                    System.Windows.Data.BindingOperations.GetBindingExpression(regBtn, System.Windows.Controls.ContentControl.ContentProperty)?.UpdateTarget();

                    Assert.Equal("已註冊（登入時啟動，每 5 分鐘檢查）", statusText.Text);
                    Assert.Equal("更新自動啟動", regBtn.Content);
                    Assert.True(regBtn.IsEnabled);
                    Assert.True(unregBtn.IsEnabled);
                }
                finally
                {
                    win.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private sealed class FakeStaStartupService : IStartupTaskService
    {
        public StartupTaskQueryResult QueryStatus(string? currentApiExePath)
            => new(true, @"C:\Old\Scheduler.Api.exe", true);
        public Task<StartupTaskScriptResult> RegisterOrUpdateAsync(string apiExePath)
            => Task.FromResult(new StartupTaskScriptResult(true, 0, "ok"));
        public Task<StartupTaskScriptResult> UnregisterAsync(string apiExePath)
            => Task.FromResult(new StartupTaskScriptResult(true, 0, "ok"));
    }

    [Fact]
    public async Task m4_SystemStatusShowsLegacyNameAndUpdateAction_OnSta()
    {
        await RunOnStaAsync(async () =>
        {
            const string path = @"C:\Demo\報表API\Scheduler.Api.exe";
            using var api = new SchedulerApiService("http://127.0.0.1:1/");
            var manager = new StartupTaskManager(AppContext.BaseDirectory,
                name => name == StartupTaskManager.LegacyTaskName
                    ? $"<Task><Actions><Exec><Command>{path}</Command></Exec></Actions></Task>"
                    : null,
                (_, _) => throw new InvalidOperationException("Unexpected script execution"));
            var vm = new SystemStatusViewModel(api, manager, path);
            var store = new UiSettingsStore(Path.Combine(Path.GetTempPath(), $"m4-{Guid.NewGuid():N}.json"));
            var win = new SystemStatusWindow(vm, store);
            try
            {
                win.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                win.UpdateLayout();
                var name = Assert.IsType<TextBlock>(win.FindName("StartupTaskNameTextBlock"));
                var update = Assert.IsType<Wpf.Ui.Controls.Button>(win.FindName("RegisterStartupButton"));
                Assert.Equal(StartupTaskManager.LegacyTaskName, name.Text);
                Assert.Equal("更新自動啟動", update.Content);
            }
            finally
            {
                win.Close();
                File.Delete(store.FilePath);
            }
        });
    }

    [Fact]
    public async Task A10_WindowsImportWindow_DisableCheckBoxVisibilityAndDefault_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A10_WinImport_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var vm = new WindowsImportViewModel(new SchedulerApiService("http://127.0.0.1:59999/"));
                var win = new WindowsImportWindow(vm);
                try
                {
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(1280, 880));
                        content.Arrange(new Rect(0, 0, 1280, 880));
                        content.UpdateLayout();
                    }

                    var checkBox = (CheckBox)win.FindName("DisableOriginalTasksCheckBox");
                    Assert.NotNull(checkBox);
                    Assert.Equal("匯入成功後停用 Windows 中的原工作", checkBox.Content?.ToString());
                    Assert.False(checkBox.IsChecked == true);
                    Assert.Equal(Visibility.Visible, checkBox.Visibility);

                    vm.SelectedSourceTabIndex = 1;
                    System.Windows.Data.BindingOperations.GetBindingExpression(checkBox, UIElement.VisibilityProperty)?.UpdateTarget();
                    Assert.Equal(Visibility.Collapsed, checkBox.Visibility);
                }
                finally
                {
                    win.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task A14_TimelineWindow_500Jobs5000Points_VirtualizedConstruction_OnSta()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"A14_Timeline_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var store = new UiSettingsStore(Path.Combine(tempDir, "ui-settings.json"));

        try
        {
            await RunOnStaAsync(async () =>
            {
                var startUtc = DateTime.UtcNow;
                var endUtc = startUtc.AddHours(24);
                var items = new List<UpcomingOccurrenceDto>(5000);
                for (int jobIdx = 0; jobIdx < 500; jobIdx++)
                {
                    for (int occ = 0; occ < 10; occ++)
                    {
                        items.Add(new UpcomingOccurrenceDto
                        {
                            JobGroup = $"Group_{jobIdx % 5}",
                            JobName = $"Job_{jobIdx:D3}",
                            TriggerName = "T1",
                            TriggerDescription = "每天固定間隔",
                            FireTimeUtc = startUtc.AddMinutes((occ * 120) + (jobIdx % 60))
                        });
                    }
                }

                var vm = new TimelineViewModel(null, new[] { "Group_0", "Group_1" });
                vm.ApplyResponse(new UpcomingScheduleResponse
                {
                    FromUtc = startUtc,
                    ToUtc = endUtc,
                    Truncated = true,
                    Items = items
                });

                var win = new TimelineWindow(vm, store);
                try
                {
                    Assert.EndsWith(" — 未來排程時間軸", win.Title);
                    win.ApplyTemplate();
                    if (win.Content is FrameworkElement content)
                    {
                        content.Measure(new Size(1220, 760));
                        content.Arrange(new Rect(0, 0, 1220, 760));
                        content.UpdateLayout();
                    }

                    var listBox = (ListBox)win.FindName("TimelineListBox");
                    Assert.True(VirtualizingPanel.GetIsVirtualizing(listBox));
                    Assert.Equal(500, vm.Rows.Count);
                    Assert.Equal(TimelineViewModel.Future24Hours, vm.SelectedHorizon);
                    var histogram = Assert.IsType<Scheduler.Ui.Controls.TimelineHistogramCanvas>(win.FindName("HistogramCanvas"));
                    var labels = histogram.Children.OfType<TextBlock>().ToList();
                    Assert.Equal(7, labels.Count);
                    Assert.Equal(startUtc.ToLocalTime().ToString("MM/dd HH:mm"), labels[0].Text);
                    Assert.Equal(endUtc.ToLocalTime().ToString("MM/dd HH:mm"), labels[^1].Text);

                    win.Width = 1320;
                }
                finally
                {
                    win.Close();
                }

                var reloaded = new TimelineWindow(new TimelineViewModel(), store);
                try
                {
                    Assert.Equal(1320, reloaded.Width);
                }
                finally
                {
                    reloaded.Close();
                }

                await Task.CompletedTask;
            });
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task A2_BatchResultWindow_ShowsAllRowsOnSta()
    {
        await RunOnStaAsync(() =>
        {
            var rows = Enumerable.Range(1, 40).Select(i => $"Demo.Job{i}：成功").ToArray();
            var win = new BatchResultWindow("批次執行結果", "成功 40 筆", rows);
            try
            {
                var list = Assert.IsType<ListBox>(win.FindName("ResultList"));
                Assert.Equal(rows, list.Items.Cast<string>());
            }
            finally
            {
                win.Close();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void B14_SaveChangesPrompt_ConstructsAndOffersAllThreeChoicesOnSta()
    {
        RunOnSta(() =>
        {
            var window = AddJobWindow.CreateSaveChangesPrompt(_ => { });
            try
            {
                var grid = Assert.IsType<Grid>(window.Content);
                var controls = Assert.Single(grid.Children.OfType<StackPanel>());
                var buttons = controls.Children.OfType<Wpf.Ui.Controls.Button>().ToArray();
                Assert.Equal(new[] { "儲存變更", "捨棄變更", "返回編輯" }, buttons.Select(button => button.Content?.ToString()));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void A1_GroupRenamePrompt_ConstructsWithCurrentGroupOnSta()
    {
        RunOnSta(() =>
        {
            var window = MainViewModel.CreateGroupRenamePrompt(@"營運\報表", _ => { });
            try
            {
                var grid = Assert.IsType<Grid>(window.Content);
                Assert.Equal(@"營運\報表", Assert.Single(grid.Children.OfType<TextBox>()).Text);
                var panel = Assert.Single(grid.Children.OfType<StackPanel>());
                Assert.Equal(new[] { "確定", "取消" },
                    panel.Children.OfType<Wpf.Ui.Controls.Button>().Select(button => button.Content?.ToString()));
            }
            finally
            {
                window.Close();
            }
        });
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

    private sealed class PreviewHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => respond(request);
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u5_MondayPreviewShowsFirstDateOnce_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var reply = new TaskCompletionSource<HttpResponseMessage>();
            int calls = 0;
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
            {
                calls++;
                return reply.Task;
            })) { BaseAddress = new Uri("http://localhost/") });
            var folder = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(folder.FullName, "prefs.json"));
            var vm = new EditTriggerViewModel(null, api, store)
                { IsOneTime = false, IsWeekly = true, WeekMon = true, ShowAdvancedSettings = true };
            var window = new EditTriggerWindow(vm);
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 840, 760), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = (Button)window.FindName("PreviewButton");
                var save = (Button)window.FindName("SaveButton");
                var before = save.TranslatePoint(default, window);
                var pending = vm.PreviewCommand.ExecuteAsync(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(button.IsEnabled);
                Assert.False(vm.PreviewCommand.CanExecute(null));
                Assert.Equal("預覽中…", ((TextBlock)button.Content).Text);
                Assert.Equal(1, calls);
                var monday = new DateTime(2030, 1, 7, 9, 0, 0);
                reply.SetResult(new HttpResponseMessage
                {
                    Content = JsonContent.Create(new TriggerPreviewResponse
                    {
                        NextFireTimesLocal = Enumerable.Range(0, 10).Select(i => monday.AddDays(i * 7)).ToList()
                    })
                });
                await pending;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var scroll = (ScrollViewer)window.FindName("TriggerEditorScroll");
                var list = (ListBox)window.FindName("PreviewList");
                var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.Equal("2030/01/07 09:00:00", first.Content);
                Assert.InRange(first.TranslatePoint(default, scroll).Y, -1, scroll.ActualHeight - first.ActualHeight + 1);
                Assert.Equal(before, save.TranslatePoint(default, window));
                Assert.True(button.IsEnabled);
                Assert.True(button.IsFocused);
            }
            finally { window.Close(); folder.Delete(true); }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u6_FirstOutputAcrossThreeHistoryViews_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var logs = new[]
            {
                new JobLogEntry { JobGroup = "G", JobName = "N", Id = 1, EventId = 203, ExitCode = 7,
                    RunTimeMs = 54, HasOutput = true, ErrorMessage = new string('x', 3000) },
                new JobLogEntry { JobGroup = "G", JobName = "N", Id = 2, EventId = 201, ExitCode = 0, HasOutput = true }
            };
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                return Task.FromResult(new HttpResponseMessage
                {
                    Content = path.EndsWith("/output")
                        ? JsonContent.Create(path.EndsWith("/1/output")
                            ? new JobLogOutputDto { StdErr = "Missing input file" }
                            : new JobLogOutputDto { StdOut = "OK", StdErr = "secondary" })
                        : JsonContent.Create(logs)
                });
            })) { BaseAddress = new Uri("http://localhost/") });
            var folder = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(folder.FullName, "prefs.json"));
            var model = new AddJobViewModel(new JobItemViewModel { JobGroup = "G", JobName = "N" }, api, store)
                { SelectedTabIndex = 4 };
            var area = new Rect(0, 0, width, height);
            foreach (var (window, name) in new (Window, string)[]
            {
                (new AddJobWindow(model, store), "HistoryLogsGrid"),
                (new ExecutionHistoryWindow(new ExecutionHistoryViewModel(api), store), "ExecutionLogsGrid"),
                (new LogViewerWindow("G", "N", api, store), "LogsGrid")
            })
            {
                try
                {
                    WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, window.Width, window.Height), area, area);
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var grid = (DataGrid)window.FindName(name);
                    var detail = (Scheduler.Ui.Controls.LogDetail)window.FindName("DetailsView");
                    var scroll = detail.OutputScroll;
                    if (window is AddJobWindow && model.Logs.Count == 0)
                        foreach (var log in logs) model.Logs.Add(new JobLogEntryViewModel(log));
                    Assert.Equal(2, grid.Items.Count);
                    grid.SelectedIndex = 0;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Equal("執行失敗 · 結束碼 7 · 54 毫秒", detail.Summary.Text);
                    Assert.Equal("Missing input file", detail.StdErrBox.Text);
                    Assert.True(detail.StdErrBox.IsVisible);
                    Assert.Equal(Visibility.Collapsed, detail.StandardOutput.Visibility);
                    Assert.InRange(detail.StdErrBox.TranslatePoint(default, scroll).Y, 0, scroll.ActualHeight - detail.StdErrBox.ActualHeight);
                    scroll.ScrollToBottom();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(scroll.VerticalOffset > 0);
                    grid.SelectedIndex = 1;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.Equal(0, scroll.VerticalOffset);
                    Assert.Equal("OK", detail.StdOutBox.Text);
                    Assert.True(detail.StdOutBox.TranslatePoint(default, scroll).Y < detail.StdErrBox.TranslatePoint(default, scroll).Y);
                }
                finally { window.Close(); }
            }
            folder.Delete(true);
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u7_OnlyLatestJsonPreviewCountsSelectedRows_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var requests = new List<TaskCompletionSource<HttpResponseMessage>>();
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(request =>
            {
                Assert.Contains("dryRun=true", request.RequestUri!.Query);
                var pending = new TaskCompletionSource<HttpResponseMessage>();
                requests.Add(pending);
                return pending.Task;
            })) { BaseAddress = new Uri("http://localhost/") });
            var package = new JobExportPackage();
            for (int i = 0; i < 9; i++) package.Jobs.Add(new JobExportItem { JobName = $"Demo{i}" });
            var vm = new JsonImportViewModel(package, api);
            var folder = Directory.CreateTempSubdirectory();
            var window = new JsonImportWindow(vm, new UiSettingsStore(Path.Combine(folder.FullName, "prefs.json")));
            async Task Reply(int index, Task preview, params string[] actions)
            {
                var result = new JobImportResult { DryRun = true };
                for (int i = 0; i < 9; i++)
                    result.Details.Add(new JobImportDetail { Action = actions[Math.Min(i, actions.Length - 1)], Message = "排程已存在。" });
                requests[index].SetResult(new HttpResponseMessage { Content = JsonContent.Create(result) });
                await preview.WaitAsync(TimeSpan.FromSeconds(5));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            try
            {
                var area = new Rect(0, 0, width, height);
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 960, 640), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var confirm = (Button)window.FindName("ImportConfirmButton");
                var counts = (TextBlock)window.FindName("PreviewCounts");
                Assert.False(confirm.IsEnabled);
                await Reply(0, vm.CurrentPreview, "略過");
                Assert.Equal("已選 9 · 將匯入 0 · 略過 9", counts.Text);
                Assert.False(confirm.IsEnabled);
                await vm.ExecuteImportCommand.ExecuteAsync(null);
                Assert.Single(requests);
                vm.SelectedConflictMode = JsonImportViewModel.ModeCreateOnly;
                var stale = vm.CurrentPreview;
                vm.SelectedConflictMode = JsonImportViewModel.ModeOverwrite;
                vm.Items[0].IsSelected = false;
                Assert.False(confirm.IsEnabled);
                await Reply(2, vm.CurrentPreview, "覆蓋");
                Assert.True(confirm.IsEnabled);
                await Reply(1, stale, "驗證失敗");
                Assert.Equal("已選 8 · 將匯入 8 · 略過 0", counts.Text);
                Assert.True(confirm.IsEnabled);
                vm.SelectedConflictMode = JsonImportViewModel.ModeSkipExisting;
                Assert.False(confirm.IsEnabled);
                await Reply(3, vm.CurrentPreview, "驗證失敗", "新增", "略過");
                Assert.Contains("排程已存在", vm.Items[0].PreviewStatus);
                Assert.False(vm.Items[0].CanSelect);
                Assert.Equal("已選 8 · 將匯入 1 · 略過 7", counts.Text);
                vm.Items[1].IsSelected = false;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("已選 7 · 將匯入 0 · 略過 7", counts.Text);
                Assert.False(confirm.IsEnabled);
            }
            finally { window.Close(); folder.Delete(true); }
        });
    }
    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u8_ConnectionTextHasReadableContrast_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var window = new MainWindow(store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1600, 900), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var label = (TextBlock)window.FindName("ConnectionText");
                var model = (MainViewModel)window.DataContext;
                var background = Assert.IsType<SolidColorBrush>(window.Background).Color;
                foreach (var (state, text) in new[] { ("Connecting", "連線中..."), ("Connected", "已連線"), ("Disconnected", "未連線") })
                {
                    model.ConnectionVisualState = state;
                    model.ApiStatusText = text;
                    Assert.Equal(text, label.Text);
                    Assert.Same(label.FindResource("TextFillColorPrimaryBrush"), label.Foreground);
                    var ink = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
                    var alpha = ink.A / 255d;
                    double Channel(byte c, byte b)
                    {
                        var value = (alpha * c + (1 - alpha) * b) / 255;
                        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
                    }
                    double Luminance(Color c) => .2126 * Channel(c.R, background.R)
                        + .7152 * Channel(c.G, background.G) + .0722 * Channel(c.B, background.B);
                    Assert.True((Luminance(background) + .05) / (Luminance(ink) + .05) >= 4.5, background.ToString());
                }
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }
    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u9_AutomationNamesSurviveInput_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var main = new MainWindow(store);
            var model = new AddJobViewModel(null, null, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var search = (TextBox)main.FindName("SearchTextBox");
                var peer = new TextBoxAutomationPeer(search);
                Assert.Equal("搜尋排程", peer.GetName());
                search.Text = "訂單";
                Assert.Equal("搜尋排程", peer.GetName());
                foreach (var field in new[] { "JobName", "JobGroup", "Description", "FileName", "Arguments", "WorkingDirectory" })
                {
                    if (field == "FileName") model.SelectedTabIndex = 2;
                    window.UpdateLayout();
                    var input = (TextBox)window.FindName(field + "Input");
                    var inputPeer = new TextBoxAutomationPeer(input);
                    var name = inputPeer.GetName();
                    Assert.False(string.IsNullOrWhiteSpace(name));
                    input.SetCurrentValue(TextBox.TextProperty, "test");
                    Assert.Equal(name, inputPeer.GetName());
                }
                Assert.Equal("瀏覽執行檔", new ButtonAutomationPeer((Button)window.FindName("BrowseFileButton")).GetName());
                Assert.Equal("瀏覽工作目錄", new ButtonAutomationPeer((Button)window.FindName("BrowseWorkingDirButton")).GetName());
            }
            finally
            {
                main.Close();
                window.MarkSavedAndClosing();
                window.Close();
                directory.Delete(true);
            }
        });
    }
    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u10_PrimaryActionAndIdentityAccessKeys_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var model = new AddJobViewModel(null, null, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = (Button)window.FindName("SaveButton");
                Assert.Equal("建立排程", button.Content);
                var name = (TextBox)window.FindName("JobNameInput");
                var group = (TextBox)window.FindName("JobGroupInput");
                var scope = PresentationSource.FromVisual(window);
                group.Focus();
                AccessKeyManager.ProcessKey(scope, "M", false);
                Assert.True(name.IsKeyboardFocused);
                name.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                Assert.True(group.IsKeyboardFocused);
                name.Focus();
                AccessKeyManager.ProcessKey(scope, "G", false);
                Assert.True(group.IsKeyboardFocused);
                name.IsEnabled = false;
                AccessKeyManager.ProcessKey(scope, "M", false);
                Assert.False(name.IsKeyboardFocused);
                model.IsEditMode = true;
                Assert.Equal("儲存變更", button.Content);
                model.IsImportPreviewMode = true;
                Assert.Equal("確定", button.Content);
            }
            finally
            {
                window.MarkSavedAndClosing();
                window.Close();
                directory.Delete(true);
            }
        });
    }
    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u11_TriggerActionsFollowSelection_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var model = new AddJobViewModel(null, null, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                model.Triggers.Clear();
                model.SelectedTabIndex = 1;
                window.UpdateLayout();
                var grid = FindDescendants<DataGrid>(window).Single(g => g.ItemsSource == model.Triggers);
                Assert.Same(model.EditTriggerCommand, grid.InputBindings.OfType<MouseBinding>().Single().Command);
                Button ActionButton(ICommand command) =>
                    FindDescendants<Button>(window).Single(b => b.Command == command);
                var add = ActionButton(model.AddTriggerCommand);
                var edit = ActionButton(model.EditTriggerCommand);
                var delete = ActionButton(model.DeleteTriggerCommand);
                Assert.True(add.IsEnabled);
                Assert.False(edit.IsEnabled);
                Assert.False(delete.IsEnabled);
                model.Triggers.Add(new TriggerDto());
                Assert.False(edit.IsEnabled);
                grid.SelectedIndex = 0;
                Assert.True(edit.IsEnabled);
                Assert.True(delete.IsEnabled);
                model.DeleteTriggerCommand.Execute(null);
                Assert.Empty(model.Triggers);
                Assert.Null(model.SelectedTrigger);
                Assert.False(edit.IsEnabled);
                Assert.False(delete.IsEnabled);
                Assert.True(add.IsEnabled);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }
    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u12_ActionExamplesAndTemplateValues_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var model = new AddJobViewModel(null, null, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                model.SelectedTabIndex = 2;
                window.UpdateLayout();
                var file = (Wpf.Ui.Controls.TextBox)window.FindName("FileNameInput");
                var args = (Wpf.Ui.Controls.TextBox)window.FindName("ArgumentsInput");
                var folder = (Wpf.Ui.Controls.TextBox)window.FindName("WorkingDirectoryInput");
                Assert.Contains("cmd.exe", file.PlaceholderText);
                Assert.Contains("/c echo Hello", args.PlaceholderText);
                Assert.Equal(new[] { "執行檔", "引數", "開始於（工作目錄）" },
                    new[] { file, args, folder }.Select(input => new TextBoxAutomationPeer(input).GetName()));
                foreach (var key in new[] { "BrowseFileButton", "BrowseWorkingDirButton" })
                {
                    var browse = (Button)window.FindName(key);
                    Assert.Equal(80, browse.ActualWidth);
                    Assert.Equal(8, browse.Margin.Left);
                }
                var template = ActionTemplateBuilder.BuildForFile(ActionTemplateKind.Batch, @"C:\Scripts\sync.bat");
                Assert.True(model.ApplyTemplateResult(template));
                Assert.Equal(template.FileName, file.Text);
                Assert.Equal(template.Arguments, args.Text);
                Assert.Equal(template.WorkingDirectory, folder.Text);
                folder.Clear();
                Assert.Equal(string.Empty, model.WorkingDirectory);
            }
            finally
            {
                window.MarkSavedAndClosing();
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u13_RetryDelayAndAdvancedValuesSurviveToggle_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var model = new AddJobViewModel(null, null, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                model.SelectedTabIndex = 3;
                model.SuccessExitCodes = "0,7";
                var delay = (TextBox)window.FindName("RetryDelaySecondsInput");
                Assert.False(delay.IsEnabled);
                model.RetryCount = 1;
                Assert.True(delay.IsEnabled);
                Assert.Equal("60", delay.Text);
                Assert.Equal("0,7", model.SuccessExitCodes);
                window.UpdateLayout();
                var save = (Button)window.FindName("SaveButton");
                Assert.True(save.IsVisible);
                Assert.InRange(save.TranslatePoint(new Point(0, save.ActualHeight), window).Y, 32, height);
            }
            finally
            {
                window.MarkSavedAndClosing();
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u14_HistorySkipsAdvancedToggleAndKeepsPreference_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            using var api = new SchedulerApiService("http://127.0.0.1:1/");
            var model = new AddJobViewModel(new JobItemViewModel { JobGroup = "G", JobName = "N" }, api, store);
            var window = new AddJobWindow(model, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 900, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Null(window.FindName("ShowAdvancedSettingsCheckBox"));
                model.SelectedTabIndex = 4;
                window.UpdateLayout();
                Assert.True(((Button)window.FindName("HistoryCloseButton")).IsVisible);
                model.SelectedTabIndex = 3;
                window.UpdateLayout();
                Assert.True(((FrameworkElement)window.FindName("AdvancedJobSettingsPanel")).IsVisible);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u15_EscapeClosesCalendarBeforeDialog_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var windowsImport = new WindowsImportViewModel(null);
            windowsImport.LocalTasks.Add(new LocalWindowsTaskItemViewModel(new LocalWindowsTaskSummary { Name = "Demo" }));
            try
            {
                foreach (var dialog in new Window[]
                {
                    new AddJobWindow(new AddJobViewModel(null, null, store), store),
                    new EditTriggerWindow(new EditTriggerViewModel(null, null, store)),
                    new WindowsImportWindow(windowsImport),
                    new JsonImportWindow(new JsonImportViewModel(new JobExportPackage(), null), store),
                    new BatchResultWindow("結果", "結果", Array.Empty<string>())
                })
                {
                    WindowPlacementHelper.ApplyWorkArea(dialog, new Rect(0, 0, 900, 780), area, area);
                    string detail = "";
                    bool firstStep = true, closed = false;
                    dialog.ContentRendered += (_, _) =>
                    {
                        if (dialog is EditTriggerWindow)
                        {
                            var picker = (DatePicker)dialog.FindName("StartDatePicker");
                            picker.IsDropDownOpen = true;
                            var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
                            popup.Child.UpdateLayout();
                            var calendar = Keyboard.FocusedElement as UIElement ?? popup.Child;
                            detail = $"{popup.Child.GetType()} {calendar.GetType()} {picker.IsDropDownOpen}";
                            firstStep = picker.IsDropDownOpen;
                            calendar.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                                PresentationSource.FromVisual(calendar), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                            firstStep &= !picker.IsDropDownOpen && dialog.IsVisible;
                        }
                        if (dialog is AddJobWindow addJobWin)
                        {
                            bool prompted = false;
                            addJobWin.SaveChangesPromptHandler = _ =>
                            {
                                prompted = true;
                                return MessageBoxResult.No;
                            };
                            var description = (TextBox)dialog.FindName("DescriptionInput");
                            description.Focus();
                            System.Windows.Documents.EditingCommands.EnterParagraphBreak.Execute(null, description);
                            firstStep = description.Text.Contains('\n') && dialog.IsVisible;
                            AccessKeyManager.ProcessKey(PresentationSource.FromVisual(dialog), "\x1b", false);
                            firstStep &= prompted;
                        }
                        else
                        {
                            AccessKeyManager.ProcessKey(PresentationSource.FromVisual(dialog), "\x1b", false);
                        }
                        closed = !dialog.IsVisible;
                        if (!closed) dialog.Close();
                    };
                    Assert.False(dialog.ShowDialog());
                    Assert.True(firstStep, "first: " + dialog.GetType().Name + detail);
                    Assert.True(closed, "close: " + dialog.GetType().Name);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
            }
            finally
            {
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u16_SearchShortcutsShareQueryAndPaging_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var requests = new List<string>();
            var response = new TaskCompletionSource<HttpResponseMessage>();
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(request =>
            {
                requests.Add(request.RequestUri!.Query);
                return response.Task;
            })) { BaseAddress = new Uri("http://localhost/") });
            var vm = new ExecutionHistoryViewModel(api) { NameKeyword = "Demo", SelectedTimeRange = LogTimeRangeHelper.CustomRange };
            var window = new ExecutionHistoryWindow(vm, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1100, 780), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var button = (Button)window.FindName("SearchButton");
                Assert.Equal("查詢（Enter／F5）", button.ToolTip);
                Assert.Null(window.FindName("RefreshButton"));
                var name = (TextBox)window.FindName("NameFilterBox");
                var enter = name.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.Enter);
                var f5 = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.F5);
                async Task Reply(int count)
                {
                    response.SetResult(new HttpResponseMessage { Content = JsonContent.Create(
                        Enumerable.Range(1, count).Select(id => new JobLogEntry { Id = id }).ToArray()) });
                    await vm.SearchCommand.ExecutionTask!;
                    response = new TaskCompletionSource<HttpResponseMessage>();
                }
                await Reply(0);
                requests.Clear();
                foreach (var command in new[] { button.Command, enter.Command, f5.Command })
                {
                    Assert.Same(vm.SearchCommand, command);
                    Assert.True(command!.CanExecute(null));
                    command.Execute(null);
                    Assert.False(vm.SearchCommand.CanExecute(null));
                    await vm.SearchAsync();
                    await Reply(ExecutionHistoryViewModel.PageSize);
                }
                Assert.Equal(3, requests.Count);
                Assert.Contains("Demo", Assert.Single(requests.Distinct()));
                var page = vm.LoadMoreAsync();
                Assert.False(vm.SearchCommand.CanExecute(null));
                await Reply(0);
                await page;
                Assert.Contains("offset=200", requests.Last());
                Assert.False(vm.HasMorePages);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }

    [Theory]
    [InlineData(1280, 672)]
    [InlineData(2048, 1104)]
    public async Task u17_AuditDetailsFollowUniqueIdAcrossRefresh_OnSta(int width, int height)
    {
        await RunOnStaAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory();
            var store = new UiSettingsStore(Path.Combine(directory.FullName, "ui-settings.json"));
            var area = new Rect(0, 0, width, height);
            var time = new DateTime(2026, 12, 12, 1, 2, 3, DateTimeKind.Utc);
            AuditLogEntry Entry(int id) => new()
            {
                Id = id, EventId = 106, EventTimeUtc = time, Description = $"事件內容 {id}"
            };
            var rows = new List<AuditLogEntry> { Entry(2), Entry(1) };
            using var api = new SchedulerApiService(new HttpClient(new PreviewHandler(_ =>
                Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(rows) })))
                { BaseAddress = new Uri("http://localhost/") });
            var window = new SystemLogViewerWindow(api, store);
            try
            {
                WindowPlacementHelper.ApplyWorkArea(window, new Rect(0, 0, 1100, 600), area, area);
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var grid = (DataGrid)window.FindName("LogsGrid");
                var detail = (TextBlock)window.FindName("AuditDescription");
                Assert.EndsWith("管理記錄", window.Title);
                Assert.Equal(112, grid.Columns.Single(c => Equals(c.Header, "類型")).MinWidth);
                Assert.False(grid.IsKeyboardFocusWithin);
                Assert.Equal("事件內容 2", detail.Text);
                grid.SelectedIndex = 1;
                rows.Insert(0, Entry(3));
                var f5 = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.F5);
                ((RoutedCommand)f5.Command!).Execute(null, window);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(2, grid.SelectedIndex);
                Assert.Equal("事件內容 1", detail.Text);
            }
            finally
            {
                window.Close();
                directory.Delete(true);
            }
        });
    }
}
