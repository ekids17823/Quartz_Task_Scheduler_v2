using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class ExecutionHistoryWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;

    public ExecutionHistoryWindow(ExecutionHistoryViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal ExecutionHistoryWindow(ExecutionHistoryViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        DataContext = viewModel;
        Closed += (_, _) => viewModel.IsClosed = true;
        viewModel.ApiService.TrackWindow(this, Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "ExecutionHistoryWindow", ExecutionLogsGrid);
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "ExecutionHistoryWindow", ExecutionLogsGrid);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (CustomFromDatePicker.IsDropDownOpen || CustomToDatePicker.IsDropDownOpen))
        {
            var picker = CustomFromDatePicker.IsDropDownOpen ? CustomFromDatePicker : CustomToDatePicker;
            picker.IsDropDownOpen = false;
            picker.Focus();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ExecutionHistoryViewModel vm)
        {
            await vm.SearchCommand.ExecuteAsync(null);
        }
    }

    private async void ExecutionLogsGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange <= 0 || DataContext is not ExecutionHistoryViewModel vm)
        {
            return;
        }

        if (e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 24)
        {
            await vm.LoadMoreAsync();
        }
    }

    private async void LogRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ExecutionHistoryViewModel vm)
        {
            await vm.OpenSelectedJobHistoryAsync();
        }
    }
}
