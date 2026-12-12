using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public partial class LocalWindowsTaskItemViewModel : ObservableObject
{
    public LocalWindowsTaskSummary Summary { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string Path => Summary.Path;
    public string Name => Summary.Name;
    public string State => Summary.State;
    public DateTime? LastRunTime => Summary.LastRunTime;
    public DateTime? NextRunTime => Summary.NextRunTime;

    public LocalWindowsTaskItemViewModel(LocalWindowsTaskSummary summary)
    {
        Summary = summary;
    }
}

public partial class WindowsXmlFileItemViewModel : ObservableObject
{
    public string FilePath { get; }
    public string InferredTaskPath { get; }
    public string FileName => Path.GetFileName(FilePath);

    public WindowsXmlFileItemViewModel(string filePath)
    {
        FilePath = filePath;
        var baseName = Path.GetFileNameWithoutExtension(filePath);
        InferredTaskPath = string.IsNullOrWhiteSpace(baseName) ? "\\未命名工作" : $"\\{baseName}";
    }
}

public partial class WindowsImportPreviewItemViewModel : ObservableObject
{
    public string SourcePath { get; }
    public string Status { get; }

    [ObservableProperty]
    private bool _isSelected;

    public bool CanSelect => !string.Equals(Status, "Unsupported", StringComparison.OrdinalIgnoreCase) && Request != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupDisplay))]
    [NotifyPropertyChangedFor(nameof(NameDisplay))]
    [NotifyPropertyChangedFor(nameof(TriggerSummary))]
    private ScheduleRequest? _request;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModifiedText))]
    private bool _isModified;

    public string ModifiedText => IsModified ? "已修改" : string.Empty;

    public string StatusDisplay => Status switch
    {
        "Full" => "完整",
        "Partial" => "部分",
        _ => "無法"
    };

    public string GroupDisplay => Request?.JobGroup ?? string.Empty;
    public string NameDisplay => Request?.JobName ?? string.Empty;

    public string TriggerSummary
    {
        get
        {
            if (Request == null)
            {
                return string.Empty;
            }

            if (Request.Triggers.Count > 1)
            {
                return "已定義多個觸發程序";
            }

            if (Request.Triggers.Count == 1)
            {
                return TriggerDescriptionHelper.GetDescription(Request.Triggers[0]);
            }

            return "無排程 (僅手動)";
        }
    }

    public List<string> Notes { get; }
    public List<string> ValidationErrors { get; }

    [ObservableProperty]
    private string _notesSummary = string.Empty;

    public WindowsImportPreviewItemViewModel(WindowsTaskConversion conversion)
    {
        SourcePath = conversion.SourcePath;
        Status = conversion.Status;
        _request = conversion.Request;
        Notes = new List<string>(conversion.Notes);
        ValidationErrors = new List<string>(conversion.ValidationErrors);
        _isSelected = CanSelect && ValidationErrors.Count == 0;
        RefreshNotesSummary();
    }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && !CanSelect)
        {
            _isSelected = false;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    public void ApplyEdit(ScheduleRequest editedRequest, IEnumerable<string>? validationErrors)
    {
        Request = editedRequest;
        IsModified = true;
        ValidationErrors.Clear();
        if (validationErrors != null)
        {
            ValidationErrors.AddRange(validationErrors);
        }
        RefreshNotesSummary();
        if (CanSelect && ValidationErrors.Count == 0)
        {
            IsSelected = true;
        }
    }

    public void SetValidationErrors(IEnumerable<string> errors)
    {
        ValidationErrors.Clear();
        ValidationErrors.AddRange(errors);
        RefreshNotesSummary();
    }

    public void RefreshNotesSummary()
    {
        var all = new List<string>();
        all.AddRange(Notes);
        foreach (var err in ValidationErrors)
        {
            all.Add($"驗證錯誤：{err}");
        }
        NotesSummary = string.Join("；", all);
    }
}

public partial class WindowsImportViewModel : ObservableObject
{
    private readonly SchedulerApiService _apiService;
    internal SchedulerApiService ApiService => _apiService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalSourceTabSelected))]
    private int _selectedSourceTabIndex;

    public bool IsLocalSourceTabSelected => SelectedSourceTabIndex == 0;

    [ObservableProperty]
    private bool _disableOriginalWindowsTasks;

    internal Action<string, string>? ShowMessageHandler { get; set; }

    [ObservableProperty]
    private bool _includeMicrosoft;

    [ObservableProperty]
    private string _localTasksInfo = string.Empty;

    [ObservableProperty]
    private WindowsImportPreviewItemViewModel? _selectedPreviewItem;

    public ObservableCollection<LocalWindowsTaskItemViewModel> LocalTasks { get; } = new();
    public ObservableCollection<WindowsXmlFileItemViewModel> XmlFiles { get; } = new();
    public ObservableCollection<WindowsImportPreviewItemViewModel> PreviewItems { get; } = new();

    public IReadOnlyList<string> ConflictModeOptions { get; } = new[]
    {
        "覆蓋",
        "略過已存在",
        "只新增"
    };

    [ObservableProperty]
    private string _selectedConflictMode = "略過已存在";

    public IReadOnlyList<string> PostImportStateOptions { get; } = new[]
    {
        "停用",
        "啟用"
    };

    [ObservableProperty]
    private string _selectedPostImportState = "停用";

    public string SelectedConflictModeApiValue => SelectedConflictMode switch
    {
        "覆蓋" => "overwrite",
        "只新增" => "createOnly",
        _ => "skipExisting"
    };

    public bool IsDisabledAfterImport => !string.Equals(SelectedPostImportState, "啟用", StringComparison.Ordinal);

    public WindowsImportViewModel() : this(null)
    {
    }

    public WindowsImportViewModel(SchedulerApiService? apiService = null)
    {
        _apiService = apiService ?? new SchedulerApiService();
        XmlFiles.CollectionChanged += (_, _) =>
        {
            if (!IsLocalSourceTabSelected) InvalidatePreview();
        };
        LocalTasks.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (LocalWindowsTaskItemViewModel item in args.NewItems)
                    item.PropertyChanged += LocalSelectionChanged;
            if (IsLocalSourceTabSelected) InvalidatePreview();
        };
    }

    private int _sourceVersion;

    private void LocalSelectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (IsLocalSourceTabSelected && e.PropertyName == nameof(LocalWindowsTaskItemViewModel.IsSelected))
            InvalidatePreview();
    }

    partial void OnSelectedSourceTabIndexChanged(int value) => InvalidatePreview();

    private void InvalidatePreview()
    {
        _sourceVersion++;
        if (PreviewItems.Count == 0) return;
        PreviewItems.Clear();
        UpdatePreviewState();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteImportCommand))]
    private bool _hasValidPreview;

    private void UpdatePreviewState()
    {
        HasValidPreview = PreviewItems.Any(i => i.IsSelected && i.CanSelect && i.ValidationErrors.Count == 0);
    }

    [RelayCommand]
    public async Task LoadLocalTasksAsync()
    {
        try
        {
            var resp = await _apiService.GetLocalWindowsTasksAsync(IncludeMicrosoft);
            LocalTasks.Clear();
            foreach (var task in resp.Tasks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
            {
                LocalTasks.Add(new LocalWindowsTaskItemViewModel(task));
            }

            LocalTasksInfo = resp.SkippedFolders.Count > 0
                ? $"已讀取 {LocalTasks.Count} 筆，略過無權限資料夾 {resp.SkippedFolders.Count} 個"
                : $"已讀取 {LocalTasks.Count} 筆";
        }
        catch (Exception ex)
        {
            LocalTasksInfo = $"讀取失敗：{ex.Message}";
        }
    }

    [RelayCommand]
    private void SelectAllLocalTasks()
    {
        foreach (var item in LocalTasks)
        {
            item.IsSelected = true;
        }
    }

    [RelayCommand]
    private void ClearLocalTaskSelection()
    {
        foreach (var item in LocalTasks)
        {
            item.IsSelected = false;
        }
    }

    [RelayCommand]
    private void BrowseXmlFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "選取 Windows 工作排程器 XML 檔案",
            Filter = "Windows 工作 XML (*.xml)|*.xml|所有檔案 (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        XmlFiles.Clear();
        foreach (var file in dialog.FileNames)
        {
            XmlFiles.Add(new WindowsXmlFileItemViewModel(file));
        }
    }

    [RelayCommand]
    private async Task ConvertPreviewAsync()
    {
        InvalidatePreview();
        var version = _sourceVersion;
        try
        {
            List<WindowsTaskConversion> converted;
            if (SelectedSourceTabIndex == 0)
            {
                var paths = LocalTasks.Where(t => t.IsSelected).Select(t => t.Path).ToList();
                if (paths.Count == 0)
                {
                    MessageBox.Show("請先勾選至少一個本機工作。");
                    return;
                }

                converted = await _apiService.ConvertLocalWindowsTasksAsync(paths);
            }
            else
            {
                if (XmlFiles.Count == 0)
                {
                    MessageBox.Show("請先選取至少一個 XML 檔案。");
                    return;
                }

                var items = new List<WindowsTaskConvertItem>(XmlFiles.Count);
                foreach (var fileItem in XmlFiles)
                {
                    var xmlContent = ReadXmlTextWithEncodingDetection(fileItem.FilePath);
                    items.Add(new WindowsTaskConvertItem
                    {
                        Path = fileItem.InferredTaskPath,
                        Xml = xmlContent
                    });
                }

                converted = await _apiService.ConvertWindowsTasksAsync(items);
            }

            if (version != _sourceVersion) return;
            foreach (var conv in converted)
            {
                var item = new WindowsImportPreviewItemViewModel(conv);
                item.PropertyChanged += (_, _) => UpdatePreviewState();
                PreviewItems.Add(item);
            }
            UpdatePreviewState();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"轉換預覽失敗: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task EditPreviewItemAsync(WindowsImportPreviewItemViewModel? item)
    {
        var target = item ?? SelectedPreviewItem;
        if (target?.Request == null)
        {
            return;
        }

        var previewVm = AddJobViewModel.CreateForImportPreview(CloneRequest(target.Request), _apiService);
        var window = new AddJobWindow(previewVm);
        if (window.ShowDialog() != true || previewVm.ResultRequest == null)
        {
            return;
        }

        var errors = new List<string>();
        try
        {
            var package = new JobExportPackage
            {
                Jobs = { ToExportItem(previewVm.ResultRequest, IsDisabledAfterImport) }
            };
            var dryRes = await _apiService.ImportJobsAsync(package, SelectedConflictModeApiValue, dryRun: true);
            if (dryRes.FailedCount > 0)
            {
                errors.AddRange(dryRes.Errors);
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }

        target.ApplyEdit(previewVm.ResultRequest, errors);
    }

    public JobExportItem? SingleImportedJob { get; private set; }

    [RelayCommand(CanExecute = nameof(HasValidPreview))]
    private async Task ExecuteImportAsync(Window? window)
    {
        var version = _sourceVersion;
        var selectedItems = PreviewItems
            .Where(i => i.IsSelected && i.CanSelect && i.Request != null)
            .ToList();

        if (selectedItems.Count == 0)
        {
            MessageBox.Show("請先勾選至少一筆可匯入的排程。");
            return;
        }

        try
        {
            var package = new JobExportPackage
            {
                Jobs = selectedItems.Select(i => ToExportItem(i.Request!, IsDisabledAfterImport)).ToList()
            };

            var dryResult = await _apiService.ImportJobsAsync(package, SelectedConflictModeApiValue, dryRun: true);
            if (version != _sourceVersion) return;
            ApplyDryRunErrors(selectedItems, dryResult);

            if (dryResult.FailedCount > 0)
            {
                MessageBox.Show(
                    $"預檢有 {dryResult.FailedCount} 筆失敗，請修正後再匯入：{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, dryResult.Errors.Take(10))}",
                    "匯入預檢失敗");
                return;
            }

            var finalResult = await _apiService.ImportJobsAsync(package, SelectedConflictModeApiValue, dryRun: false);
            SingleImportedJob = finalResult.ImportedJobs.Count == 1
                ? package.Jobs.FirstOrDefault(job => string.Equals(
                    $"{job.JobGroup}/{job.JobName}", finalResult.ImportedJobs[0], StringComparison.Ordinal))
                : null;
            DisableWindowsTasksResponse? disableResult = null;
            if (IsLocalSourceTabSelected && DisableOriginalWindowsTasks && finalResult.ImportedJobs.Count > 0)
            {
                var pathsToDisable = selectedItems.Zip(finalResult.Details)
                    .Where(pair => pair.Second.Action is "新增" or "覆蓋"
                        && string.Equals(pair.Second.JobKey,
                            $"{pair.First.GroupDisplay}/{pair.First.NameDisplay}", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(pair.First.SourcePath))
                    .Select(pair => pair.First.SourcePath.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (pathsToDisable.Count > 0)
                {
                    try
                    {
                        disableResult = await _apiService.DisableLocalWindowsTasksAsync(pathsToDisable);
                    }
                    catch (Exception disableEx)
                    {
                        disableResult = new DisableWindowsTasksResponse
                        {
                            FailedCount = pathsToDisable.Count,
                            Results = pathsToDisable.Select(p => new DisableWindowsTaskItemResult
                            {
                                Path = p,
                                Success = false,
                                Error = disableEx.Message
                            }).ToList()
                        };
                    }
                }
            }

            var msg = BuildImportResultMessage(finalResult, disableResult);
            var notify = ShowMessageHandler ?? ((m, t) => MessageBox.Show(m, t));
            notify(msg, "匯入完成");
            if (window != null)
            {
                window.DialogResult = true;
                window.Close();
            }
        }
        catch (Exception ex)
        {
            var notify = ShowMessageHandler ?? ((m, t) => MessageBox.Show(m, t));
            notify($"匯入失敗: {ex.Message}", "匯入失敗");
        }
    }

    internal static string BuildImportResultMessage(JobImportResult finalResult, DisableWindowsTasksResponse? disableResult)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"匯入結果：成功 {finalResult.ImportedCount} 筆，略過 {finalResult.SkippedCount} 筆，失敗 {finalResult.FailedCount} 筆。");
        if (finalResult.Errors.Count > 0)
        {
            sb.AppendLine();
            sb.Append(string.Join(Environment.NewLine, finalResult.Errors.Take(10)));
        }

        if (disableResult != null)
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append($"停用結果：成功 {disableResult.SucceededCount} 筆，失敗 {disableResult.FailedCount} 筆。");
            var failureList = disableResult.Results
                .Where(r => !r.Success)
                .Take(10)
                .Select(r => $"{r.Path}: {r.Error}")
                .ToList();
            if (failureList.Count > 0)
            {
                sb.AppendLine();
                sb.Append(string.Join(Environment.NewLine, failureList));
            }
        }

        return sb.ToString();
    }

    private static void ApplyDryRunErrors(List<WindowsImportPreviewItemViewModel> selectedItems, JobImportResult dryResult)
    {
        foreach (var item in selectedItems)
        {
            var key = $"{item.Request!.JobGroup}/{item.Request.JobName}";
            var itemErrors = dryResult.Details
                .Where(d => string.Equals(d.JobKey, key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(d.Action, "驗證失敗", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(d.Message))
                .Select(d => d.Message!)
                .ToList();
            item.SetValidationErrors(itemErrors);
        }
    }

    public static string ReadXmlTextWithEncodingDetection(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        // 無 BOM 的 UTF-16 XML 仍可由開頭的 '<' 或空白辨認位元組順序。
        int first = fs.ReadByte(), second = fs.ReadByte();
        fs.Position = 0;
        var encoding = first == 0 ? Encoding.BigEndianUnicode
            : second == 0 ? Encoding.Unicode : Encoding.UTF8;
        using var reader = new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static ScheduleRequest CloneRequest(ScheduleRequest source)
    {
        return new ScheduleRequest
        {
            JobName = source.JobName,
            JobGroup = source.JobGroup,
            Description = source.Description,
            FileName = source.FileName,
            Arguments = source.Arguments,
            WorkingDirectory = source.WorkingDirectory,
            MaxRunTimeSeconds = source.MaxRunTimeSeconds,
            MisfireActionFireAndProceed = source.MisfireActionFireAndProceed,
            MisfireGraceMinutes = source.MisfireGraceMinutes,
            RetryCount = source.RetryCount,
            RetryDelaySeconds = source.RetryDelaySeconds,
            ConcurrencyRule = source.ConcurrencyRule,
            IsHidden = source.IsHidden,
            MaxOutputKB = source.MaxOutputKB,
            OutputEncoding = source.OutputEncoding,
            SuccessExitCodes = source.SuccessExitCodes,
            Author = source.Author,
            Triggers = source.Triggers.Select(t => new TriggerDto
            {
                TriggerName = t.TriggerName,
                TriggerGroup = t.TriggerGroup,
                Description = t.Description,
                CronExpression = t.CronExpression,
                StartAt = t.StartAt,
                EndAt = t.EndAt,
                RepeatInterval = t.RepeatInterval,
                RepeatIntervalUnit = t.RepeatIntervalUnit,
                RepeatIntervalMinutes = t.RepeatIntervalMinutes,
                RepeatDuration = t.RepeatDuration,
                RepeatDurationUnit = t.RepeatDurationUnit,
                WeeklyInterval = t.WeeklyInterval,
                DailyInterval = t.DailyInterval,
                StartupDelaySeconds = t.StartupDelaySeconds,
                UiTabType = t.UiTabType,
                State = t.State
            }).ToList()
        };
    }

    public static JobExportItem ToExportItem(ScheduleRequest req, bool isDisabled)
    {
        return new JobExportItem
        {
            JobName = req.JobName,
            JobGroup = req.JobGroup,
            Description = req.Description,
            FileName = req.FileName,
            Arguments = req.Arguments,
            WorkingDirectory = req.WorkingDirectory,
            MaxRunTimeSeconds = req.MaxRunTimeSeconds,
            MisfireActionFireAndProceed = req.MisfireActionFireAndProceed,
            MisfireGraceMinutes = req.MisfireGraceMinutes,
            RetryCount = req.RetryCount,
            RetryDelaySeconds = req.RetryDelaySeconds,
            ConcurrencyRule = req.ConcurrencyRule,
            IsHidden = req.IsHidden,
            MaxOutputKB = req.MaxOutputKB,
            OutputEncoding = req.OutputEncoding,
            SuccessExitCodes = req.SuccessExitCodes,
            Author = req.Author,
            Triggers = req.Triggers,
            IsDisabled = isDisabled
        };
    }
}
