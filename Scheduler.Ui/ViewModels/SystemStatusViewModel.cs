using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public sealed class SystemJobStatusRowViewModel
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string EnabledDisplay => Enabled ? "啟用" : "停用";
    public string Schedule { get; set; } = string.Empty;
    public string NextFireTimeDisplay { get; set; } = "無";
    public string LastRunTimeDisplay { get; set; } = "無";
    public string LastResult { get; set; } = string.Empty;
    public string LastMessage { get; set; } = string.Empty;
}

public partial class SystemStatusViewModel : ObservableObject
{
    internal bool IsClosed { get; set; }
    private readonly SchedulerApiService _apiService;
    internal SchedulerApiService ApiService => _apiService;
    private readonly IStartupTaskService _startupTaskService;
    private readonly UiSettingsStore _settingsStore;
    private readonly bool _hasExplicitPathOverride;
    private bool _isExePathConfirmed;
    private string? _localApiExePath;

    internal Func<string, bool>? ConfirmExePathHandler { get; set; }
    internal Func<string?>? BrowseExeFileHandler { get; set; }

    public bool IsLocalApi => _apiService.IsLocalApi;
    public bool IsLoopbackApi => LocalApiUrlHelper.IsLoopbackAddress(_apiService.BaseUrl);
    public string UiVersion { get; }
    public string DetectedApiExePathDisplay => string.IsNullOrWhiteSpace(_localApiExePath)
        ? "(找不到 Scheduler.Api.exe)"
        : (_isExePathConfirmed || _hasExplicitPathOverride ? _localApiExePath! : $"{_localApiExePath}（已預填，待確認）");

    public ObservableCollection<SystemJobStatusRowViewModel> SystemJobs { get; } = new();

    [ObservableProperty]
    private string _apiVersion = "-";

    [ObservableProperty]
    private string _startedAtDisplay = "-";

    [ObservableProperty]
    private string _processIdDisplay = "-";

    [ObservableProperty]
    private string _workingSetDisplay = "-";

    [ObservableProperty]
    private string _databasePath = "-";

    [ObservableProperty]
    private string _databaseSizeDisplay = "-";

    [ObservableProperty]
    private string _walSizeDisplay = "-";

    [ObservableProperty]
    private string _freeDiskDisplay = "-";

    [ObservableProperty]
    private string _jobsSummaryDisplay = "-";

    [ObservableProperty]
    private string _backupDirectory = string.Empty;

    [ObservableProperty]
    private string _backupCountDisplay = "-";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegisterOrUpdateStartupCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnregisterStartupCommand))]
    private bool _isStartupRegistered;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegisterStartupButtonText))]
    private bool _isStartupPathMismatch;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegisterOrUpdateStartupCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnregisterStartupCommand))]
    private bool _isStartupNameConflict;

    [ObservableProperty]
    private string _startupTaskName = "-";

    [ObservableProperty]
    private string _startupStatusText = "未註冊";

    [ObservableProperty]
    private string _startupRegisteredPathText = "-";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegisterOrUpdateStartupCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnregisterStartupCommand))]
    private bool _isRunningStartupAction;

    public bool CanManageStartupTask => IsLocalApi && !string.IsNullOrWhiteSpace(_localApiExePath);
    public string RegisterStartupButtonText => IsStartupPathMismatch ? "更新自動啟動" : "註冊自動啟動";

    public SystemStatusViewModel(SchedulerApiService? apiService = null)
        : this(apiService, null, null, null)
    {
    }

    internal SystemStatusViewModel(
        SchedulerApiService? apiService,
        IStartupTaskService? startupTaskService,
        string? localApiExePathOverride = null,
        UiSettingsStore? settingsStore = null)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _startupTaskService = startupTaskService ?? new StartupTaskManager();
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        _hasExplicitPathOverride = localApiExePathOverride != null;
        if (_hasExplicitPathOverride)
        {
            _localApiExePath = localApiExePathOverride;
            _isExePathConfirmed = !string.IsNullOrWhiteSpace(localApiExePathOverride);
        }
        else
        {
            ResolveExePathFromSettingsOrFallback();
        }
        UiVersion = typeof(SystemStatusViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(SystemStatusViewModel).Assembly.GetName().Version?.ToString()
            ?? string.Empty;
        RefreshStartupStatus();
    }

    private void ResolveExePathFromSettingsOrFallback()
    {
        var normalizedUrl = ConnectionWindows.Normalize(_apiService.BaseUrl) ?? _apiService.BaseUrl;
        var saved = _settingsStore.Load().Connections.Find(c => c.Url == normalizedUrl);

        // 1. 使用者已確認或指定 2. 預填路徑 3. 預設安裝/開發建置位置(僅預設連線) 4. 找不到時保留給使用者瀏覽
        if (saved != null && !string.IsNullOrWhiteSpace(saved.LocalApiExePath))
        {
            _localApiExePath = saved.LocalApiExePath;
            _isExePathConfirmed = saved.IsExePathConfirmed;
            return;
        }

        if (_apiService.IsDefaultConnection)
        {
            _localApiExePath = LocalApiLauncher.ResolveApiExePath();
            _isExePathConfirmed = !string.IsNullOrWhiteSpace(_localApiExePath);
            return;
        }

        _localApiExePath = null;
        _isExePathConfirmed = false;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        StatusMessage = "讀取系統狀態中...";
        RefreshStartupStatus();
        try
        {
            var status = await _apiService.GetSystemStatusAsync();
            if (IsClosed) return;
            if (!_hasExplicitPathOverride && IsLoopbackApi && !string.IsNullOrWhiteSpace(status.ExecutablePath))
            {
                var prefill = status.ExecutablePath.Trim();
                var normalizedUrl = ConnectionWindows.Normalize(_apiService.BaseUrl);
                if (normalizedUrl != null)
                {
                    _settingsStore.Update(data =>
                    {
                        var idx = data.Connections.FindIndex(c => c.Url == normalizedUrl);
                        if (idx >= 0 && string.IsNullOrWhiteSpace(data.Connections[idx].LocalApiExePath))
                        {
                            data.Connections[idx] = data.Connections[idx] with
                            {
                                LocalApiExePath = prefill,
                                IsExePathConfirmed = false
                            };
                        }
                    });
                }

                if (string.IsNullOrWhiteSpace(_localApiExePath))
                {
                    _localApiExePath = prefill;
                    _isExePathConfirmed = false;
                    NotifyExePathStateChanged();
                    RefreshStartupStatus();
                }
            }
            ApplyStatus(status);
            StatusMessage = $"已更新（{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            if (IsClosed) return;
            StatusMessage = $"讀取系統狀態失敗：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void NotifyExePathStateChanged()
    {
        OnPropertyChanged(nameof(CanManageStartupTask));
        OnPropertyChanged(nameof(DetectedApiExePathDisplay));
        RegisterOrUpdateStartupCommand.NotifyCanExecuteChanged();
        UnregisterStartupCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void BrowseApiExe()
    {
        if (!IsLocalApi) return;
        string? picked;
        if (BrowseExeFileHandler != null)
        {
            picked = BrowseExeFileHandler();
        }
        else
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "選取 Scheduler.Api.exe",
                Filter = "Scheduler.Api.exe|Scheduler.Api.exe|執行檔 (*.exe)|*.exe",
                CheckFileExists = true
            };
            picked = dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        if (string.IsNullOrWhiteSpace(picked)) return;
        _localApiExePath = picked.Trim();
        _isExePathConfirmed = true;
        PersistConfirmedExePath(_localApiExePath);
        NotifyExePathStateChanged();
        RefreshStartupStatus();
        StatusMessage = $"已選取並確認本機 API 路徑：{_localApiExePath}";
    }

    private void PersistConfirmedExePath(string exePath)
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

    public void RefreshStartupStatus()
    {
        if (!IsLocalApi)
        {
            IsStartupRegistered = false;
            IsStartupPathMismatch = false;
            IsStartupNameConflict = false;
            StartupTaskName = "-";
            StartupStatusText = "僅限本機連線管理";
            StartupRegisteredPathText = "-";
            return;
        }

        var query = _startupTaskService.QueryStatus(_localApiExePath);
        IsStartupRegistered = query.IsRegistered;
        IsStartupPathMismatch = (query.IsPathMismatch || query.IsLegacy) && !query.IsNameConflict;
        IsStartupNameConflict = query.IsNameConflict;
        StartupTaskName = query.TaskName ?? "-";
        if (!string.IsNullOrWhiteSpace(query.ErrorMessage))
        {
            StartupStatusText = query.ErrorMessage!;
        }
        else
        {
            StartupStatusText = query.IsRegistered
                ? (query.IsNameConflict
                    ? "名稱已被其他實例使用，請改實例資料夾名稱"
                    : "已註冊（登入時啟動，每 5 分鐘檢查）")
                : "未註冊";
        }

        StartupRegisteredPathText = string.IsNullOrWhiteSpace(query.RegisteredExePath)
            ? "-"
            : query.RegisteredExePath;
    }

    private bool CanExecuteRegisterOrUpdateStartup() => CanManageStartupTask && !IsRunningStartupAction && !IsStartupNameConflict;
    private bool CanExecuteUnregisterStartup() => CanManageStartupTask && !IsRunningStartupAction && IsStartupRegistered && !IsStartupNameConflict;

    [RelayCommand(CanExecute = nameof(CanExecuteRegisterOrUpdateStartup))]
    private async Task RegisterOrUpdateStartupAsync()
    {
        if (string.IsNullOrWhiteSpace(_localApiExePath))
        {
            return;
        }

        if (!_hasExplicitPathOverride)
        {
            if (!File.Exists(_localApiExePath))
            {
                BrowseApiExe();
                if (string.IsNullOrWhiteSpace(_localApiExePath) || !File.Exists(_localApiExePath))
                {
                    StatusMessage = "找不到指定的 Scheduler.Api.exe，已取消註冊。";
                    return;
                }
            }
            else
            {
                bool confirmed = ConfirmExePathHandler != null
                    ? ConfirmExePathHandler(_localApiExePath)
                    : System.Windows.MessageBox.Show(
                        $"即將以系統管理員權限註冊自動啟動工作，請確認執行的檔案路徑：{Environment.NewLine}{Environment.NewLine}{_localApiExePath}",
                        "確認本機 API 執行檔路徑",
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes;
                if (!confirmed)
                {
                    StatusMessage = "已取消註冊自動啟動。";
                    return;
                }

                _isExePathConfirmed = true;
                PersistConfirmedExePath(_localApiExePath);
                OnPropertyChanged(nameof(DetectedApiExePathDisplay));
            }
        }
        else if (ConfirmExePathHandler != null && !ConfirmExePathHandler(_localApiExePath))
        {
            StatusMessage = "已取消註冊自動啟動。";
            return;
        }

        IsRunningStartupAction = true;
        try
        {
            var result = await _startupTaskService.RegisterOrUpdateAsync(_localApiExePath);
            RefreshStartupStatus();
            StatusMessage = result.Message;
        }
        finally
        {
            IsRunningStartupAction = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteUnregisterStartup))]
    private async Task UnregisterStartupAsync()
    {
        if (string.IsNullOrWhiteSpace(_localApiExePath))
        {
            return;
        }

        IsRunningStartupAction = true;
        try
        {
            var result = await _startupTaskService.UnregisterAsync(_localApiExePath);
            RefreshStartupStatus();
            StatusMessage = result.Message;
        }
        finally
        {
            IsRunningStartupAction = false;
        }
    }

    internal void ApplyStatus(SystemStatusDto status)
    {
        ApiVersion = string.IsNullOrWhiteSpace(status.ApiVersion) ? "-" : status.ApiVersion;

        var localStart = status.StartedAtUtc.ToLocalTime();
        var uptime = DateTime.UtcNow - status.StartedAtUtc;
        if (uptime < TimeSpan.Zero)
        {
            uptime = TimeSpan.Zero;
        }
        string uptimeText = uptime.TotalDays >= 1
            ? $"{(int)uptime.TotalDays} 天 {uptime.Hours} 小時 {uptime.Minutes} 分鐘"
            : $"{(int)uptime.TotalHours} 小時 {uptime.Minutes} 分鐘";
        StartedAtDisplay = $"{localStart:yyyy/MM/dd HH:mm:ss}（已執行 {uptimeText}）";
        ProcessIdDisplay = status.ProcessId.ToString();
        WorkingSetDisplay = $"{status.WorkingSetMB:0.0} MB";

        DatabasePath = string.IsNullOrWhiteSpace(status.Database.Path) ? "-" : status.Database.Path;
        DatabaseSizeDisplay = $"{status.Database.SizeMB:0.0} MB";
        WalSizeDisplay = $"{status.Database.WalSizeMB:0.0} MB";
        FreeDiskDisplay = $"{status.Database.FreeDiskMB:N1} MB";

        JobsSummaryDisplay = $"總計 {status.Jobs.Total} ／ 啟用 {status.Jobs.Enabled} ／ 停用 {status.Jobs.Disabled} ／ 執行中 {status.Jobs.Running}";

        SystemJobs.Clear();
        BackupDirectory = string.Empty;
        BackupCountDisplay = "-";

        foreach (var item in status.SystemJobs)
        {
            SystemJobs.Add(new SystemJobStatusRowViewModel
            {
                Name = item.Name,
                Enabled = item.Enabled,
                Schedule = item.Schedule,
                NextFireTimeDisplay = item.NextFireTimeUtc.HasValue
                    ? item.NextFireTimeUtc.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
                    : "無",
                LastRunTimeDisplay = item.LastRunTimeUtc.HasValue
                    ? item.LastRunTimeUtc.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
                    : "無",
                LastResult = item.LastResult,
                LastMessage = item.LastMessage
            });

            if (!string.IsNullOrWhiteSpace(item.BackupDirectory))
            {
                BackupDirectory = item.BackupDirectory;
                BackupCountDisplay = $"{item.BackupCount ?? 0} 份";
            }
        }
    }

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        try
        {
            await _apiService.BackupDatabaseAsync();
            StatusMessage = "已排入立即備份";
        }
        catch (Exception ex)
        {
            StatusMessage = $"觸發備份失敗：{ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        if (!IsLocalApi || string.IsNullOrWhiteSpace(BackupDirectory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(BackupDirectory);
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = BackupDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"開啟備份資料夾失敗：{ex.Message}";
        }
    }
}
