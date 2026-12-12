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
            _nowLineTimer.Stop();
            UiSettingsStore.SaveWindowSize(this, _settingsStore, "TimelineWindow");
        };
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
