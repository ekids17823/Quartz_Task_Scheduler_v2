using System.Windows;
using System.Linq;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class SystemLogViewerWindow : FluentWindow
{
    private const string AllTimeRangeOption = "全部";
    private readonly SchedulerApiService _apiService;
    private readonly UiSettingsStore _settingsStore;
    private bool _isInitializingTimeRange = true;
    private bool _closed;
    private bool _hasLoadedSuccessfully;
    private DateTime? _lastSuccessTime;
    private List<SystemLogEntryViewModel> _allLogs = new();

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
        TimeRangeComboBox.ItemsSource = new[]
        {
            AllTimeRangeOption,
            LogTimeRangeHelper.Today,
            LogTimeRangeHelper.Last24Hours,
            LogTimeRangeHelper.Last7Days,
            LogTimeRangeHelper.Last30Days
        };
        TimeRangeComboBox.SelectedItem = AllTimeRangeOption;
        _isInitializingTimeRange = false;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "SystemLogViewerWindow", LogsGrid);
        Closed += (_, _) => {
            _closed = true;
            _loadVersion++;
            if (apiService == null) _apiService.Dispose();
        };
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "SystemLogViewerWindow", LogsGrid);
    }

    private async void TimeRangeComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_isInitializingTimeRange || !IsLoaded)
        {
            return;
        }

        await LoadAuditLogsAsync();
    }

    private void KeywordFilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ApplyKeywordFilter(preserveSelection: true);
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

    internal Task LoadAuditLogsForTestAsync() => LoadAuditLogsAsync();

    private async Task LoadAuditLogsAsync()
    {
        var version = ++_loadVersion;
        DateTime? fromUtc = null;
        DateTime? toUtc = null;
        var preset = TimeRangeComboBox.SelectedItem as string ?? AllTimeRangeOption;
        if (!string.Equals(preset, AllTimeRangeOption, StringComparison.Ordinal))
        {
            (fromUtc, toUtc) = LogTimeRangeHelper.ResolvePresetRange(preset);
        }

        StatusTextBlock.Text = "正在讀取管理記錄…";
        ErrorBanner.Visibility = Visibility.Collapsed;
        EmptyStateText.Visibility = Visibility.Collapsed;

        List<Scheduler.Core.Models.AuditLogEntry> logs;
        try
        {
            logs = await _apiService.GetAuditLogsAsync(fromUtc, toUtc);
        }
        catch (Exception ex)
        {
            if (_closed || version != _loadVersion) return;
            var lastTimeHint = _lastSuccessTime.HasValue
                ? $"最後成功更新：{_lastSuccessTime.Value:HH:mm:ss}｜"
                : string.Empty;
            StatusTextBlock.Text = "讀取失敗";
            ErrorBannerText.Text = $"{lastTimeHint}無法連線至 API，請重新整理（{ex.Message}）";
            ErrorBanner.Visibility = Visibility.Visible;
            if (!_hasLoadedSuccessfully)
            {
                LogCountText.Text = "系統事件數目: 0";
            }
            return;
        }

        if (_closed || version != _loadVersion) return;
        _hasLoadedSuccessfully = true;
        _lastSuccessTime = DateTime.Now;
        _allLogs = logs.Select(x => new SystemLogEntryViewModel(x)).ToList();
        ApplyKeywordFilter(preserveSelection: true);
        StatusTextBlock.Text = _allLogs.Count == 0 ? "此期間沒有管理記錄" : $"已更新（{_lastSuccessTime:HH:mm:ss}）";
    }

    private void ApplyKeywordFilter(bool preserveSelection)
    {
        var keyword = KeywordFilterBox.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrEmpty(keyword)
            ? _allLogs
            : _allLogs.Where(row =>
                row.Target.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || row.EventTitle.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || row.Category.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || row.LevelText.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || row.Original.EventId.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || (row.Original.AccountName?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
                || (row.Original.Description?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        var selectedId = preserveSelection ? (LogsGrid.SelectedItem as SystemLogEntryViewModel)?.Original.Id : null;
        LogsGrid.ItemsSource = filtered;
        LogsGrid.SelectedItem = filtered.FirstOrDefault(row => row.Original.Id == selectedId)
            ?? filtered.MaxBy(row => (row.Original.EventTimeUtc, row.Original.Id));
        if (LogsGrid.SelectedItem != null)
        {
            LogsGrid.ScrollIntoView(LogsGrid.SelectedItem);
        }

        LogCountText.Text = string.IsNullOrEmpty(keyword)
            ? $"系統事件數目: {filtered.Count}"
            : $"系統事件數目: {filtered.Count} / {_allLogs.Count}";
        EmptyStateText.Text = string.IsNullOrEmpty(keyword) ? "此期間沒有管理記錄" : "沒有符合關鍵字的管理記錄";
        EmptyStateText.Visibility = filtered.Count == 0 && _hasLoadedSuccessfully ? Visibility.Visible : Visibility.Collapsed;
    }
}
