using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Ui.Services;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using System;
using System.Text.Json;
using Microsoft.Win32;
using Scheduler.Core.Models;

namespace Scheduler.Ui.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly SchedulerApiService _apiService;
    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public ObservableCollection<JobItemViewModel> Jobs { get; } = new();

    [ObservableProperty]
    private JobItemViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isConnected = false;

    [ObservableProperty]
    private string _apiStatusText = "連線中...";

    private readonly DispatcherTimer _refreshTimer;
    private bool _isLoadingJobs;

    [ObservableProperty]
    private string _apiHostName = string.Empty;

    public MainViewModel()
    {
        _apiService = new SchedulerApiService();
        ApiHostName = _apiService.BaseUrl;
        _ = LoadJobsAsync();

        // 建立背景自動刷新機制
        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _refreshTimer.Tick += async (s, e) => await LoadJobsAsync();
        _refreshTimer.Start();
    }

    [RelayCommand]
    private async Task LoadJobsAsync()
    {
        if (_isLoadingJobs)
        {
            return;
        }

        _isLoadingJobs = true;
        try
        {
            var jobs = await _apiService.GetAllJobsAsync();

            IsConnected = true;
            ApiStatusText = "已連線";
            
            // 移除被刪除的排程
            var toRemove = Jobs.Where(old => !jobs.Any(n => n.JobName == old.JobName && n.JobGroup == old.JobGroup)).ToList();
            foreach (var old in toRemove) Jobs.Remove(old);

            // 新增或平滑更新既有排程，維持 UI 被選取狀態不閃爍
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

            NotifySelectionCommands();
        }
        catch
        {
            IsConnected = false;
            ApiStatusText = "未連線";
            // 背景刷新失敗 (API沒開) 不必嚴重報錯
        }
        finally
        {
            _isLoadingJobs = false;
        }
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
        var window = new AddJobWindow();
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync(); // Reload jobs after addition
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private void EditJob()
    {
        if (SelectedJob == null) return;
        var window = new AddJobWindow(SelectedJob);
        if (window.ShowDialog() == true)
        {
            _ = LoadJobsAsync(); // Reload jobs after addition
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
        
        await _apiService.InterruptJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
        await LoadJobsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUseActiveJob))]
    private async Task DisableJobAsync()
    {
        if (SelectedJob == null) return;
        await _apiService.PauseJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
        await LoadJobsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanEnableSelectedJob))]
    private async Task EnableJobAsync()
    {
        if (SelectedJob == null) return;
        await _apiService.ResumeJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
        await LoadJobsAsync();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private async Task DeleteJobAsync()
    {
        if (SelectedJob == null) return;
        var r = System.Windows.MessageBox.Show($"您確定要徹底刪除排程「{SelectedJob.JobName}」嗎？這個動作無法復原。", "確認刪除", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (r != System.Windows.MessageBoxResult.Yes) return;
        
        await _apiService.DeleteJobAsync(SelectedJob.JobGroup, SelectedJob.JobName);
        await LoadJobsAsync();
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
        var window = new LogViewerWindow(SelectedJob.JobGroup, SelectedJob.JobName);
        window.ShowDialog();
    }

    [RelayCommand]
    private void ViewSystemLogs()
    {
        var window = new SystemLogViewerWindow();
        window.ShowDialog();
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var chars = value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }
}
