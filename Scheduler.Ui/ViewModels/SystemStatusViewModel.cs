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
    private readonly SchedulerApiService _apiService;

    public bool IsLocalApi => _apiService.IsLocalApi;
    public string UiVersion { get; }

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

    public SystemStatusViewModel(SchedulerApiService? apiService = null)
    {
        _apiService = apiService ?? App.GetSharedApiService();
        UiVersion = typeof(SystemStatusViewModel).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(SystemStatusViewModel).Assembly.GetName().Version?.ToString()
            ?? string.Empty;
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
        try
        {
            var status = await _apiService.GetSystemStatusAsync();
            ApplyStatus(status);
            StatusMessage = $"已更新（{DateTime.Now:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            StatusMessage = $"讀取系統狀態失敗：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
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
            StatusMessage = "已排入立即備份，稍後請重新整理查看結果。";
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
            Process.Start(new ProcessStartInfo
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
