using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public sealed class CrossJobLogEntryViewModel
{
    public JobLogEntry Original { get; }

    public CrossJobLogEntryViewModel(JobLogEntry entry)
    {
        Original = entry;
    }

    public string EventTime => Original.FireTimeUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    public string JobGroup => Original.JobGroup;
    public string JobName => Original.JobName;
    public string EventId => Original.EventId.ToString();
    public string EventTitle => SchedulerEventDescriptions.GetTitle(Original.EventId);
    public string ExitCodeDisplay => Original.ExitCode?.ToString() ?? string.Empty;
    public string Duration => Original.RunTimeMs >= 1000
        ? $"{Original.RunTimeMs / 1000.0:0.##} 秒"
        : $"{Original.RunTimeMs} 毫秒";

    public LastResultKind ResultKind => ClassifyResultKind(Original.EventId);

    public string Description => JobLogDisplayMapper.ToDescription(
        Original.EventId,
        Original.JobName,
        EventTime,
        Duration,
        Original.ExitCode,
        Original.ErrorMessage);

    public Visibility ErrorMessageVisibility =>
        string.IsNullOrWhiteSpace(Original.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

    public static LastResultKind ClassifyResultKind(int eventId) => eventId switch
    {
        SchedulerEventIds.ActionCompleted => LastResultKind.Success,
        SchedulerEventIds.ActionFailed or SchedulerEventIds.ActionStopped => LastResultKind.Failed,
        SchedulerEventIds.ScheduleMissed or SchedulerEventIds.SkippedByMisfireGrace => LastResultKind.Missed,
        SchedulerEventIds.SkippedByConcurrency
            or SchedulerEventIds.SkippedByWeeklyInterval
            or SchedulerEventIds.SkippedByDisabled => LastResultKind.Skipped,
        _ => LastResultKind.NeverRun
    };
}

public partial class ExecutionHistoryViewModel : ObservableObject
{
    public const string AllGroupOption = "(全部)";
    public const int PageSize = 200;

    internal bool IsClosed { get; set; }
    private readonly SchedulerApiService _apiService;
    internal SchedulerApiService ApiService => _apiService;
    private readonly Func<string, string, long, Task<bool>>? _openJobHistoryAsync;

    private DateTime _activeFromUtc;
    private DateTime _activeToUtc;
    private int[]? _activeEventIds;
    private string? _activeGroup;
    private string? _activeName;
    private int _currentOffset;
    private bool _hasExecutedSearch;

    public IReadOnlyList<string> TimeRangeOptions => LogTimeRangeHelper.CrossJobOptions;
    public IReadOnlyList<string> ResultFilterOptions => LogTimeRangeHelper.ResultFilterOptions;
    public ObservableCollection<string> GroupOptions { get; } = new();
    public ObservableCollection<CrossJobLogEntryViewModel> Logs { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomRange))]
    private string _selectedTimeRange = LogTimeRangeHelper.Last24Hours;

    public bool IsCustomRange => string.Equals(SelectedTimeRange, LogTimeRangeHelper.CustomRange, StringComparison.Ordinal);

    [ObservableProperty]
    private DateTime? _customFromDate = DateTime.Today.AddDays(-1);

    [ObservableProperty]
    private DateTime? _customToDate = DateTime.Today;

    [ObservableProperty]
    private string _selectedResultFilter = "全部";

    [ObservableProperty]
    private string _selectedGroup = AllGroupOption;

    [ObservableProperty]
    private string _nameKeyword = string.Empty;

    [ObservableProperty]
    private CrossJobLogEntryViewModel? _selectedLog;

    [ObservableProperty]
    private string _selectedStdOut = string.Empty;

    [ObservableProperty]
    private string _selectedStdErr = string.Empty;

    [ObservableProperty]
    private bool _hasSelectedOutput;

    [ObservableProperty]
    private string _selectedLogOutputError = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _isLoadingMore;

    [ObservableProperty]
    private bool _hasMorePages;

    [ObservableProperty]
    private string _statusText = "正在準備查詢...";

    public ExecutionHistoryViewModel(
        SchedulerApiService? apiService = null,
        IEnumerable<string>? availableGroups = null,
        Func<string, string, long, Task<bool>>? openJobHistoryAsync = null)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _openJobHistoryAsync = openJobHistoryAsync;

        GroupOptions.Add(AllGroupOption);
        if (availableGroups != null)
        {
            foreach (var g in availableGroups
                         .Where(x => !string.IsNullOrWhiteSpace(x))
                         .Select(x => x.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                GroupOptions.Add(g);
            }
        }
    }

    partial void OnSelectedLogChanged(CrossJobLogEntryViewModel? value)
    {
        _ = LoadSelectedLogOutputAsync(value);
    }

    [RelayCommand]
    private async Task RetryLoadSelectedLogOutputAsync()
    {
        await LoadSelectedLogOutputAsync(SelectedLog);
    }

    private async Task LoadSelectedLogOutputAsync(CrossJobLogEntryViewModel? entry)
    {
        SelectedStdOut = string.Empty;
        SelectedStdErr = string.Empty;
        SelectedLogOutputError = string.Empty;
        HasSelectedOutput = false;

        if (entry == null || !entry.Original.HasOutput)
        {
            return;
        }

        try
        {
            var output = await _apiService.GetJobLogOutputStrictAsync(entry.JobGroup, entry.JobName, entry.Original.Id);
            if (IsClosed || !ReferenceEquals(SelectedLog, entry))
            {
                return;
            }

            SelectedStdOut = output.StdOut ?? string.Empty;
            SelectedStdErr = output.StdErr ?? string.Empty;
            HasSelectedOutput = !string.IsNullOrEmpty(SelectedStdOut) || !string.IsNullOrEmpty(SelectedStdErr);
        }
        catch (Exception ex)
        {
            if (IsClosed || !ReferenceEquals(SelectedLog, entry))
            {
                return;
            }

            SelectedLogOutputError = $"無法取得標準輸出，請重試（{ex.Message}）";
        }
    }

    public (bool Valid, DateTime FromUtc, DateTime ToUtc, string? Error) ResolveQueryTimeWindow()
    {
        if (!IsCustomRange)
        {
            var (fromUtc, toUtc) = LogTimeRangeHelper.ResolvePresetRange(SelectedTimeRange);
            return (true, fromUtc!.Value, toUtc!.Value, null);
        }

        if (!CustomFromDate.HasValue || !CustomToDate.HasValue)
        {
            return (false, DateTime.MinValue, DateTime.MinValue, "請選擇起始與結束日期。");
        }

        var fromLocal = CustomFromDate.Value.Date;
        var toLocal = CustomToDate.Value.Date.AddDays(1).AddTicks(-1);
        var customFromUtc = fromLocal.ToUniversalTime();
        var customToUtc = toLocal.ToUniversalTime();

        if (customFromUtc > customToUtc)
        {
            return (false, DateTime.MinValue, DateTime.MinValue, "起始日期不可晚於結束日期。");
        }

        if ((customToUtc - customFromUtc) > TimeSpan.FromDays(31))
        {
            return (false, DateTime.MinValue, DateTime.MinValue, "自訂期間最長不可超過 31 天。");
        }

        return (true, customFromUtc, customToUtc, null);
    }

    private bool _invalidRange;
    partial void OnSelectedTimeRangeChanged(string value) => RevalidateRange();
    partial void OnCustomFromDateChanged(DateTime? value) => RevalidateRange();
    partial void OnCustomToDateChanged(DateTime? value) => RevalidateRange();

    private void RevalidateRange()
    {
        if (!_invalidRange) return;
        var range = ResolveQueryTimeWindow();
        _invalidRange = !range.Valid;
        if (_invalidRange) StatusText = range.Error ?? "查詢期間無效。";
        else if (_hasExecutedSearch) UpdateCountStatus();
        else StatusText = string.Empty;
    }

    private bool CanSearch() => !IsLoading && !IsLoadingMore;

    [RelayCommand(CanExecute = nameof(CanSearch))]
    public async Task SearchAsync()
    {
        if (!CanSearch())
        {
            return;
        }

        var window = ResolveQueryTimeWindow();
        _invalidRange = !window.Valid;
        if (_invalidRange)
        {
            StatusText = window.Error ?? "查詢期間無效。";
            return;
        }

        var eventIds = LogTimeRangeHelper.ResolveEventIdsForResultFilter(SelectedResultFilter);
        var group = string.Equals(SelectedGroup, AllGroupOption, StringComparison.Ordinal) ? null : SelectedGroup;
        var name = string.IsNullOrWhiteSpace(NameKeyword) ? null : NameKeyword.Trim();
        IsLoading = true;
        try
        {
            var items = await _apiService.QueryLogsAsync(window.FromUtc, window.ToUtc, eventIds, group, name,
                onlyResults: true, limit: PageSize, offset: 0);
            if (IsClosed) return;

            _activeFromUtc = window.FromUtc;
            _activeToUtc = window.ToUtc;
            _activeEventIds = eventIds;
            _activeGroup = group;
            _activeName = name;
            _hasExecutedSearch = true;
            var selectedId = SelectedLog?.Original.Id;
            Logs.Clear();
            foreach (var item in items)
            {
                Logs.Add(new CrossJobLogEntryViewModel(item));
            }

            SelectedLog = Logs.FirstOrDefault(row => row.Original.Id == selectedId);
            _currentOffset = items.Count;
            HasMorePages = items.Count >= PageSize;
            UpdateCountStatus();
        }
        catch (Exception ex)
        {
            if (IsClosed) return;
            StatusText = $"查詢失敗：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task LoadMoreAsync()
    {
        if (!_hasExecutedSearch || IsLoading || IsLoadingMore || !HasMorePages)
        {
            return;
        }

        IsLoadingMore = true;
        try
        {
            var items = await _apiService.QueryLogsAsync(
                _activeFromUtc,
                _activeToUtc,
                _activeEventIds,
                _activeGroup,
                _activeName,
                onlyResults: true,
                limit: PageSize,
                offset: _currentOffset);
            if (IsClosed) return;

            foreach (var item in items)
            {
                Logs.Add(new CrossJobLogEntryViewModel(item));
            }

            _currentOffset += items.Count;
            HasMorePages = items.Count >= PageSize;
            UpdateCountStatus();
        }
        catch (Exception ex)
        {
            if (IsClosed) return;
            StatusText = $"載入更多紀錄失敗：{ex.Message}";
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    public async Task OpenSelectedJobHistoryAsync()
    {
        if (SelectedLog == null || _openJobHistoryAsync == null)
        {
            return;
        }

        bool opened = await _openJobHistoryAsync(SelectedLog.JobGroup, SelectedLog.JobName, SelectedLog.Original.Id);
        if (!opened)
        {
            StatusText = $"找不到排程：{SelectedLog.JobGroup}.{SelectedLog.JobName}";
        }
    }

    [RelayCommand]
    private void CopySelectedLogDetail()
    {
        if (SelectedLog == null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"[{SelectedLog.JobGroup}.{SelectedLog.JobName}] {SelectedLog.Description}");
        if (!string.IsNullOrWhiteSpace(SelectedLog.Original.ErrorMessage))
        {
            sb.AppendLine();
            sb.AppendLine("[ErrorMessage]");
            sb.AppendLine(SelectedLog.Original.ErrorMessage);
        }

        if (!string.IsNullOrEmpty(SelectedStdOut))
        {
            sb.AppendLine();
            sb.AppendLine("[StdOut]");
            sb.AppendLine(SelectedStdOut);
        }

        if (!string.IsNullOrEmpty(SelectedStdErr))
        {
            sb.AppendLine();
            sb.AppendLine("[StdErr]");
            sb.AppendLine(SelectedStdErr);
        }

        Clipboard.SetText(sb.ToString());
    }

    private void UpdateCountStatus()
    {
        StatusText = HasMorePages
            ? $"已載入 {Logs.Count} 筆（尚有下一頁）"
            : $"已載入 {Logs.Count} 筆";
    }
}
