using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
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
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        DataContext = viewModel;
        Title = viewModel.ApiService.FormatWindowTitle(Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "TimelineWindow");

        _nowLineTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _nowLineTimer.Tick += (_, _) => viewModel.UpdateCurrentTime();

        Closed += (_, _) =>
        {
            _nowLineTimer.Stop();
            UiSettingsStore.SaveWindowSize(this, _settingsStore, "TimelineWindow");
        };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _nowLineTimer.Start();
        if (DataContext is TimelineViewModel vm)
        {
            await vm.RefreshAsync();
        }
    }

    private async void TimelineRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is TimelineViewModel vm)
        {
            await vm.OpenSelectedRowJobAsync();
        }
    }
}
