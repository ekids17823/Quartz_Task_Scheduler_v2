using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;
using Wpf.Ui.Appearance;

namespace Scheduler.Ui;

public partial class AddJobWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;

    public AddJobWindow(JobItemViewModel? existingJob = null, SchedulerApiService? apiService = null)
        : this(new AddJobViewModel(existingJob, apiService), null)
    {
    }

    public AddJobWindow(AddJobViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal AddJobWindow(AddJobViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        InitializeComponent();
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        DataContext = viewModel;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "AddJobWindow", HistoryLogsGrid);
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "AddJobWindow", HistoryLogsGrid);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        this.DialogResult = false;
        this.Close();
    }
}
