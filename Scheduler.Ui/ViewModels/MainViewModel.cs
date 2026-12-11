using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Ui.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Threading;
using System;
using System.Text.Json;
using Microsoft.Win32;
using Scheduler.Core.Models;
using System.Diagnostics;
using System.Threading;

namespace Scheduler.Ui.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const int OfflineFailureThreshold = 3;
    private static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan JobsRefreshTimeout = TimeSpan.FromSeconds(10);
    private readonly SchedulerApiService _apiService;
    private readonly ConnectionDiagnosticsLog _connectionLog;
    private readonly ConnectionStateTracker _connectionState = new(OfflineFailureThreshold);
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public ObservableCollection<JobItemViewModel> Jobs { get; } = new();
    public ICollectionView JobsView { get; }
    public ObservableCollection<GroupTreeNodeViewModel> GroupTreeRoots { get; } = new();

    [ObservableProperty]
    private string? _selectedGroupPath;

    [ObservableProperty]
    private bool _isGroupPaneVisible = true;

    public IReadOnlyList<string> StatusFilterOptions { get; } = new[]
    {
        "全部",
        "就緒",
        "執行中",
        "已停用",
        "上次失敗",
        "上次錯過"
    };

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _selectedStatusFilter = "全部";

    [ObservableProperty]
    private string _filterCountText = "顯示 0 / 共 0 筆";

    [ObservableProperty]
    private JobItemViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isConnected = false;

    [ObservableProperty]
    private string _apiStatusText = "連線中...";

    [ObservableProperty]
    private string _connectionVisualState = "Checking";

    [ObservableProperty]
    private string _lastUpdatedText = string.Empty;

    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private string _appliedSearchText = string.Empty;
    private int _healthProbeInProgress;
    private int _jobsRefreshInProgress;
    private long _nextProbeId;
    private long _lastAppliedProbeId;

    [ObservableProperty]
    private string _apiHostName = string.Empty;

    public SchedulerApiService ApiService => _apiService;

    public MainViewModel() : this(null)
    {
    }

    public MainViewModel(SchedulerApiService? apiService = null)
    {
        _apiService = apiService ?? App.GetSharedApiService();
        _connectionLog = new ConnectionDiagnosticsLog();
        ApiHostName = _apiService.BaseUrl;

        JobsView = CollectionViewSource.GetDefaultView(Jobs);
        JobsView.Filter = FilterJob;
        if (JobsView is ICollectionViewLiveShaping liveShaping && liveShaping.CanChangeLiveFiltering)
        {
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.State));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.LastRunResult));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.JobName));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.JobGroup));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.Description));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.FileName));
            liveShaping.LiveFilteringProperties.Add(nameof(JobItemViewModel.Arguments));
            liveShaping.IsLiveFiltering = true;
        }

        _searchDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            _appliedSearchText = SearchText ?? string.Empty;
            RefreshFilterPreservingSelection();
        };

        GroupTreeBuilder.SyncTree(GroupTreeRoots, Array.Empty<string?>(), null);

        // 建立背景自動刷新機制
        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _refreshTimer.Tick += async (s, e) => await RefreshJobsAndConnectionAsync("timer");
        _refreshTimer.Start();
        _ = RefreshJobsAndConnectionAsync("startup");
    }

    public event Action? FocusSearchRequested;

    [RelayCommand]
    private void FocusSearch()
    {
        FocusSearchRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        ApplyFilterImmediate();
    }

    [RelayCommand]
    private async Task LoadJobsAsync()
    {
        await RefreshJobsAndConnectionAsync("manual");
    }

    private async Task RefreshJobsAndConnectionAsync(string source)
    {
        var probeId = Interlocked.Increment(ref _nextProbeId);
        if (Interlocked.CompareExchange(ref _healthProbeInProgress, 1, 0) != 0)
        {
            _connectionLog.Write(new
            {
                Event = "ConnectionProbeSkipped",
                ProbeId = probeId,
                Endpoint = _apiService.BaseUrl,
                Source = source,
                Reason = "PreviousRefreshStillRunning",
                LoggedAtUtc = DateTime.UtcNow,
                LastAppliedProbeId = Volatile.Read(ref _lastAppliedProbeId)
            });
            return;
        }

        var startedAtUtc = DateTime.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        ApiHealthInfo? health = null;
        Exception? healthError = null;
        bool timedOut = false;

        try
        {
            using (var healthCts = new CancellationTokenSource(HealthCheckTimeout))
            {
                try
                {
                    health = await _apiService.CheckHealthAsync(healthCts.Token);
                }
                catch (OperationCanceledException) when (healthCts.IsCancellationRequested)
                {
                    timedOut = true;
                    healthError = new TimeoutException($"Health check exceeded {HealthCheckTimeout.TotalSeconds:0.#} seconds.");
                }
                catch (Exception ex)
                {
                    healthError = ex;
                }
            }

            var previousVisualState = ConnectionVisualState;
            var stateUpdate = health != null
                ? _connectionState.ApplySuccess(probeId)
                : _connectionState.ApplyFailure(probeId);
            ApplyConnectionState(stateUpdate);
            var uiUpdatedAtUtc = DateTime.UtcNow;

            stopwatch.Stop();
            bool stateChanged = stateUpdate.Applied && !string.Equals(previousVisualState, stateUpdate.VisualState, StringComparison.Ordinal);
            _connectionLog.RecordHealthProbe(health != null, stopwatch.ElapsedMilliseconds, DateTime.UtcNow);

            if (health == null || stateChanged)
            {
                _connectionLog.Write(new
                {
                    Event = stateChanged ? "ConnectionStateChanged" : "ConnectionProbeFailed",
                    ProbeId = probeId,
                    Endpoint = new Uri(new Uri(_apiService.BaseUrl), "api/health").ToString(),
                    Source = source,
                    Method = "HTTP GET /api/health",
                    StartedAtUtc = startedAtUtc,
                    CompletedAtUtc = DateTime.UtcNow,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    Outcome = health != null ? "Success" : timedOut ? "Timeout" : "Failure",
                    FailureReason = healthError?.GetBaseException().Message,
                    ServerTimeUtc = health?.ServerTimeUtc,
                    ServerProcessId = health?.ProcessId,
                    ServerRequestId = health?.RequestId,
                    ConsecutiveFailures = stateUpdate.ConsecutiveFailures,
                    PreviousConnectionState = previousVisualState,
                    FinalConnectionState = ConnectionVisualState,
                    FinalIsConnected = IsConnected,
                    UiUpdatedAtUtc = uiUpdatedAtUtc,
                    LastAppliedProbeId = stateUpdate.LastAppliedProbeId,
                    StaleResultDiscarded = !stateUpdate.Applied
                });
            }

        }
        finally
        {
            Volatile.Write(ref _healthProbeInProgress, 0);
        }

        if (health != null)
        {
            await RefreshJobsAsync(probeId, source);
        }
    }

    private void ApplyConnectionState(ConnectionStateUpdate update)
    {
        if (!update.Applied)
        {
            return;
        }

        Volatile.Write(ref _lastAppliedProbeId, update.LastAppliedProbeId);
        IsConnected = update.IsConnected;
        ConnectionVisualState = update.VisualState;
        ApiStatusText = update.StatusText;
        LastUpdatedText = update.LastUpdatedText;
    }

    private async Task RefreshJobsAsync(long probeId, string source)
    {
        if (Interlocked.CompareExchange(ref _jobsRefreshInProgress, 1, 0) != 0)
        {
            _connectionLog.Write(new
            {
                Event = "JobsRefreshSkipped",
                ProbeId = probeId,
                Source = source,
                Reason = "PreviousJobsRefreshStillRunning",
                LoggedAtUtc = DateTime.UtcNow
            });
            return;
        }

        var startedAtUtc = DateTime.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var jobsCts = new CancellationTokenSource(JobsRefreshTimeout);
            var jobs = await _apiService.GetAllJobsAsync(jobsCts.Token);
            ApplyJobsSnapshot(jobs);
            _connectionLog.RecordJobsRefresh(true);
            ApplyConnectionState(_connectionState.ApplyJobsRefreshSuccess(DateTimeOffset.Now));
        }
        catch (Exception ex)
        {
            _connectionLog.RecordJobsRefresh(false);
            ApplyConnectionState(_connectionState.ApplyJobsRefreshFailure());
            _connectionLog.Write(new
            {
                Event = "JobsRefreshFailed",
                ProbeId = probeId,
                Source = source,
                StartedAtUtc = startedAtUtc,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Outcome = ex is OperationCanceledException ? "Timeout" : "Failure",
                FailureReason = ex.GetBaseException().Message,
                ConnectionStateKept = ConnectionVisualState,
                LoggedAtUtc = DateTime.UtcNow
            });
        }
        finally
        {
            Volatile.Write(ref _jobsRefreshInProgress, 0);
        }
    }

    public void ApplyJobsSnapshot(IReadOnlyList<JobInfo> jobs)
    {
        var previousSelected = SelectedJob;
        var toRemove = Jobs.Where(old => !jobs.Any(n => n.JobName == old.JobName && n.JobGroup == old.JobGroup)).ToList();
        foreach (var old in toRemove)
        {
            Jobs.Remove(old);
        }

        foreach (var job in jobs)
        {
            var existing = Jobs.FirstOrDefault(old => old.JobName == job.JobName && old.JobGroup == job.JobGroup);
            if (existing != null)
            {
                existing.UpdateFromInfo(job);
            }
            else
            {
                var vm = new JobItemViewModel();
                vm.UpdateFromInfo(job);
                Jobs.Add(vm);
            }
        }

        if (previousSelected != null && (!Jobs.Contains(previousSelected) || !FilterJob(previousSelected)))
        {
            SelectedJob = null;
        }

        var nextGroupPath = GroupTreeBuilder.SyncTree(
            GroupTreeRoots,
            Jobs.Select(j => j.JobGroup),
            SelectedGroupPath);
        if (!string.Equals(nextGroupPath, SelectedGroupPath, StringComparison.OrdinalIgnoreCase))
        {
            SelectedGroupPath = nextGroupPath;
            RefreshFilterPreservingSelection();
            return;
        }

        UpdateFilterCount();
        NotifySelectionCommands();
    }

    [RelayCommand]
    private void ToggleGroupPane()
    {
        IsGroupPaneVisible = !IsGroupPaneVisible;
    }

    public void SelectGroupNode(GroupTreeNodeViewModel? node)
    {
        var nextPath = node?.FullPath;
        if (string.Equals(SelectedGroupPath, nextPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SelectedGroupPath = nextPath;
        RefreshFilterPreservingSelection();
    }

    public void ApplyFilterImmediate()
    {
        _searchDebounceTimer.Stop();
        _appliedSearchText = SearchText ?? string.Empty;
        RefreshFilterPreservingSelection();
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    partial void OnSelectedStatusFilterChanged(string value)
    {
        RefreshFilterPreservingSelection();
    }

    private void RefreshFilterPreservingSelection()
    {
        var previousSelected = SelectedJob;
        JobsView.Refresh();

        if (previousSelected != null && Jobs.Contains(previousSelected) && FilterJob(previousSelected))
        {
            if (!ReferenceEquals(SelectedJob, previousSelected))
            {
                SelectedJob = previousSelected;
            }
        }
        else if (SelectedJob != null)
        {
            SelectedJob = null;
        }

        UpdateFilterCount();
        NotifySelectionCommands();
    }

    private void UpdateFilterCount()
    {
        int total = Jobs.Count;
        int visible = Jobs.Count(FilterJob);
        FilterCountText = $"顯示 {visible} / 共 {total} 筆";
    }

    private bool FilterJob(object obj)
    {
        if (obj is not JobItemViewModel job)
        {
            return false;
        }

        if (!MatchesGroupFilter(job, SelectedGroupPath))
        {
            return false;
        }

        if (!MatchesStatusFilter(job, SelectedStatusFilter))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_appliedSearchText))
        {
            var keyword = _appliedSearchText.Trim();
            bool matched = ContainsIgnoreCase(job.JobName, keyword)
                || ContainsIgnoreCase(job.JobGroup, keyword)
                || ContainsIgnoreCase(job.Description, keyword)
                || ContainsIgnoreCase(job.FileName, keyword)
                || ContainsIgnoreCase(job.Arguments, keyword);
            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesGroupFilter(JobItemViewModel job, string? selectedGroupPath)
    {
        if (selectedGroupPath == null)
        {
            return true;
        }

        var normalized = GroupTreeBuilder.NormalizeGroupPath(job.JobGroup);
        if (selectedGroupPath.Length == 0)
        {
            return normalized.Length == 0;
        }

        return string.Equals(normalized, selectedGroupPath, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(selectedGroupPath + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesStatusFilter(JobItemViewModel job, string? statusFilter)
    {
        return statusFilter switch
        {
            null or "" or "全部" => true,
            "就緒" or "執行中" or "已停用" => string.Equals(job.State, statusFilter, StringComparison.Ordinal),
            "上次失敗" => JobItemViewModel.ClassifyLastRunResult(job.LastRunResult) == LastResultKind.Failed,
            "上次錯過" => JobItemViewModel.ClassifyLastRunResult(job.LastRunResult) == LastResultKind.Missed,
            _ => true
        };
    }

    private static bool ContainsIgnoreCase(string? source, string keyword)
    {
        return !string.IsNullOrEmpty(source) && source.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask DisposeAsync()
    {
        _refreshTimer.Stop();
        _searchDebounceTimer.Stop();
        _apiService.Dispose();
        await _connectionLog.DisposeAsync();
    }

    partial void OnSelectedJobChanged(JobItemViewModel? value)
    {
        NotifySelectionCommands();
    }

    private void NotifySelectionCommands()
    {
        RunJobCommand.NotifyCanExecuteChanged();
        EndJobCommand.NotifyCanExecuteChanged();
        DisableJobCommand.NotifyCanExecuteChanged();
        EnableJobCommand.NotifyCanExecuteChanged();
        EditJobCommand.NotifyCanExecuteChanged();
        DuplicateJobCommand.NotifyCanExecuteChanged();
        DeleteJobCommand.NotifyCanExecuteChanged();
        ViewLogsCommand.NotifyCanExecuteChanged();
        ExportSelectedJobCommand.NotifyCanExecuteChanged();
    }

    private bool HasSelectedJob() => SelectedJob != null;
    private bool CanUseActiveJob() => SelectedJob?.IsActiveState == true;
    private bool CanEnableSelectedJob() => SelectedJob?.IsDisabledState == true;

    [RelayCommand]
    private void OpenAddJob()
    {
        var window = new AddJobWindow(apiService: _apiService);
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync(); // Reload jobs after addition
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private void EditJob()
    {
        if (SelectedJob == null) return;
        var window = new AddJobWindow(SelectedJob, _apiService);
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync(); // Reload jobs after addition
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private void DuplicateJob()
    {
        if (SelectedJob == null) return;
        var suggestedName = GenerateDuplicateName(
            SelectedJob.JobName,
            SelectedJob.JobGroup,
            Jobs.Select(j => (j.JobGroup, j.JobName)));
        var vm = AddJobViewModel.CreateForDuplicate(SelectedJob, suggestedName, _apiService);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync();
        }
    }

    public static string GenerateDuplicateName(
        string sourceName,
        string sourceGroup,
        IEnumerable<(string Group, string Name)> existingJobs)
    {
        var sameGroupNames = existingJobs
            .Where(x => string.Equals(x.Group, sourceGroup, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidate = $"{sourceName} - 複本";
        if (!sameGroupNames.Contains(candidate))
        {
            return candidate;
        }

        int index = 2;
        while (true)
        {
            var numbered = $"{sourceName} - 複本 ({index})";
            if (!sameGroupNames.Contains(numbered))
            {
                return numbered;
            }
            index++;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseActiveJob))]
    private async Task RunJobAsync()
    {
        if (SelectedJob == null) return;
        try
        {
            await _apiService.TriggerJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"執行失敗: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseActiveJob))]
    private async Task EndJobAsync()
    {
        if (SelectedJob == null) return;
        var r = System.Windows.MessageBox.Show($"您確定要強制結束正在執行的排程「{SelectedJob.JobName}」嗎？這會傳送中斷訊號給程序。", "確認結束", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (r != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            await _apiService.InterruptJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            await Task.Delay(1000);
            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"結束失敗: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseActiveJob))]
    private async Task DisableJobAsync()
    {
        if (SelectedJob == null) return;
        try
        {
            await _apiService.PauseJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"停用失敗: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanEnableSelectedJob))]
    private async Task EnableJobAsync()
    {
        if (SelectedJob == null) return;
        try
        {
            await _apiService.ResumeJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"啟用失敗: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private async Task DeleteJobAsync()
    {
        if (SelectedJob == null) return;
        var r = System.Windows.MessageBox.Show($"您確定要徹底刪除排程「{SelectedJob.JobName}」嗎？這個動作無法復原。", "確認刪除", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (r != System.Windows.MessageBoxResult.Yes) return;

        try
        {
            await _apiService.DeleteJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"刪除失敗: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ExportAllJobsAsync()
    {
        try
        {
            var package = await _apiService.ExportJobsAsync();
            var dialog = new SaveFileDialog
            {
                Title = "匯出全部排程",
                Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
                FileName = $"scheduler-jobs-{DateTime.Now:yyyyMMdd-HHmmss}.json"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            await System.IO.File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(package, ExportJsonOptions));
            System.Windows.MessageBox.Show($"已匯出 {package.Jobs.Count} 筆排程。", "匯出完成");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"匯出失敗: {ex.Message}", "匯出失敗");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private async Task ExportSelectedJobAsync()
    {
        if (SelectedJob == null) return;

        try
        {
            var package = await _apiService.ExportJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
            var dialog = new SaveFileDialog
            {
                Title = "匯出選取排程",
                Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
                FileName = $"{SanitizeFileName(SelectedJob.JobGroup)}-{SanitizeFileName(SelectedJob.JobName)}.json"
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            await System.IO.File.WriteAllTextAsync(dialog.FileName, JsonSerializer.Serialize(package, ExportJsonOptions));
            System.Windows.MessageBox.Show($"已匯出 {package.Jobs.Count} 筆排程。", "匯出完成");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"匯出失敗: {ex.Message}", "匯出失敗");
        }
    }

    [RelayCommand]
    private async Task ImportJobsAsync()
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "匯入排程",
                Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
                Multiselect = false
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var json = await System.IO.File.ReadAllTextAsync(dialog.FileName);
            var package = JsonSerializer.Deserialize<JobExportPackage>(json, ExportJsonOptions);
            if (package == null || package.Jobs.Count == 0)
            {
                System.Windows.MessageBox.Show("匯入檔案沒有任何排程。", "匯入失敗");
                return;
            }

            var confirm = System.Windows.MessageBox.Show(
                $"即將匯入 {package.Jobs.Count} 筆排程；若名稱與群組相同，會更新既有排程。是否繼續？",
                "確認匯入",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (confirm != System.Windows.MessageBoxResult.Yes)
            {
                return;
            }

            var result = await _apiService.ImportJobsAsync(package);
            await LoadJobsAsync();

            var message = $"匯入完成：成功 {result.ImportedCount} 筆，失敗 {result.FailedCount} 筆。";
            if (result.Errors.Count > 0)
            {
                message += $"{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, result.Errors.Take(5))}";
            }

            System.Windows.MessageBox.Show(message, "匯入完成");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"匯入失敗: {ex.Message}", "匯入失敗");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private void ViewLogs()
    {
        if (SelectedJob == null) return;
        var window = new LogViewerWindow(SelectedJob.JobGroup, SelectedJob.JobName, _apiService);
        window.ShowDialog();
    }

    [RelayCommand]
    private void ViewSystemLogs()
    {
        var window = new SystemLogViewerWindow(_apiService);
        window.ShowDialog();
    }

    [RelayCommand]
    private void OpenWindowsImport()
    {
        var window = new WindowsImportWindow(_apiService);
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync();
        }
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }
}
