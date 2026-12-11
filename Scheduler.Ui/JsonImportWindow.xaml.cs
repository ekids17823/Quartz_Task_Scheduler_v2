using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class JsonImportWindow : FluentWindow
{
    private readonly JsonImportViewModel _viewModel;
    private readonly UiSettingsStore _settingsStore;

    public JsonImportViewModel ViewModel => _viewModel;

    public JsonImportWindow(JobExportPackage package, SchedulerApiService? apiService = null)
        : this(new JsonImportViewModel(package, apiService), null)
    {
    }

    internal JsonImportWindow(JsonImportViewModel viewModel, UiSettingsStore? settingsStore = null)
    {
        _viewModel = viewModel;
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        DataContext = _viewModel;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "JsonImportWindow", ImportPreviewGrid);
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "JsonImportWindow", ImportPreviewGrid);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshPreviewAsync();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
