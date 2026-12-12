using System.Text;
using System.Windows;
using System.Windows.Controls;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class LogViewerWindow : FluentWindow
{
    private readonly string _jobGroup;
    private readonly string _jobName;
    private readonly SchedulerApiService _apiService;
    private readonly UiSettingsStore _settingsStore;
    private bool _isInitializingTimeRange = true;

    public LogViewerWindow(string group, string name, SchedulerApiService? apiService = null)
        : this(group, name, apiService, null)
    {
    }

    internal LogViewerWindow(string group, string name, SchedulerApiService? apiService, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        _jobGroup = group;
        _jobName = name;
        _apiService = apiService ?? new SchedulerApiService();
        _apiService.TrackWindow(this, $"{_jobGroup}.{_jobName}｜排程執行紀錄");
        TimeRangeComboBox.ItemsSource = LogTimeRangeHelper.SingleJobOptions;
        TimeRangeComboBox.SelectedItem = LogTimeRangeHelper.Last7Days;
        _isInitializingTimeRange = false;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "LogViewerWindow", LogsGrid);
        Closed += (_, _) => {
            _closed = true;
            _loadVersion++;
            if (apiService == null) _apiService.Dispose();
        };
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "LogViewerWindow", LogsGrid);
    }

    private async void TimeRangeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingTimeRange || !IsLoaded)
        {
            return;
        }

        await LoadLogsAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadLogsAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadLogsAsync();
    }

    private async void RefreshCommand_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        await LoadLogsAsync();
    }

    private bool _closed;
    private int _loadVersion;

    private async Task LoadLogsAsync()
    {
        var preset = TimeRangeComboBox.SelectedItem as string ?? LogTimeRangeHelper.Last7Days;
        var (fromUtc, toUtc) = LogTimeRangeHelper.ResolvePresetRange(preset);
        var version = ++_loadVersion;
        List<Scheduler.Core.Models.JobLogEntry> logs;
        try { logs = await _apiService.GetJobLogsAsync(_jobGroup, _jobName, fromUtc, toUtc); }
        catch (Exception) { return; }
        if (version != _loadVersion) return;
        var formattedLogs = logs.Select(x => new JobLogEntryViewModel(x)).ToList();
        var selectedId = (LogsGrid.SelectedItem as JobLogEntryViewModel)?.Original.Id;
        LogsGrid.ItemsSource = formattedLogs;
        LogsGrid.SelectedItem = formattedLogs.FirstOrDefault(row => row.Original.Id == selectedId);
        if (LogsGrid.SelectedItem != null) LogsGrid.ScrollIntoView(LogsGrid.SelectedItem);
        LogCountText.Text = $"事件數目: {formattedLogs.Count}";
    }

    private async void LogsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DetailsView.StdOut = string.Empty;
        DetailsView.StdErr = string.Empty;

        if (LogsGrid.SelectedItem is not JobLogEntryViewModel selected || !selected.Original.HasOutput)
        {
            return;
        }

        var output = await _apiService.GetJobLogOutputAsync(_jobGroup, _jobName, selected.Original.Id);
        if (_closed || LogsGrid.SelectedItem is not JobLogEntryViewModel current || !ReferenceEquals(current, selected) || output == null)
        {
            return;
        }

        DetailsView.StdOut = output.StdOut ?? string.Empty;
        DetailsView.StdErr = output.StdErr ?? string.Empty;
    }

    private void CopyFullButton_Click(object sender, RoutedEventArgs e)
    {
        if (LogsGrid.SelectedItem is not JobLogEntryViewModel selected)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(selected.Description);
        if (!string.IsNullOrWhiteSpace(selected.Original.ErrorMessage))
        {
            sb.AppendLine();
            sb.AppendLine("[ErrorMessage]");
            sb.AppendLine(selected.Original.ErrorMessage);
        }

        if (!string.IsNullOrEmpty(DetailsView.StdOut))
        {
            sb.AppendLine();
            sb.AppendLine("[StdOut]");
            sb.AppendLine(DetailsView.StdOut);
        }

        if (!string.IsNullOrEmpty(DetailsView.StdErr))
        {
            sb.AppendLine();
            sb.AppendLine("[StdErr]");
            sb.AppendLine(DetailsView.StdErr);
        }

        Clipboard.SetText(sb.ToString());
    }
}
