using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class TimelineWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;
    private readonly DispatcherTimer _nowLineTimer;
    private double _lastHeaderRightPadding = 8.0;
    private double? _simulatedScrollbarWidth;
    private ScrollViewer? _subscribedScrollViewer;

    public TimelineWindow(TimelineViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal TimelineWindow(TimelineViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        DataContext = viewModel;
        Closed += (_, _) => viewModel.IsClosed = true;
        viewModel.RowsChanging += SavePoint;
        viewModel.RowsChanged += RestorePoint;
        viewModel.RowsChanged += OnRowsChangedSyncAlignment;
        SizeChanged += (_, _) => SyncHeaderAxisAlignment();
        TimelineListBox.SizeChanged += (_, _) => SyncHeaderAxisAlignment();
        viewModel.ApiService.TrackWindow(this, Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "TimelineWindow");

        _nowLineTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _nowLineTimer.Tick += (_, _) => viewModel.UpdateCurrentTime();

        Closed += (_, _) =>
        {
            viewModel.RowsChanging -= SavePoint;
            viewModel.RowsChanged -= RestorePoint;
            viewModel.RowsChanged -= OnRowsChangedSyncAlignment;
            if (_subscribedScrollViewer != null)
            {
                _subscribedScrollViewer.ScrollChanged -= TimelineScrollViewer_ScrollChanged;
                _subscribedScrollViewer = null;
            }
            _nowLineTimer.Stop();
            UiSettingsStore.SaveWindowSize(this, _settingsStore, "TimelineWindow");
        };
    }

    private void TimelineScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0 || e.ExtentHeightChange != 0)
        {
            SyncHeaderAxisAlignment();
        }
    }

    private void OnRowsChangedSyncAlignment() =>
        Dispatcher.InvokeAsync(() => SyncHeaderAxisAlignment(), DispatcherPriority.Background);

    /// <summary>
    /// #10：動態量測 ScrollViewer 與可視內容區寬度差，同步上方直方圖右側 Padding 以對齊多 DPI 與捲軸有無狀態。
    /// </summary>
    internal void SyncHeaderAxisAlignment(double? simulatedScrollbarWidth = null)
    {
        if (simulatedScrollbarWidth.HasValue)
        {
            _simulatedScrollbarWidth = Math.Max(0, simulatedScrollbarWidth.Value);
        }

        if (HeaderBorder == null || TimelineListBox == null) return;

        if (_subscribedScrollViewer == null && FindVisualChild<ScrollViewer>(TimelineListBox) is { } svToWatch)
        {
            _subscribedScrollViewer = svToWatch;
            _subscribedScrollViewer.ScrollChanged += TimelineScrollViewer_ScrollChanged;
        }

        double scrollbarWidth = 0;
        if (_simulatedScrollbarWidth.HasValue)
        {
            scrollbarWidth = _simulatedScrollbarWidth.Value;
        }
        else if (FindVisualChild<ScrollViewer>(TimelineListBox) is { } sv)
        {
            var presenter = FindVisualChild<ScrollContentPresenter>(sv);
            if (presenter != null && sv.ActualWidth > 0 && presenter.ActualWidth > 0)
            {
                scrollbarWidth = Math.Max(0, sv.ActualWidth - presenter.ActualWidth);
            }
            else if (sv.ComputedVerticalScrollBarVisibility == Visibility.Visible && sv.ViewportWidth > 0 && sv.ActualWidth > 0)
            {
                scrollbarWidth = Math.Max(0, sv.ActualWidth - sv.ViewportWidth);
            }
        }

        const double basePadding = 8.0;
        double targetRight = basePadding + scrollbarWidth;
        if (Math.Abs(targetRight - _lastHeaderRightPadding) > 0.1 || simulatedScrollbarWidth.HasValue)
        {
            _lastHeaderRightPadding = targetRight;
            HeaderBorder.Padding = new Thickness(basePadding, 6, targetRight, 6);
        }
    }

    internal void ClearSimulatedAlignmentForTest()
    {
        _simulatedScrollbarWidth = null;
        SyncHeaderAxisAlignment();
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

    private (string Group, string Name, DateTime Utc)? _savedPoint;

    private static Controls.TimelineRowCanvas? Track(DependencyObject parent)
    {
        if (parent is Controls.TimelineRowCanvas canvas) return canvas;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (Track(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }

    private void SavePoint()
    {
        _savedPoint = null;
        if (TimelineListBox.IsKeyboardFocusWithin &&
            Keyboard.FocusedElement is System.Windows.Controls.ListBoxItem { DataContext: TimelineRowViewModel row } item &&
            Track(item)?.FocusedUtc is DateTime utc)
            _savedPoint = (row.JobGroup, row.JobName, utc);
    }

    private void RestorePoint()
    {
        if (_savedPoint is not { } point || DataContext is not TimelineViewModel vm) return;
        _savedPoint = null;
        var row = vm.Rows.FirstOrDefault(r => r.JobGroup == point.Group && r.JobName == point.Name);
        if (row == null) return;
        TimelineListBox.ScrollIntoView(row);
        TimelineListBox.UpdateLayout();
        if (TimelineListBox.ItemContainerGenerator.ContainerFromItem(row) is System.Windows.Controls.ListBoxItem item)
        {
            item.Focus();
            Track(item)?.RestorePoint(point.Utc);
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _nowLineTimer.Start();
        if (DataContext is TimelineViewModel vm)
        {
            await vm.RefreshAsync();
        }
        SyncHeaderAxisAlignment();
    }

    private void TimelineRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Controls.TimelineRowCanvas track && track.Nearest(e.GetPosition(track).X) < 0)
            return;
        if (e.ChangedButton == MouseButton.Left) OpenRow(sender, e);
    }

    private async void OpenRow(object sender, RoutedEventArgs e)
    {
        if (DataContext is TimelineViewModel vm && sender is FrameworkElement { DataContext: TimelineRowViewModel row })
        {
            vm.SelectedRow = row;
            await vm.OpenSelectedRowJobAsync();
        }
    }
}
