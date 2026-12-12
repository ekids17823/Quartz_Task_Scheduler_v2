using System.Windows;
using System.Linq;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class SystemLogViewerWindow : FluentWindow
{
    private readonly SchedulerApiService _apiService;
    private readonly UiSettingsStore _settingsStore;

    public SystemLogViewerWindow(SchedulerApiService? apiService = null)
        : this(apiService, null)
    {
    }

    internal SystemLogViewerWindow(SchedulerApiService? apiService, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        _apiService = apiService ?? new SchedulerApiService();
        _apiService.TrackWindow(this, Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "SystemLogViewerWindow", LogsGrid);
        Closed += (_, _) => {
            _loadVersion++;
            if (apiService == null) _apiService.Dispose();
        };
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "SystemLogViewerWindow", LogsGrid);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadAuditLogsAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadAuditLogsAsync();
    }

    private async void RefreshCommand_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        await LoadAuditLogsAsync();
    }

    private int _loadVersion;

    private async Task LoadAuditLogsAsync()
    {
        var version = ++_loadVersion;
        List<Scheduler.Core.Models.AuditLogEntry> logs;
        try { logs = await _apiService.GetAuditLogsAsync(); }
        catch (Exception) { return; }
        if (version != _loadVersion) return;
        var formattedLogs = logs.Select(x => new SystemLogEntryViewModel(x)).ToList();
        var selectedId = (LogsGrid.SelectedItem as SystemLogEntryViewModel)?.Original.Id;
        LogsGrid.ItemsSource = formattedLogs;
        LogsGrid.SelectedItem = formattedLogs.FirstOrDefault(row => row.Original.Id == selectedId)
            ?? formattedLogs.MaxBy(row => (row.Original.EventTimeUtc, row.Original.Id));
        if (LogsGrid.SelectedItem != null)
        {
            LogsGrid.ScrollIntoView(LogsGrid.SelectedItem);
        }
        LogCountText.Text = $"系統事件數目: {formattedLogs.Count}";
    }
}
