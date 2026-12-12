using System.Text;
using System.Windows;
using System.Windows.Controls;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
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
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        _jobGroup = group;
        _jobName = name;
        _apiService = apiService ?? App.GetSharedApiService();
        Title = _apiService.FormatWindowTitle($"{_jobGroup}.{_jobName}｜排程執行紀錄");
        TimeRangeComboBox.ItemsSource = LogTimeRangeHelper.SingleJobOptions;
        TimeRangeComboBox.SelectedItem = LogTimeRangeHelper.Last7Days;
        _isInitializingTimeRange = false;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "LogViewerWindow", LogsGrid);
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

    private async Task LoadLogsAsync()
    {
        var preset = TimeRangeComboBox.SelectedItem as string ?? LogTimeRangeHelper.Last7Days;
        var (fromUtc, toUtc) = LogTimeRangeHelper.ResolvePresetRange(preset);
        var logs = await _apiService.GetJobLogsAsync(_jobGroup, _jobName, fromUtc, toUtc);
        var formattedLogs = logs.Select(x => new JobLogEntryViewModel(x)).ToList();
        LogsGrid.ItemsSource = formattedLogs;
        LogCountText.Text = $"事件數目: {formattedLogs.Count}";
        OutputPanel.Visibility = Visibility.Collapsed;
        StdOutBox.Text = string.Empty;
        StdErrBox.Text = string.Empty;
    }

    private async void LogsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        OutputPanel.Visibility = Visibility.Collapsed;
        StdOutBox.Text = string.Empty;
        StdErrBox.Text = string.Empty;

        if (LogsGrid.SelectedItem is not JobLogEntryViewModel selected || !selected.Original.HasOutput)
        {
            return;
        }

        var output = await _apiService.GetJobLogOutputAsync(_jobGroup, _jobName, selected.Original.Id);
        if (LogsGrid.SelectedItem is not JobLogEntryViewModel current || current.Original.Id != selected.Original.Id || output == null)
        {
            return;
        }

        StdOutBox.Text = output.StdOut ?? string.Empty;
        StdErrBox.Text = output.StdErr ?? string.Empty;
        if (!string.IsNullOrEmpty(StdOutBox.Text) || !string.IsNullOrEmpty(StdErrBox.Text))
        {
            OutputPanel.Visibility = Visibility.Visible;
        }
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

        if (!string.IsNullOrEmpty(StdOutBox.Text))
        {
            sb.AppendLine();
            sb.AppendLine("[StdOut]");
            sb.AppendLine(StdOutBox.Text);
        }

        if (!string.IsNullOrEmpty(StdErrBox.Text))
        {
            sb.AppendLine();
            sb.AppendLine("[StdErr]");
            sb.AppendLine(StdErrBox.Text);
        }

        Clipboard.SetText(sb.ToString());
    }
}
