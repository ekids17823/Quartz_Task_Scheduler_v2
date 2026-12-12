using System.Windows;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class SystemStatusWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;

    public SystemStatusWindow(SystemStatusViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal SystemStatusWindow(SystemStatusViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        DataContext = viewModel;
        Title = viewModel.ApiService.FormatWindowTitle(Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "SystemStatusWindow");
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "SystemStatusWindow");
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SystemStatusViewModel vm)
        {
            await vm.RefreshAsync();
        }
    }
}
