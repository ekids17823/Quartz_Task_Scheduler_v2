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
    private readonly UiSettingsStore _settingsStore;
    private readonly ConnectionDiagnosticsLog _connectionLog;
    private readonly ConnectionStateTracker _connectionState = new(OfflineFailureThreshold);
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public ObservableCollection<JobItemViewModel> Jobs { get; } = new();
    public ICollectionView JobsView { get; }
    public ObservableCollection<JobItemViewModel> SelectedJobs { get; } = new();
    public ObservableCollection<GroupTreeNodeViewModel> GroupTreeRoots { get; } = new();

    public event Action<IReadOnlyList<JobItemViewModel>>? RestoreMultiSelectionRequested;
    public event Action<JobItemViewModel>? RevealJobRequested;
    public event Action? ManageConnectionsRequested;

    private TimelineWindow? _timelineWindow;
    internal TimelineWindow? ActiveTimelineWindow => _timelineWindow;

    private (string Group, string Name)? _pendingRevealTarget;

    [ObservableProperty]
    private bool _isBatchRunning;

    [ObservableProperty]
    private string _batchProgressText = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(CanShowStartApiButton))]
    [NotifyCanExecuteChangedFor(nameof(StartLocalApiCommand))]
    private string _connectionVisualState = "Checking";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartApiButtonText))]
    [NotifyPropertyChangedFor(nameof(CanShowStartApiButton))]
    [NotifyCanExecuteChangedFor(nameof(StartLocalApiCommand))]
    private bool _isStartingApi;

    [ObservableProperty]
    private string _statusBarMessage = string.Empty;

    private string? _localApiExePath;
    internal string? LocalApiExePath
    {
        get => _localApiExePath;
        set
        {
            _localApiExePath = value;
            OnPropertyChanged(nameof(CanShowStartApiButton));
            StartLocalApiCommand.NotifyCanExecuteChanged();
        }
    }

    internal TimeSpan ApiLaunchTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal Func<string, bool>? LaunchApiHandler { get; set; }
    internal Func<string, bool>? ConfirmExePathHandler { get; set; }
    internal Func<string?>? BrowseExeFileHandler { get; set; }
    private bool _disposed;
    private bool _isExePathConfirmed;
    private bool _allowUiLaunch = true;
    private bool _prefilledLocalExeAttempted;
    private CancellationTokenSource? _apiLaunchCts;

    internal bool AllowUiLaunch
    {
        get => _allowUiLaunch;
        set
        {
            if (_allowUiLaunch == value) return;
            _allowUiLaunch = value;
            OnPropertyChanged(nameof(CanShowStartApiButton));
            StartLocalApiCommand.NotifyCanExecuteChanged();
        }
    }

    internal bool IsExePathConfirmed => _isExePathConfirmed;

    public bool CanShowStartApiButton =>
        (LocalApiUrlHelper.IsLoopbackAddress(_apiService.BaseUrl) || (_apiService.IsDefaultConnection && _apiService.IsLocalApi))
        && AllowUiLaunch
        && !string.IsNullOrWhiteSpace(LocalApiExePath)
        && (string.Equals(ConnectionVisualState, "Disconnected", StringComparison.Ordinal) || IsStartingApi);

    public string StartApiButtonText => IsStartingApi ? "啟動中..." : "啟動 API";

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

    public MainViewModel() : this(null, null)
    {
    }

    public MainViewModel(SchedulerApiService? apiService = null) : this(apiService, null)
    {
    }

    internal MainViewModel(SchedulerApiService? apiService, UiSettingsStore? settingsStore)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        _connectionLog = new ConnectionDiagnosticsLog();
        ApiHostName = _apiService.BaseUrl;
        ReloadLocalApiSettings();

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
        if (_disposed) return;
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

            if (_disposed) return;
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
        if (!IsConnected) InvalidateSnapshot();
        ConnectionVisualState = update.VisualState;
        ApiStatusText = update.StatusText;
        LastUpdatedText = update.LastUpdatedText;

        if (update.IsConnected)
        {
            if (IsStartingApi)
            {
                _apiLaunchCts?.Cancel();
                IsStartingApi = false;
                if (string.Equals(StatusBarMessage, "API 未在 30 秒內回應", StringComparison.Ordinal))
                {
                    StatusBarMessage = string.Empty;
                }
            }

            if (!_prefilledLocalExeAttempted && LocalApiUrlHelper.IsLoopbackAddress(_apiService.BaseUrl))
            {
                _prefilledLocalExeAttempted = true;
                _ = PrefillLoopbackExecutablePathAsync();
            }
        }
    }

    internal void ReloadLocalApiSettings()
    {
        var normalizedUrl = ConnectionWindows.Normalize(_apiService.BaseUrl) ?? _apiService.BaseUrl;
        var saved = _settingsStore.Load().Connections.Find(c => c.Url == normalizedUrl);
        AllowUiLaunch = saved?.CanLaunchFromUi ?? true;

        // 4 級優先順序：1. 已確認路徑 -> 2. 已保存(含預填)路徑 -> 3. 預設位置/開發輸出(僅預設連線) -> 4. 未設定
        if (saved != null && !string.IsNullOrWhiteSpace(saved.LocalApiExePath))
        {
            LocalApiExePath = saved.LocalApiExePath;
            _isExePathConfirmed = saved.IsExePathConfirmed;
            return;
        }

        if (_apiService.IsDefaultConnection)
        {
            LocalApiExePath = LocalApiLauncher.ResolveApiExePath();
            _isExePathConfirmed = !string.IsNullOrWhiteSpace(LocalApiExePath);
            return;
        }

        LocalApiExePath = null;
        _isExePathConfirmed = false;
    }

    private async Task PrefillLoopbackExecutablePathAsync()
    {
        if (_disposed || !LocalApiUrlHelper.IsLoopbackAddress(_apiService.BaseUrl))
        {
            return;
        }

        try
        {
            var status = await _apiService.GetSystemStatusAsync();
            if (_disposed || string.IsNullOrWhiteSpace(status.ExecutablePath))
            {
                return;
            }

            var exePath = status.ExecutablePath.Trim();
            var normalizedUrl = ConnectionWindows.Normalize(_apiService.BaseUrl);
            if (normalizedUrl != null)
            {
                bool hasExistingInStore = _settingsStore.Load().Connections.Any(c => c.Url == normalizedUrl);
                if (hasExistingInStore)
                {
                    _settingsStore.Update(data =>
                    {
                        var idx = data.Connections.FindIndex(c => c.Url == normalizedUrl);
                        if (idx >= 0 && string.IsNullOrWhiteSpace(data.Connections[idx].LocalApiExePath))
                        {
                            data.Connections[idx] = data.Connections[idx] with
                            {
                                LocalApiExePath = exePath,
                                IsExePathConfirmed = false
                            };
                        }
                    });
                }
            }

            if (string.IsNullOrWhiteSpace(LocalApiExePath))
            {
                LocalApiExePath = exePath;
                _isExePathConfirmed = false;
            }
        }
        catch
        {
        }
    }

    private void SaveConfirmedExePathToStore(string exePath)
    {
        var normalizedUrl = ConnectionWindows.Normalize(_apiService.BaseUrl);
        if (normalizedUrl == null) return;
        _settingsStore.Update(data =>
        {
            var idx = data.Connections.FindIndex(c => c.Url == normalizedUrl);
            if (idx >= 0)
            {
                data.Connections[idx] = data.Connections[idx] with
                {
                    LocalApiExePath = exePath,
                    IsExePathConfirmed = true
                };
            }
        });
    }

    private string? PromptBrowseApiExe()
    {
        if (BrowseExeFileHandler != null)
        {
            return BrowseExeFileHandler();
        }

        var dialog = new OpenFileDialog
        {
            Title = "選取本機 Scheduler.Api.exe",
            Filter = "Scheduler.Api.exe|Scheduler.Api.exe|執行檔 (*.exe)|*.exe",
            CheckFileExists = true
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private bool ConfirmExePathWithUser(string exePath, string actionLabel)
    {
        if (ConfirmExePathHandler != null)
        {
            return ConfirmExePathHandler(exePath);
        }

        var result = System.Windows.MessageBox.Show(
            $"確定要{actionLabel}以下本機 API 執行檔嗎？{Environment.NewLine}{Environment.NewLine}{exePath}",
            "確認本機 API 執行檔路徑",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        return result == System.Windows.MessageBoxResult.Yes;
    }

    private bool CanStartLocalApi() => !IsStartingApi && CanShowStartApiButton;

    [RelayCommand(CanExecute = nameof(CanStartLocalApi))]
    private async Task StartLocalApiAsync()
    {
        if (string.IsNullOrWhiteSpace(LocalApiExePath) || IsStartingApi)
        {
            return;
        }

        var targetExePath = LocalApiExePath;
        if (LaunchApiHandler == null)
        {
            if (!System.IO.File.Exists(targetExePath))
            {
                var picked = PromptBrowseApiExe();
                if (string.IsNullOrWhiteSpace(picked) || !System.IO.File.Exists(picked))
                {
                    StatusBarMessage = "已取消啟動（找不到本機 API 執行檔）。";
                    return;
                }

                targetExePath = picked;
                LocalApiExePath = picked;
                _isExePathConfirmed = true;
                SaveConfirmedExePathToStore(picked);
            }
            else if (!_isExePathConfirmed)
            {
                if (!ConfirmExePathWithUser(targetExePath, "啟動"))
                {
                    return;
                }

                _isExePathConfirmed = true;
                SaveConfirmedExePathToStore(targetExePath);
            }
        }
        else if (!_isExePathConfirmed && ConfirmExePathHandler != null)
        {
            if (!ConfirmExePathHandler(targetExePath))
            {
                return;
            }
            _isExePathConfirmed = true;
            SaveConfirmedExePathToStore(targetExePath);
        }

        _apiLaunchCts?.Cancel();
        _apiLaunchCts?.Dispose();
        var launchCts = new CancellationTokenSource(ApiLaunchTimeout);
        _apiLaunchCts = launchCts;
        var launchToken = launchCts.Token;

        StatusBarMessage = string.Empty;
        IsStartingApi = true;

        try
        {
            var launcher = LaunchApiHandler ?? LocalApiLauncher.StartApiProcess;
            if (!launcher(targetExePath))
            {
                StatusBarMessage = "無法啟動本機 API 執行檔。";
                return;
            }

            while (!launchToken.IsCancellationRequested)
            {
                try
                {
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(launchToken);
                    probeCts.CancelAfter(HealthCheckTimeout);
                    var health = await _apiService.CheckHealthAsync(probeCts.Token);
                    if (_disposed) return;
                    if (health != null)
                    {
                        var probeId = Interlocked.Increment(ref _nextProbeId);
                        ApplyConnectionState(_connectionState.ApplySuccess(probeId));
                        _ = RefreshJobsAsync(probeId, "api-launch");
                        StatusBarMessage = string.Empty;
                        return;
                    }
                }
                catch (OperationCanceledException) when (launchToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(350), launchToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            if (!_disposed && !IsConnected)
            {
                StatusBarMessage = "API 未在 30 秒內回應";
            }
        }
        finally
        {
            if (!_disposed) IsStartingApi = false;
        }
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
            if (_disposed) return;
            ApplyJobsSnapshot(jobs);
            _connectionLog.RecordJobsRefresh(true);
            ApplyConnectionState(_connectionState.ApplyJobsRefreshSuccess(DateTimeOffset.Now));
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            InvalidateSnapshot();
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
        var previousSelection = SelectedJobs.ToArray();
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

        PruneSelectedJobsAfterFilter(previousSelection);

        var nextGroupPath = GroupTreeBuilder.SyncTree(
            GroupTreeRoots,
            Jobs.Select(j => j.JobGroup),
            SelectedGroupPath);
        _hasSnapshot = true;
        _apiService.SetJobsOffline(false);
        if (!string.Equals(nextGroupPath, SelectedGroupPath, StringComparison.OrdinalIgnoreCase))
        {
            SelectedGroupPath = nextGroupPath;
            RefreshFilterPreservingSelection();
            TryRevealPendingJob();
            return;
        }

        NotifySelectionCommands();
        TryRevealPendingJob();
    }

    public void RequestRevealJob(string jobGroup, string jobName)
    {
        if (string.IsNullOrWhiteSpace(jobName))
        {
            return;
        }

        _pendingRevealTarget = (jobGroup ?? string.Empty, jobName);
    }

    private void TryRevealPendingJob()
    {
        if (!_pendingRevealTarget.HasValue)
        {
            return;
        }

        var (targetGroup, targetName) = _pendingRevealTarget.Value;
        var target = Jobs.FirstOrDefault(j =>
            string.Equals(j.JobGroup, targetGroup, StringComparison.OrdinalIgnoreCase)
            && string.Equals(j.JobName, targetName, StringComparison.OrdinalIgnoreCase));
        if (target == null)
        {
            return;
        }

        _pendingRevealTarget = null;

        // 切換群組樹到該排程的群組
        var normalizedGroup = GroupTreeBuilder.NormalizeGroupPath(target.JobGroup);
        if (!string.Equals(SelectedGroupPath, normalizedGroup, StringComparison.OrdinalIgnoreCase))
        {
            SelectedGroupPath = normalizedGroup;
            GroupTreeBuilder.SelectByPath(GroupTreeRoots, normalizedGroup);
        }

        // 清除會讓該排程被隱藏的篩選條件
        if (!MatchesStatusFilter(target, SelectedStatusFilter))
        {
            SelectedStatusFilter = "全部";
        }

        if (!string.IsNullOrWhiteSpace(_appliedSearchText) && !MatchesSearchFilter(target, _appliedSearchText))
        {
            _searchDebounceTimer.Stop();
            _appliedSearchText = string.Empty;
            SearchText = string.Empty;
        }

        SelectedJob = target;
        SetSelectedJobs(new[] { target });
        RefreshFilterPreservingSelection();
        RevealJobRequested?.Invoke(target);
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
        var previousSelection = SelectedJobs.ToArray();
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

        PruneSelectedJobsAfterFilter(previousSelection);
        NotifySelectionCommands();
    }

    private void PruneSelectedJobsAfterFilter(IEnumerable<JobItemViewModel> previousSelection)
    {
        // DataGrid can clear selection synchronously during a collection reset.
        var kept = previousSelection
            .Where(j => Jobs.Contains(j) && FilterJob(j))
            .ToList();

        if (SelectedJob == null && kept.Count > 0)
        {
            SelectedJob = kept[0];
        }

        if (!kept.SequenceEqual(SelectedJobs))
        {
            SelectedJobs.Clear();
            foreach (var item in kept)
            {
                SelectedJobs.Add(item);
            }
        }

        if (kept.Count > 0)
        {
            RestoreMultiSelectionRequested?.Invoke(kept);
        }
    }

    public void SetSelectedJobs(IEnumerable<JobItemViewModel> selectedItems)
    {
        SelectedJobs.Clear();
        foreach (var item in selectedItems)
        {
            if (item != null && !SelectedJobs.Contains(item))
            {
                SelectedJobs.Add(item);
            }
        }

        OnPropertyChanged(nameof(IsMultiSelect));
        NotifySelectionCommands();
    }

    public bool IsMultiSelect => SelectedJobs.Count > 1;

    private void UpdateFilterCount()
    {
        int total = Jobs.Count;
        int visible = Jobs.Count(FilterJob);
        int selected = SelectedJobs.Count;
        FilterCountText = selected == 0
            ? $"顯示 {visible} / 共 {total} 筆"
            : $"已選 {selected} · 顯示 {visible} / {total}";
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

        if (!MatchesSearchFilter(job, _appliedSearchText))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesSearchFilter(JobItemViewModel job, string searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        var keyword = searchText.Trim();
        return ContainsIgnoreCase(job.JobName, keyword)
            || ContainsIgnoreCase(job.JobGroup, keyword)
            || ContainsIgnoreCase(job.Description, keyword)
            || ContainsIgnoreCase(job.FileName, keyword)
            || ContainsIgnoreCase(job.Arguments, keyword);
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
        if (_disposed) return;
        _disposed = true;
        if (_timelineWindow != null)
        {
            var timeline = _timelineWindow;
            _timelineWindow = null;
            timeline.Close();
        }
        _apiLaunchCts?.Cancel();
        _apiLaunchCts?.Dispose();
        _refreshTimer.Stop();
        _searchDebounceTimer.Stop();
        _apiService.Dispose();
        await _connectionLog.DisposeAsync();
    }

    partial void OnSelectedJobChanged(JobItemViewModel? value)
    {
        if (SelectedJobs.Count <= 1)
        {
            SelectedJobs.Clear();
            if (value != null)
            {
                SelectedJobs.Add(value);
            }
        }

        OnPropertyChanged(nameof(IsMultiSelect));
        NotifySelectionCommands();
    }

    partial void OnIsBatchRunningChanged(bool value)
    {
        NotifySelectionCommands();
    }

    public string EnableToolTip => $"啟用 {GetTargetJobs().Count(j => j.IsDisabledState)} 筆";
    public string DisableToolTip => $"停用 {GetTargetJobs().Count(j => j.IsActiveState)} 筆";

    private void NotifySelectionCommands()
    {
        UpdateFilterCount();
        OnPropertyChanged(nameof(EnableToolTip));
        OnPropertyChanged(nameof(DisableToolTip));
        LoadJobsCommand.NotifyCanExecuteChanged();
        RenameGroupCommand.NotifyCanExecuteChanged();
        EnableGroupJobsCommand.NotifyCanExecuteChanged();
        DisableGroupJobsCommand.NotifyCanExecuteChanged();
        AddJobInGroupCommand.NotifyCanExecuteChanged();
        OpenAddJobCommand.NotifyCanExecuteChanged();
        ImportJobsCommand.NotifyCanExecuteChanged();
        OpenWindowsImportCommand.NotifyCanExecuteChanged();
        ExportAllJobsCommand.NotifyCanExecuteChanged();
        RunJobCommand.NotifyCanExecuteChanged();
        EndJobCommand.NotifyCanExecuteChanged();
        DisableJobCommand.NotifyCanExecuteChanged();
        EnableJobCommand.NotifyCanExecuteChanged();
        EditJobCommand.NotifyCanExecuteChanged();
        DuplicateJobCommand.NotifyCanExecuteChanged();
        DeleteJobCommand.NotifyCanExecuteChanged();
        ViewLogsCommand.NotifyCanExecuteChanged();
        ViewLastOutputCommand.NotifyCanExecuteChanged();
        ExportSelectedJobCommand.NotifyCanExecuteChanged();
    }

    private bool _hasSnapshot;

    private void InvalidateSnapshot()
    {
        _hasSnapshot = false;
        _apiService.SetJobsOffline(true);
        NotifySelectionCommands();
    }

    private bool CanStartNewAction() => _hasSnapshot && !IsBatchRunning;
    private bool CanEditJob() => _hasSnapshot && HasSelectedJob();
    private bool CanDeleteJob() => _hasSnapshot && HasAnySelectedJob();
    private bool HasSelectedJob() => !IsBatchRunning && SelectedJob != null && SelectedJobs.Count <= 1;
    public bool CanViewLastOutput() => HasSelectedJob() && SelectedJob != null && SelectedJob.LastResultKind != LastResultKind.NeverRun;
    private bool HasAnySelectedJob() => !IsBatchRunning && (SelectedJobs.Count > 0 || SelectedJob != null);
    private bool CanUseActiveJob()
    {
        if (!CanStartNewAction()) return false;
        var targets = GetTargetJobs();
        return targets.Count > 1
            ? targets.Any(j => j.IsActiveState)
            : SelectedJob?.IsActiveState == true;
    }

    private bool CanEnableSelectedJob()
    {
        if (!CanStartNewAction()) return false;
        var targets = GetTargetJobs();
        return targets.Count > 1
            ? targets.Any(j => j.IsDisabledState)
            : SelectedJob?.IsDisabledState == true;
    }

    private List<JobItemViewModel> GetTargetJobs()
    {
        if (SelectedJobs.Count > 0)
        {
            return SelectedJobs.ToList();
        }

        return SelectedJob != null ? new List<JobItemViewModel> { SelectedJob } : new List<JobItemViewModel>();
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private void OpenAddJob()
    {
        if (!CanStartNewAction()) return;
        var vm = new AddJobViewModel(null, _apiService);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditJob))]
    private void EditJob()
    {
        if (!CanEditJob()) return;
        if (SelectedJob == null) return;
        var vm = new AddJobViewModel(SelectedJob, _apiService);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditJob))]
    private void DuplicateJob()
    {
        if (!CanEditJob()) return;
        if (SelectedJob == null) return;
        var suggestedName = GenerateDuplicateName(
            SelectedJob.JobName,
            SelectedJob.JobGroup,
            Jobs.Select(j => (j.JobGroup, j.JobName)));
        var vm = AddJobViewModel.CreateForDuplicate(SelectedJob, suggestedName, _apiService);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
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
        if (!CanUseActiveJob()) return;
        var targets = GetTargetJobs();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var single = targets[0];
            try
            {
                await _apiService.TriggerJobAsync(single.JobGroup, single.JobName);
                await LoadJobsAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"執行失敗: {ex.Message}");
            }
            return;
        }

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && j.IsActiveState,
            j => _apiService.TriggerJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次執行結果", result);
    }

    [RelayCommand(CanExecute = nameof(CanEndJob))]
    private async Task EndJobAsync()
    {
        if (!CanEndJob()) return;
        var targets = GetTargetJobs();
        var running = targets.Where(j => j.State == "執行中").ToList();
        var message = targets.Count == 1
            ? $"您確定要強制結束正在執行的排程「{JobLabel(running[0])}」嗎？這會傳送中斷訊號給程序。"
            : $"確定要結束 {running.Count} 個排程嗎？{Environment.NewLine}" +
              string.Join(Environment.NewLine, running.Select(j => $"• {JobLabel(j)}"));
        if (!ConfirmAction("確認結束", message) || !_hasSnapshot) return;

        try
        {
            // Only confirmed jobs still running in the fresh server snapshot may be interrupted.
            var current = (await _apiService.GetAllJobsAsync()).Where(j => j.State == "執行中")
                .Select(j => (j.JobGroup, j.JobName)).ToHashSet();
            bool Eligible(JobItemViewModel job) => _hasSnapshot && running.Contains(job) && job.State == "執行中"
                && current.Contains((job.JobGroup, job.JobName));
            if (targets.Count == 1)
            {
                var single = targets[0];
                if (Eligible(single))
                {
                    await _apiService.InterruptJobAsync(single.JobGroup, single.JobName);
                    await Task.Delay(1000);
                }
                await LoadJobsAsync();
                return;
            }

            var result = await RunBatchAsync(targets, Eligible, j => _apiService.InterruptJobAsync(j.JobGroup, j.JobName));
            await LoadJobsAsync();
            ShowBatchResultDialog("批次結束結果", result);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"結束失敗: {ex.Message}");
        }
    }

    private bool CanEndJob() => CanStartNewAction() && GetTargetJobs().Any(j => j.State == "執行中");

    [RelayCommand(CanExecute = nameof(CanUseActiveJob))]
    private async Task DisableJobAsync()
    {
        if (!CanUseActiveJob()) return;
        var targets = GetTargetJobs();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var single = targets[0];
            try
            {
                await _apiService.PauseJobAsync(single.JobGroup, single.JobName);
                await LoadJobsAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"停用失敗: {ex.Message}");
            }
            return;
        }

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && j.IsActiveState,
            j => _apiService.PauseJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次停用結果", result);
    }

    [RelayCommand(CanExecute = nameof(CanEnableSelectedJob))]
    private async Task EnableJobAsync()
    {
        if (!CanEnableSelectedJob()) return;
        var targets = GetTargetJobs();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var single = targets[0];
            try
            {
                await _apiService.ResumeJobAsync(single.JobGroup, single.JobName);
                await LoadJobsAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"啟用失敗: {ex.Message}");
            }
            return;
        }

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && j.IsDisabledState,
            j => _apiService.ResumeJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次啟用結果", result);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteJob))]
    private async Task DeleteJobAsync()
    {
        if (!CanDeleteJob()) return;
        var targets = GetTargetJobs();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var single = targets[0];
            if (!ConfirmDelete($"您確定要徹底刪除排程「{JobLabel(single)}」嗎？這個動作無法復原。") || !_hasSnapshot || !Jobs.Contains(single)) return;

            try
            {
                await _apiService.DeleteJobAsync(single.JobGroup, single.JobName);
                await LoadJobsAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"刪除失敗: {ex.Message}");
            }
            return;
        }

        if (!ConfirmDelete(BuildBatchDeleteConfirmMessage(targets))) return;

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && Jobs.Contains(j),
            j => _apiService.DeleteJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次刪除結果", result);
    }

    private static string JobLabel(JobItemViewModel job) => $"{job.JobGroup}.{job.JobName}";

    private bool ConfirmDelete(string message) => ConfirmAction("確認刪除", message);

    private bool ConfirmAction(string title, string message)
    {
        var dialog = new DeleteConfirmationWindow(_apiService.FormatWindowTitle(title), message)
        {
            Owner = _apiService.Owner
        };
        _apiService.TrackWindow(dialog, title);
        return dialog.ShowDialog() == true;
    }

    public static string BuildBatchDeleteConfirmMessage(IReadOnlyList<JobItemViewModel> targets)
    {
        var previewNames = targets.Take(10).Select(t => $"• {JobLabel(t)}");
        var listText = string.Join(Environment.NewLine, previewNames);
        if (targets.Count > 10)
        {
            listText += $"{Environment.NewLine}…等共 {targets.Count} 個排程";
        }
        return $"確定要刪除 {targets.Count} 個排程嗎？{Environment.NewLine}{Environment.NewLine}{listText}";
    }

    public sealed record BatchOperationResult(
        int Succeeded,
        int Skipped,
        int Failed,
        IReadOnlyList<JobImportDetail> Rows)
    {
        public IReadOnlyList<string> Details => Rows.Select(row => string.IsNullOrEmpty(row.Message)
            ? $"{row.JobKey}：{row.Action}"
            : $"{row.JobKey}：{row.Action}（{row.Message}）").ToArray();
    }

    public async Task<BatchOperationResult> RunBatchAsync(
        IReadOnlyList<JobItemViewModel> targets,
        Func<JobItemViewModel, bool> isApplicable,
        Func<JobItemViewModel, Task> apiAction)
    {
        if (IsBatchRunning)
        {
            return new BatchOperationResult(0, 0, 0, Array.Empty<JobImportDetail>());
        }

        IsBatchRunning = true;
        int succeeded = 0;
        int skipped = 0;
        int failed = 0;
        var details = new List<JobImportDetail>(targets.Count);

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                var item = targets[i];
                var identity = $"{item.JobGroup}.{item.JobName}";
                BatchProgressText = $"處理中 {i + 1}/{targets.Count}";

                if (!isApplicable(item))
                {
                    skipped++;
                    details.Add(new JobImportDetail { JobKey = identity, Action = "略過" });
                    continue;
                }

                try
                {
                    await apiAction(item);
                    succeeded++;
                    details.Add(new JobImportDetail { JobKey = identity, Action = "成功" });
                }
                catch (Exception ex)
                {
                    failed++;
                    details.Add(new JobImportDetail { JobKey = identity, Action = "失敗", Message = ex.Message });
                }
            }
        }
        finally
        {
            BatchProgressText = string.Empty;
            IsBatchRunning = false;
        }

        return new BatchOperationResult(succeeded, skipped, failed, details);
    }

    private void ShowBatchResultDialog(string title, BatchOperationResult result)
    {
        var summary = $"成功 {result.Succeeded} 筆、略過 {result.Skipped} 筆、失敗 {result.Failed} 筆";
        new BatchResultWindow(title, summary, BatchResultWindow.GroupDetails(result.Rows), _apiService)
        {
            Owner = _apiService.Owner
        }.ShowDialog();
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

    [RelayCommand(CanExecute = nameof(HasAnySelectedJob))]
    private async Task ExportSelectedJobAsync()
    {
        var targets = GetTargetJobs();
        if (targets.Count == 0) return;

        if (targets.Count == 1)
        {
            var single = targets[0];
            try
            {
                var package = await _apiService.ExportJobAsync(single.JobGroup, single.JobName);
                var dialog = new SaveFileDialog
                {
                    Title = "匯出選取排程",
                    Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
                    FileName = $"{SanitizeFileName(single.JobGroup)}-{SanitizeFileName(single.JobName)}.json"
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
            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "匯出選取排程",
            Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
            FileName = $"scheduler-selected-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (saveDialog.ShowDialog() != true)
        {
            return;
        }

        var merged = new JobExportPackage();
        var batchResult = await RunBatchAsync(
            targets,
            _ => true,
            async j =>
            {
                var pkg = await _apiService.ExportJobAsync(j.JobGroup, j.JobName);
                merged.Jobs.AddRange(pkg.Jobs);
            });

        if (merged.Jobs.Count > 0)
        {
            await System.IO.File.WriteAllTextAsync(saveDialog.FileName, JsonSerializer.Serialize(merged, ExportJsonOptions));
        }

        ShowBatchResultDialog("批次匯出結果", batchResult);
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private async Task ImportJobsAsync()
    {
        if (!CanStartNewAction()) return;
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
            if (package?.Jobs is not { Count: > 0 })
            {
                System.Windows.MessageBox.Show("匯入檔案沒有任何排程。", "匯入失敗");
                return;
            }

            var window = new JsonImportWindow(package, _apiService);
            if (window.ShowDialog() != true || window.ViewModel.FinalResult == null)
            {
                return;
            }

            var result = window.ViewModel.FinalResult;
            if (result.ImportedCount == 1 && window.ViewModel.ImportedItemsSnapshot.Count == 1)
            {
                var imported = window.ViewModel.ImportedItemsSnapshot[0];
                RequestRevealJob(imported.JobGroup, imported.JobName);
            }
            await LoadJobsAsync();

            var resultDialog = JsonImportWindow.CreateResultDialog(result, _apiService);
            resultDialog.Owner = _apiService.Owner;
            resultDialog.ShowDialog();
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

    [RelayCommand(CanExecute = nameof(CanViewLastOutput))]
    private void ViewLastOutput()
    {
        if (SelectedJob == null) return;
        var vm = new AddJobViewModel(SelectedJob, _apiService);
        vm.FocusLatestExecutionResult();
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }
    }

    [RelayCommand]
    private void ViewSystemLogs()
    {
        var window = new SystemLogViewerWindow(_apiService);
        window.ShowDialog();
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private void OpenWindowsImport()
    {
        if (!CanStartNewAction()) return;
        var viewModel = new WindowsImportViewModel(_apiService);
        var window = new WindowsImportWindow(viewModel);
        if (window.ShowDialog() == true)
        {
            if (viewModel.SingleImportedJob is { } importedJob)
            {
                RequestRevealJob(importedJob.JobGroup, importedJob.JobName);
            }
            _ = LoadJobsAsync();
        }
    }

    [RelayCommand]
    private void OpenExecutionHistory()
    {
        var groups = Jobs
            .Select(j => j.JobGroup)
            .Where(g => !string.IsNullOrWhiteSpace(g));
        var vm = new ExecutionHistoryViewModel(_apiService, groups, OpenJobHistoryByLogIdAsync);
        var window = new ExecutionHistoryWindow(vm);
        if (_apiService.Owner is System.Windows.Window owner && owner != window)
        {
            window.Owner = owner;
        }
        window.ShowDialog();
    }

    private async Task<bool> OpenJobHistoryByLogIdAsync(string group, string name, long logId)
    {
        var target = Jobs.FirstOrDefault(j =>
            string.Equals(j.JobGroup, group, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(j.JobName, name, StringComparison.OrdinalIgnoreCase));

        if (target == null)
        {
            try
            {
                var remoteJobs = await _apiService.GetAllJobsAsync();
                var matchedInfo = remoteJobs.FirstOrDefault(j =>
                    string.Equals(j.JobGroup, group, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(j.JobName, name, StringComparison.OrdinalIgnoreCase));
                if (matchedInfo != null)
                {
                    target = new JobItemViewModel();
                    target.UpdateFromInfo(matchedInfo);
                }
            }
            catch
            {
                return false;
            }
        }

        if (target == null)
        {
            return false;
        }

        var vm = new AddJobViewModel(target, _apiService);
        vm.FocusHistoryLogById(logId);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }

        return true;
    }

    [RelayCommand]
    private void OpenTimeline()
    {
        if (_timelineWindow is { IsLoaded: true })
        {
            if (_timelineWindow.WindowState == System.Windows.WindowState.Minimized)
            {
                _timelineWindow.WindowState = System.Windows.WindowState.Normal;
            }
            _timelineWindow.Activate();
            return;
        }

        var groups = Jobs
            .Select(j => j.JobGroup)
            .Where(g => !string.IsNullOrWhiteSpace(g));
        var vm = new TimelineViewModel(_apiService, groups, OpenJobDetailsAsync);
        var window = new TimelineWindow(vm, _settingsStore);
        if (_apiService.Owner is System.Windows.Window owner && owner != window && owner.IsLoaded)
        {
            window.Owner = owner;
        }
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_timelineWindow, window))
            {
                _timelineWindow = null;
            }
        };
        _timelineWindow = window;
        window.Show();
    }

    private async Task<bool> OpenJobDetailsAsync(string group, string name)
    {
        var target = Jobs.FirstOrDefault(j =>
            string.Equals(j.JobGroup, group, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(j.JobName, name, StringComparison.OrdinalIgnoreCase));

        if (target == null)
        {
            try
            {
                var remoteJobs = await _apiService.GetAllJobsAsync();
                var matchedInfo = remoteJobs.FirstOrDefault(j =>
                    string.Equals(j.JobGroup, group, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(j.JobName, name, StringComparison.OrdinalIgnoreCase));
                if (matchedInfo != null)
                {
                    target = new JobItemViewModel();
                    target.UpdateFromInfo(matchedInfo);
                }
            }
            catch
            {
                return false;
            }
        }

        if (target == null)
        {
            return false;
        }

        var vm = new AddJobViewModel(target, _apiService);
        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }

        return true;
    }

    [RelayCommand]
    private void OpenSystemStatus() => OpenSystemStatusCore(focusStartupSection: false);

    [RelayCommand]
    private void OpenStartupManagement() => OpenSystemStatusCore(focusStartupSection: true);

    [RelayCommand]
    private void ManageConnections() => ManageConnectionsRequested?.Invoke();

    private void OpenSystemStatusCore(bool focusStartupSection)
    {
        var vm = new SystemStatusViewModel(_apiService, null, null, _settingsStore);
        var window = new SystemStatusWindow(vm, _settingsStore)
        {
            FocusStartupOnLoad = focusStartupSection
        };
        if (_apiService.Owner is System.Windows.Window owner && owner != window && owner.IsLoaded)
        {
            window.Owner = owner;
        }
        window.ShowDialog();
        ReloadLocalApiSettings();
    }

    public static List<JobItemViewModel> FilterJobsInGroupSubtree(IEnumerable<JobItemViewModel> jobs, string? groupPath)
    {
        if (groupPath == null)
        {
            return jobs.ToList();
        }

        return jobs.Where(j => MatchesGroupFilter(j, groupPath)).ToList();
    }

    public GroupTreeNodeViewModel? FindSelectedGroupNode()
    {
        return FindSelectedRecursive(GroupTreeRoots);
    }

    private static GroupTreeNodeViewModel? FindSelectedRecursive(IEnumerable<GroupTreeNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsSelected)
            {
                return node;
            }
            var child = FindSelectedRecursive(node.Children);
            if (child != null)
            {
                return child;
            }
        }
        return null;
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private void AddJobInGroup(GroupTreeNodeViewModel? node)
    {
        if (!CanStartNewAction()) return;
        var target = node ?? FindSelectedGroupNode();
        var vm = new AddJobViewModel(null, _apiService);
        if (target != null && !string.IsNullOrWhiteSpace(target.FullPath))
        {
            vm.JobGroup = target.FullPath;
            vm.MarkCleanSnapshot();
        }

        var window = new AddJobWindow(vm);
        if (window.ShowDialog() == true)
        {
            if (vm.ResultRequest != null)
            {
                RequestRevealJob(vm.ResultRequest.JobGroup, vm.ResultRequest.JobName);
            }
            _ = LoadJobsAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private async Task DisableGroupJobsAsync(GroupTreeNodeViewModel? node)
    {
        if (!CanStartNewAction()) return;
        var target = node ?? FindSelectedGroupNode();
        var targets = FilterJobsInGroupSubtree(Jobs, target?.FullPath);
        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("此群組內沒有任何排程。", "停用群組排程");
            return;
        }

        var groupLabel = string.IsNullOrEmpty(target?.FullPath) ? (target?.Name ?? "全部排程") : target.FullPath;
        var confirm = System.Windows.MessageBox.Show(
            $"確定要停用「{groupLabel}」內的全部排程（共 {targets.Count} 筆）嗎？",
            _apiService.FormatWindowTitle("確認停用群組"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && j.IsActiveState,
            j => _apiService.PauseJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次停用結果", result);
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private async Task EnableGroupJobsAsync(GroupTreeNodeViewModel? node)
    {
        if (!CanStartNewAction()) return;
        var target = node ?? FindSelectedGroupNode();
        var targets = FilterJobsInGroupSubtree(Jobs, target?.FullPath);
        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("此群組內沒有任何排程。", "啟用群組排程");
            return;
        }

        var groupLabel = string.IsNullOrEmpty(target?.FullPath) ? (target?.Name ?? "全部排程") : target.FullPath;
        var confirm = System.Windows.MessageBox.Show(
            $"確定要啟用「{groupLabel}」內的全部排程（共 {targets.Count} 筆）嗎？",
            _apiService.FormatWindowTitle("確認啟用群組"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        var result = await RunBatchAsync(
            targets,
            j => _hasSnapshot && j.IsDisabledState,
            j => _apiService.ResumeJobAsync(j.JobGroup, j.JobName));
        await LoadJobsAsync();
        ShowBatchResultDialog("批次啟用結果", result);
    }

    [RelayCommand]
    private async Task ExportGroupJobsAsync(GroupTreeNodeViewModel? node)
    {
        var target = node ?? FindSelectedGroupNode();
        var targets = FilterJobsInGroupSubtree(Jobs, target?.FullPath);
        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("此群組內沒有任何排程。", "匯出群組");
            return;
        }

        var label = string.IsNullOrWhiteSpace(target?.FullPath) ? "all-groups" : SanitizeFileName(target.FullPath);
        var saveDialog = new SaveFileDialog
        {
            Title = "匯出群組排程",
            Filter = "Quartz Scheduler 匯出檔 (*.json)|*.json|所有檔案 (*.*)|*.*",
            FileName = $"group-{label}-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (saveDialog.ShowDialog() != true)
        {
            return;
        }

        var merged = new JobExportPackage();
        var result = await RunBatchAsync(
            targets,
            _ => true,
            async j =>
            {
                var pkg = await _apiService.ExportJobAsync(j.JobGroup, j.JobName);
                merged.Jobs.AddRange(pkg.Jobs);
            });

        if (merged.Jobs.Count > 0)
        {
            await System.IO.File.WriteAllTextAsync(saveDialog.FileName, JsonSerializer.Serialize(merged, ExportJsonOptions));
        }

        ShowBatchResultDialog("匯出群組結果", result);
    }

    [RelayCommand(CanExecute = nameof(CanStartNewAction))]
    private async Task RenameGroupAsync(GroupTreeNodeViewModel? node)
    {
        if (!CanStartNewAction()) return;
        var target = node ?? FindSelectedGroupNode();
        if (target == null || !target.CanRenameGroup || string.IsNullOrWhiteSpace(target.FullPath))
        {
            return;
        }

        var newGroup = PromptNewGroupName(target.FullPath);
        if (string.IsNullOrWhiteSpace(newGroup) || string.Equals(newGroup.Trim(), target.FullPath, StringComparison.Ordinal))
        {
            return;
        }

        newGroup = newGroup.Trim();

        try
        {
            var dryResult = await _apiService.RenameGroupAsync(target.FullPath, newGroup, dryRun: true);
            if (dryResult.Failed.Count > 0)
            {
                var errLines = dryResult.Failed.Take(15).Select(f => $"• {f.From}：{f.Error}");
                System.Windows.MessageBox.Show(
                    $"無法重新命名群組：{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, errLines)}",
                    "重新命名群組失敗");
                return;
            }

            if (!_hasSnapshot) return;
            var realResult = await _apiService.RenameGroupAsync(target.FullPath, newGroup, dryRun: false);
            if (realResult.Failed.Count > 0)
            {
                var errLines = realResult.Failed.Take(15).Select(f => $"• {f.From}：{f.Error}");
                System.Windows.MessageBox.Show(
                    $"重新命名群組部分失敗：{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, errLines)}",
                    "重新命名群組");
            }
            else
            {
                SelectedGroupPath = newGroup;
                System.Windows.MessageBox.Show($"已重新命名 {realResult.Renamed.Count} 筆", "重新命名群組");
            }

            await LoadJobsAsync();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"重新命名群組失敗: {ex.Message}", "重新命名群組失敗");
        }
    }

    private string? PromptNewGroupName(string currentGroup)
    {
        string? result = null;
        var prompt = CreateGroupRenamePrompt(currentGroup, value => result = value);
        _apiService.TrackWindow(prompt, prompt.Title);
        prompt.Owner = _apiService.Owner;
        prompt.ShowDialog();
        return result;
    }

    internal static System.Windows.Window CreateGroupRenamePrompt(string currentGroup, Action<string?> complete)
    {
        var prompt = new System.Windows.Window
        {
            Title = "重新命名群組",
            Width = 420,
            Height = 220,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        prompt.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PanelBrush");
        prompt.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextFillColorPrimaryBrush");

        var grid = new System.Windows.Controls.Grid { Margin = new System.Windows.Thickness(20) };
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });

        var label = new System.Windows.Controls.TextBlock { Text = "新群組名稱：", Margin = new System.Windows.Thickness(0, 0, 0, 6) };
        System.Windows.Controls.Grid.SetRow(label, 0);

        var input = new System.Windows.Controls.TextBox { Text = currentGroup, Margin = new System.Windows.Thickness(0, 0, 0, 14) };
        System.Windows.Automation.AutomationProperties.SetName(input, "新群組名稱");
        input.SelectAll();
        System.Windows.Controls.Grid.SetRow(input, 1);

        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Bottom
        };
        System.Windows.Controls.Grid.SetRow(buttons, 2);

        var okBtn = new Wpf.Ui.Controls.Button { Content = "確定", Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, Width = 80, IsDefault = true, Margin = new System.Windows.Thickness(0, 0, 8, 0) };
        okBtn.Click += (_, _) => { complete(input.Text); prompt.Close(); };
        var cancelBtn = new Wpf.Ui.Controls.Button { Content = "取消", Width = 80, IsCancel = true };
        cancelBtn.Click += (_, _) => { complete(null); prompt.Close(); };

        buttons.Children.Add(okBtn);
        buttons.Children.Add(cancelBtn);

        grid.Children.Add(label);
        grid.Children.Add(input);
        grid.Children.Add(buttons);
        prompt.Content = grid;
        prompt.Loaded += (_, _) => input.Focus();
        return prompt;
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }
}
