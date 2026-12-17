using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui.Services;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Scheduler.Ui.ViewModels;

using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

public class JobLogEntryViewModel
{
    public JobLogEntry Original { get; }
    public JobLogEntryViewModel(JobLogEntry entry) => Original = entry;

    public string CorrelationId => Original.CorrelationId;

    public string LevelText => JobLogDisplayMapper.ToLevelText(Original.EventId);

    public SymbolRegular LevelSymbol => Original.EventId switch
    {
        SchedulerEventIds.ActionCompleted => SymbolRegular.CheckmarkCircle24,
        SchedulerEventIds.ActionFailed => SymbolRegular.ErrorCircle24,
        _ when LevelText == "警告" => SymbolRegular.Warning24,
        _ => SymbolRegular.Info24
    };

    public string EventTime => Original.FireTimeUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    public string Duration => Original.RunTimeMs >= 1000 ? $"{Original.RunTimeMs / 1000.0:0.##} 秒" : $"{Original.RunTimeMs} 毫秒";
    public string EventId => Original.EventId.ToString();
    public string EventTitle => SchedulerEventDescriptions.GetTitle(Original.EventId);

    public string Category
    {
        get => JobLogDisplayMapper.ToCategory(Original.EventId);
    }

    public string OpCode
    {
        get => JobLogDisplayMapper.ToOpCode(Original.EventId);
    }

    public string Description 
    {
        get
        {
            return JobLogDisplayMapper.ToDescription(Original.EventId, Original.JobName, EventTime, Duration, Original.ExitCode, Original.ErrorMessage);
        }
    }

    public Visibility ErrorMessageVisibility => string.IsNullOrWhiteSpace(Original.ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;
}

public partial class AddJobViewModel : ObservableObject
{
    private readonly SchedulerApiService _apiService;
    private readonly UiSettingsStore _settingsStore;
    private string _initialFormSnapshot = string.Empty;
    private string _originalJobGroup = string.Empty;
    private string _originalJobName = string.Empty;
    private bool _suppressTemplatePrompt;
    private long? _pendingTargetLogId;
    private bool _selectLatestExecutionResult;
    private int _loadLogsVersion;
    private Task? _activeLoadLogsTask;

    public event Action? RequestScrollHistoryOutputToTop;

    public static bool IsExecutionOutputResultEvent(int eventId) => eventId is
        SchedulerEventIds.ActionCompleted
        or SchedulerEventIds.ActionFailed
        or SchedulerEventIds.ActionStopped;

    public IReadOnlyList<string> LogTimeRangeOptions => LogTimeRangeHelper.SingleJobOptions;

    [ObservableProperty]
    private string _selectedLogTimeRange = LogTimeRangeHelper.Last7Days;

    partial void OnSelectedLogTimeRangeChanged(string value)
    {
        if (IsEditMode)
        {
            _ = LoadLogsAsync();
        }
    }

    public void FocusHistoryLogById(long logId)
    {
        _selectLatestExecutionResult = false;
        _pendingTargetLogId = logId;
        SelectedTabIndex = 4;
        var matched = Logs.FirstOrDefault(l => l.Original.Id == logId);
        if (matched != null)
        {
            _pendingTargetLogId = null;
            SelectedLog = matched;
            RequestScrollHistoryOutputToTop?.Invoke();
            return;
        }

        if (_activeLoadLogsTask == null || _activeLoadLogsTask.IsCompleted)
        {
            _ = LoadLogsAsync();
        }
    }

    public void FocusLatestExecutionResult()
    {
        _pendingTargetLogId = null;
        _selectLatestExecutionResult = true;
        SelectedTabIndex = 4;
        var matched = Logs.FirstOrDefault(l => IsExecutionOutputResultEvent(l.Original.EventId));
        if (matched != null)
        {
            _selectLatestExecutionResult = false;
            SelectedLog = matched;
            RequestScrollHistoryOutputToTop?.Invoke();
            return;
        }

        if (_activeLoadLogsTask == null || _activeLoadLogsTask.IsCompleted)
        {
            _ = LoadLogsAsync();
        }
    }

    internal Func<string, bool>? ConfirmOverwriteHandler { get; set; }

    public ObservableCollection<string> ActionTemplateOptions { get; } =
        new(ActionTemplateBuilder.DisplayOptions);

    [ObservableProperty]
    private string _selectedActionTemplate = ActionTemplateBuilder.CustomDisplay;

    partial void OnSelectedActionTemplateChanged(string value)
    {
        if (_suppressTemplatePrompt)
        {
            return;
        }

        var kind = ActionTemplateBuilder.ParseDisplay(value);
        if (kind == ActionTemplateKind.Custom)
        {
            return;
        }

        HandleActionTemplateSelected(kind);
    }

    /// <summary>
    /// 核心 A：排程編輯視窗不再隱藏「設定」分頁區塊，永遠為顯示狀態（與觸發程序視窗進階開關分離）。
    /// </summary>
    [ObservableProperty]
    private bool _showAdvancedSettings = true;

    public bool CanBrowseLocalFiles => _apiService.IsLocalApi;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHistoryTabSelected))]
    [NotifyPropertyChangedFor(nameof(ShowSaveCancelButtons))]
    [NotifyPropertyChangedFor(nameof(ShowHistoryCloseOnlyButton))]
    private int _selectedTabIndex;

    [RelayCommand]
    private void NavigateToGeneralTab() => SelectedTabIndex = 0;

    public bool IsHistoryTabSelected => ShowHistoryTab && SelectedTabIndex == 4;
    public bool ShowSaveCancelButtons => !IsHistoryTabSelected || HasUnsavedChanges;
    public bool ShowHistoryCloseOnlyButton => IsHistoryTabSelected && !HasUnsavedChanges;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCreationMode), nameof(PrimaryActionText))]
    [NotifyPropertyChangedFor(nameof(CanEditIdentity))]
    [NotifyPropertyChangedFor(nameof(WindowTitle), nameof(EndpointWindowTitle))]
    [NotifyPropertyChangedFor(nameof(ShowHistoryTab), nameof(IsHistoryTabSelected), nameof(ShowSaveCancelButtons), nameof(ShowHistoryCloseOnlyButton))]
    private bool _isEditMode;
    private string _historyGroup = string.Empty;
    private string _historyName = string.Empty;
    public bool IsCreationMode => !IsEditMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditIdentity))]
    [NotifyPropertyChangedFor(nameof(ShowHistoryTab))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionText))]
    [NotifyPropertyChangedFor(nameof(WindowTitle), nameof(EndpointWindowTitle))]
    private bool _isImportPreviewMode;

    public bool CanEditIdentity => true;
    public bool ShowHistoryTab => IsEditMode && !IsImportPreviewMode;
    public string PrimaryActionText => IsImportPreviewMode ? "確定" : IsEditMode ? "儲存變更" : "建立排程";
    public ScheduleRequest? ResultRequest { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle), nameof(EndpointWindowTitle))]
    private string _jobName = string.Empty;

    internal void RefreshTitle() => OnPropertyChanged(nameof(EndpointWindowTitle));

    public string EndpointWindowTitle => _apiService.FormatWindowTitle(WindowTitle);

    public string WindowTitle => IsImportPreviewMode
        ? $"匯入前檢視：{JobName}"
        : (IsCreationMode ? "建立新排程" : $"{_originalJobGroup}.{_originalJobName} 內容");

    [ObservableProperty]
    private string _jobGroup = "預設群組";

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _arguments = string.Empty;

    [ObservableProperty]
    private string _workingDirectory = string.Empty;

    [ObservableProperty]
    private bool _hasMaxRunTime;

    [ObservableProperty]
    private int _maxRunTimeValue = 1;

    [ObservableProperty]
    private int _maxRunTimeUnitIndex = 2; // 0=秒, 1=分鐘, 2=小時, 3=天

    [ObservableProperty]
    private bool _misfireActionFireAndProceed = true;

    [ObservableProperty]
    private int _misfireGraceMinutes = 10;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditRetryDelay))]
    private int _retryCount = 0;

    public bool CanEditRetryDelay => RetryCount > 0;

    [ObservableProperty]
    private int _retryDelaySeconds = 60;

    public ObservableCollection<string> ConcurrencyOptions { get; } = new()
    {
        "不要啟動新執行個體",
        "以平行方式執行新執行個體",
        "停止現有的執行個體"
    };

    [ObservableProperty]
    private string _selectedConcurrency = "不要啟動新執行個體";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHiddenOutputHint))]
    private bool _isHidden = false;

    /// <summary>
    /// #08：僅在勾選「隱藏目標程式視窗」時才擷取標準輸出與錯誤，未勾選時顯示行內引導提示。
    /// </summary>
    public bool ShowHiddenOutputHint => !IsHidden;

    [ObservableProperty]
    private int _maxOutputKB = 16;

    public ObservableCollection<string> OutputEncodingOptions { get; } = new()
    {
        "OEM",
        "UTF8",
        "Big5"
    };

    [ObservableProperty]
    private string _outputEncoding = "OEM";

    [ObservableProperty]
    private string _successExitCodes = "0";

    [ObservableProperty]
    private string _author = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditTriggerCommand), nameof(DeleteTriggerCommand))]
    private TriggerDto? _selectedTrigger;

    [ObservableProperty]
    private JobLogEntryViewModel? _selectedLog;

    [ObservableProperty]
    private string _selectedStdOut = string.Empty;

    [ObservableProperty]
    private string _selectedStdErr = string.Empty;

    [ObservableProperty]
    private bool _hasSelectedOutput;

    [ObservableProperty]
    private string _selectedLogOutputError = string.Empty;

    [ObservableProperty]
    private string _logsStatusText = string.Empty;

    [ObservableProperty]
    private bool _hasLogsError;

    [ObservableProperty]
    private string _logsErrorText = string.Empty;

    [ObservableProperty]
    private bool _isLogsEmpty;

    private DateTime? _lastLogsSuccessTime;

    public ObservableCollection<TriggerDto> Triggers { get; } = new();
    public ObservableCollection<JobLogEntryViewModel> Logs { get; } = new();

    public SchedulerApiService ApiService => _apiService;

    public AddJobViewModel(JobItemViewModel? existingJob = null, SchedulerApiService? apiService = null)
        : this(existingJob, apiService, null)
    {
    }

    internal AddJobViewModel(JobItemViewModel? existingJob, SchedulerApiService? apiService, UiSettingsStore? settingsStore)
    {
        _apiService = apiService ?? new SchedulerApiService();
        _settingsStore = settingsStore ?? UiSettingsStore.Default;

        if (existingJob != null)
        {
            IsEditMode = true;
            _historyGroup = _originalJobGroup = existingJob.JobGroup;
            _historyName = _originalJobName = existingJob.JobName;
            CopyFromJobItem(existingJob, generateNewTriggerNames: false);
            _ = LoadLogsAsync();
        }
        else
        {
            Author = System.Environment.UserDomainName + "\\" + System.Environment.UserName;
        }

        MarkCleanSnapshot();
        HookDirtyStateNotifications();
    }

    private static readonly HashSet<string> FormDirtyPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(JobName),
        nameof(JobGroup),
        nameof(Description),
        nameof(FileName),
        nameof(Arguments),
        nameof(WorkingDirectory),
        nameof(HasMaxRunTime),
        nameof(MaxRunTimeValue),
        nameof(MaxRunTimeUnitIndex),
        nameof(MisfireActionFireAndProceed),
        nameof(MisfireGraceMinutes),
        nameof(RetryCount),
        nameof(RetryDelaySeconds),
        nameof(SelectedConcurrency),
        nameof(IsHidden),
        nameof(MaxOutputKB),
        nameof(OutputEncoding),
        nameof(SuccessExitCodes),
        nameof(Author)
    };

    private void HookDirtyStateNotifications()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null && FormDirtyPropertyNames.Contains(e.PropertyName))
            {
                NotifyDirtyStateChanged();
            }
        };
        Triggers.CollectionChanged += (_, _) => NotifyDirtyStateChanged();
    }

    private void NotifyDirtyStateChanged()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(ShowSaveCancelButtons));
        OnPropertyChanged(nameof(ShowHistoryCloseOnlyButton));
    }

    private void SetShowAdvancedSettingsSilent(bool value)
    {
        ShowAdvancedSettings = value;
    }

    public bool HasNonDefaultAdvancedSettings()
    {
        if (!MisfireActionFireAndProceed || MisfireGraceMinutes != 10)
        {
            return true;
        }

        if (HasMaxRunTime)
        {
            return true;
        }

        if (!string.Equals(SelectedConcurrency, "不要啟動新執行個體", StringComparison.Ordinal))
        {
            return true;
        }

        if (MaxOutputKB != 16)
        {
            return true;
        }

        if (!string.Equals(OutputEncoding, "OEM", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalizedSuccessCodes = string.IsNullOrWhiteSpace(SuccessExitCodes) ? "0" : SuccessExitCodes.Trim();
        if (!string.Equals(normalizedSuccessCodes, "0", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    public void MarkCleanSnapshot()
    {
        _initialFormSnapshot = JsonSerializer.Serialize(BuildScheduleRequest());
        NotifyDirtyStateChanged();
    }

    public bool HasUnsavedChanges =>
        !string.Equals(_initialFormSnapshot, JsonSerializer.Serialize(BuildScheduleRequest()), StringComparison.Ordinal);

    private ScheduleRequest BuildScheduleRequest()
    {
        return new ScheduleRequest
        {
            JobName = JobName,
            JobGroup = JobGroup,
            Description = Description,
            FileName = FileName,
            Arguments = Arguments,
            WorkingDirectory = WorkingDirectory,
            MaxRunTimeSeconds = ComputeMaxRunTimeSeconds(),
            MisfireActionFireAndProceed = MisfireActionFireAndProceed,
            MisfireGraceMinutes = MisfireGraceMinutes,
            RetryCount = RetryCount,
            RetryDelaySeconds = RetryDelaySeconds,
            IsHidden = IsHidden,
            MaxOutputKB = MaxOutputKB,
            OutputEncoding = OutputEncoding,
            SuccessExitCodes = string.IsNullOrWhiteSpace(SuccessExitCodes) ? "0" : SuccessExitCodes.Trim(),
            Author = Author,
            ConcurrencyRule = SelectedConcurrency switch
            {
                "不要啟動新執行個體" => "DoNotStart",
                "停止現有的執行個體" => "StopExisting",
                _ => "Parallel"
            },
            Triggers = Triggers.ToList()
        };
    }

    public static AddJobViewModel CreateForDuplicate(
        JobItemViewModel source,
        string suggestedName,
        SchedulerApiService? apiService = null)
    {
        var vm = new AddJobViewModel(existingJob: null, apiService: apiService)
        {
            IsEditMode = false
        };
        vm.CopyFromJobItem(source, generateNewTriggerNames: true);
        vm.JobName = suggestedName;
        vm.MarkCleanSnapshot();
        return vm;
    }

    public static AddJobViewModel CreateForImportPreview(
        ScheduleRequest source,
        SchedulerApiService? apiService = null)
        => CreateForImportPreview(source, apiService, null);

    internal static AddJobViewModel CreateForImportPreview(
        ScheduleRequest source,
        SchedulerApiService? apiService,
        UiSettingsStore? settingsStore)
    {
        var vm = new AddJobViewModel(existingJob: null, apiService: apiService, settingsStore: settingsStore)
        {
            IsEditMode = false,
            IsImportPreviewMode = true
        };

        var tempItem = new JobItemViewModel();
        tempItem.UpdateFromInfo(new JobInfo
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
            Triggers = source.Triggers.ToList()
        });

        vm.CopyFromJobItem(tempItem, generateNewTriggerNames: false);
        vm.MarkCleanSnapshot();
        return vm;
    }

    private void CopyFromJobItem(JobItemViewModel source, bool generateNewTriggerNames)
    {
        JobName = source.JobName;
        JobGroup = source.JobGroup;
        Description = source.Description ?? string.Empty;
        FileName = source.FileName ?? string.Empty;
        Arguments = source.Arguments ?? string.Empty;
        WorkingDirectory = source.WorkingDirectory ?? string.Empty;
        if (source.MaxRunTimeSeconds.HasValue)
        {
            HasMaxRunTime = true;
            int secs = source.MaxRunTimeSeconds.Value;
            if (secs >= 86400 && secs % 86400 == 0) { MaxRunTimeValue = secs / 86400; MaxRunTimeUnitIndex = 3; }
            else if (secs >= 3600 && secs % 3600 == 0) { MaxRunTimeValue = secs / 3600; MaxRunTimeUnitIndex = 2; }
            else if (secs >= 60 && secs % 60 == 0) { MaxRunTimeValue = secs / 60; MaxRunTimeUnitIndex = 1; }
            else { MaxRunTimeValue = System.Math.Max(1, secs); MaxRunTimeUnitIndex = 0; }
        }
        MisfireActionFireAndProceed = source.MisfireActionFireAndProceed;
        MisfireGraceMinutes = source.MisfireGraceMinutes;
        RetryCount = source.RetryCount;
        RetryDelaySeconds = source.RetryDelaySeconds;
        IsHidden = source.IsHidden;
        MaxOutputKB = source.MaxOutputKB ?? 16;
        OutputEncoding = string.IsNullOrWhiteSpace(source.OutputEncoding) ? "OEM" : source.OutputEncoding;
        SuccessExitCodes = string.IsNullOrWhiteSpace(source.SuccessExitCodes) ? "0" : source.SuccessExitCodes;
        Author = source.Author;

        SelectedConcurrency = source.ConcurrencyRule switch
        {
            "DoNotStart" => "不要啟動新執行個體",
            "StopExisting" => "停止現有的執行個體",
            _ => "以平行方式執行新執行個體"
        };

        foreach (var t in source.Triggers)
        {
            Triggers.Add(new TriggerDto
            {
                TriggerName = generateNewTriggerNames ? System.Guid.NewGuid().ToString() : t.TriggerName,
                TriggerGroup = t.TriggerGroup,
                Description = t.Description,
                CronExpression = t.CronExpression,
                StartAt = t.StartAt,
                EndAt = t.EndAt,
                RepeatIntervalMinutes = t.RepeatIntervalMinutes,
                RepeatInterval = t.RepeatInterval,
                RepeatIntervalUnit = t.RepeatIntervalUnit,
                RepeatDuration = t.RepeatDuration,
                RepeatDurationUnit = t.RepeatDurationUnit,
                WeeklyInterval = t.WeeklyInterval,
                DailyInterval = t.DailyInterval,
                StartupDelaySeconds = t.StartupDelaySeconds,
                UiTabType = t.UiTabType,
                State = generateNewTriggerNames ? string.Empty : t.State
            });
        }
    }

    partial void OnSelectedLogChanged(JobLogEntryViewModel? value)
    {
        _ = LoadSelectedLogOutputAsync(value);
    }

    [RelayCommand]
    private async Task RetryLoadSelectedLogOutputAsync()
    {
        await LoadSelectedLogOutputAsync(SelectedLog);
    }

    private async Task LoadSelectedLogOutputAsync(JobLogEntryViewModel? entry)
    {
        SelectedStdOut = string.Empty;
        SelectedStdErr = string.Empty;
        SelectedLogOutputError = string.Empty;
        HasSelectedOutput = false;

        if (!ShowHistoryTab || entry == null || !entry.Original.HasOutput)
        {
            return;
        }

        try
        {
            var output = await _apiService.GetJobLogOutputStrictAsync(_historyGroup, _historyName, entry.Original.Id);
            if (!ReferenceEquals(SelectedLog, entry))
            {
                return;
            }

            SelectedStdOut = output.StdOut ?? string.Empty;
            SelectedStdErr = output.StdErr ?? string.Empty;
            HasSelectedOutput = !string.IsNullOrEmpty(SelectedStdOut) || !string.IsNullOrEmpty(SelectedStdErr);
            RequestScrollHistoryOutputToTop?.Invoke();
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(SelectedLog, entry))
            {
                return;
            }

            SelectedLogOutputError = $"無法取得標準輸出，請重試（{ex.Message}）";
        }
    }

    [RelayCommand]
    public Task LoadLogsAsync()
    {
        var task = LoadLogsCoreAsync();
        _activeLoadLogsTask = task;
        return task;
    }

    private async Task LoadLogsCoreAsync()
    {
        if (!ShowHistoryTab) return;

        int requestVersion = ++_loadLogsVersion;
        LogsStatusText = "正在讀取執行紀錄…";
        HasLogsError = false;
        LogsErrorText = string.Empty;
        IsLogsEmpty = false;

        try
        {
            var (fromUtc, toUtc) = LogTimeRangeHelper.ResolvePresetRange(SelectedLogTimeRange);
            var rawLogs = await _apiService.GetJobLogsAsync(_historyGroup, _historyName, fromUtc, toUtc);
            if (requestVersion != _loadLogsVersion)
            {
                return;
            }

            if (_pendingTargetLogId.HasValue
                && rawLogs.All(l => l.Id != _pendingTargetLogId.Value)
                && !string.Equals(SelectedLogTimeRange, LogTimeRangeHelper.Last30Days, StringComparison.Ordinal))
            {
                // 若預設 7 天內找不到跨排程跳轉指定的紀錄，自動放寬為最近 30 天重查
                SelectedLogTimeRange = LogTimeRangeHelper.Last30Days;
                return;
            }

            if (_selectLatestExecutionResult
                && rawLogs.All(l => !IsExecutionOutputResultEvent(l.EventId))
                && !string.Equals(SelectedLogTimeRange, LogTimeRangeHelper.Last30Days, StringComparison.Ordinal))
            {
                // 若預設 7 天內找不到 201/203/328 結果事件，自動放寬為最近 30 天重查
                SelectedLogTimeRange = LogTimeRangeHelper.Last30Days;
                return;
            }

            _lastLogsSuccessTime = DateTime.Now;
            var selectedId = SelectedLog?.Original.Id;
            Logs.Clear();
            foreach (var l in rawLogs) Logs.Add(new JobLogEntryViewModel(l));
            SelectedStdOut = string.Empty;
            SelectedStdErr = string.Empty;
            SelectedLogOutputError = string.Empty;
            HasSelectedOutput = false;
            IsLogsEmpty = Logs.Count == 0;
            LogsStatusText = Logs.Count == 0 ? "此期間沒有執行紀錄" : $"已更新（{_lastLogsSuccessTime:HH:mm:ss}）";

            SelectedLog = Logs.FirstOrDefault(row => row.Original.Id == selectedId);
            if (_pendingTargetLogId.HasValue)
            {
                long targetId = _pendingTargetLogId.Value;
                _pendingTargetLogId = null;
                var target = Logs.FirstOrDefault(l => l.Original.Id == targetId);
                if (target != null)
                {
                    SelectedLog = target;
                    RequestScrollHistoryOutputToTop?.Invoke();
                }
            }
            else if (_selectLatestExecutionResult)
            {
                _selectLatestExecutionResult = false;
                var latestResult = Logs.FirstOrDefault(l => IsExecutionOutputResultEvent(l.Original.EventId));
                if (latestResult != null)
                {
                    SelectedLog = latestResult;
                    RequestScrollHistoryOutputToTop?.Invoke();
                }
            }
        }
        catch (Exception ex)
        {
            if (requestVersion != _loadLogsVersion)
            {
                return;
            }

            var lastTimeHint = _lastLogsSuccessTime.HasValue
                ? $"最後成功更新：{_lastLogsSuccessTime.Value:HH:mm:ss}｜"
                : string.Empty;
            LogsStatusText = "讀取失敗";
            LogsErrorText = $"{lastTimeHint}無法連線至 API，請重新整理（{ex.Message}）";
            HasLogsError = true;
            IsLogsEmpty = false;
        }
    }

    [RelayCommand]
    private void CopySelectedLogDetail()
    {
        if (SelectedLog == null)
        {
            return;
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(SelectedLog.Description);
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

    public string ResolveInitialBrowseDirectory(string? fieldValue, bool isFilePath)
    {
        if (!string.IsNullOrWhiteSpace(fieldValue))
        {
            try
            {
                var candidate = isFilePath ? Path.GetDirectoryName(fieldValue.Trim()) : fieldValue.Trim();
                if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
            }
        }

        var lastDir = _settingsStore.Load().LastBrowseDirectory;
        if (!string.IsNullOrWhiteSpace(lastDir) && Directory.Exists(lastDir))
        {
            return lastDir;
        }

        return string.Empty;
    }

    public void UpdateLastBrowseDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        _settingsStore.Update(data => data.LastBrowseDirectory = directoryPath);
    }

    [RelayCommand]
    private void BrowseFileName()
    {
        if (!CanBrowseLocalFiles)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "選擇執行檔或腳本",
            Filter = "程式與腳本 (*.exe;*.bat;*.cmd;*.ps1;*.py)|*.exe;*.bat;*.cmd;*.ps1;*.py|所有檔案 (*.*)|*.*",
            CheckFileExists = true
        };

        var initialDir = ResolveInitialBrowseDirectory(FileName, isFilePath: true);
        if (!string.IsNullOrWhiteSpace(initialDir))
        {
            dialog.InitialDirectory = initialDir;
        }

        if (dialog.ShowDialog() == true)
        {
            var selectedPath = dialog.FileName;
            var dir = Path.GetDirectoryName(selectedPath);
            UpdateLastBrowseDirectory(dir);

            var detectedKind = ActionTemplateBuilder.DetectFromFileExtension(selectedPath);
            if (detectedKind.HasValue)
            {
                ApplyTemplateResult(ActionTemplateBuilder.BuildForFile(detectedKind.Value, selectedPath));
            }
            else
            {
                FileName = selectedPath;
            }
        }
    }

    private void ResetSelectedTemplateToCustomSilent()
    {
        _suppressTemplatePrompt = true;
        try
        {
            SelectedActionTemplate = ActionTemplateBuilder.CustomDisplay;
        }
        finally
        {
            _suppressTemplatePrompt = false;
        }
    }

    private void HandleActionTemplateSelected(ActionTemplateKind kind)
    {
        if (kind == ActionTemplateKind.Robocopy)
        {
            var srcDialog = new OpenFolderDialog { Title = "選擇來源資料夾" };
            var initialDir = ResolveInitialBrowseDirectory(WorkingDirectory, isFilePath: false);
            if (!string.IsNullOrWhiteSpace(initialDir))
            {
                srcDialog.InitialDirectory = initialDir;
            }

            if (srcDialog.ShowDialog() != true)
            {
                ResetSelectedTemplateToCustomSilent();
                return;
            }

            var dstDialog = new OpenFolderDialog
            {
                Title = "選擇目的資料夾",
                InitialDirectory = srcDialog.FolderName
            };
            if (dstDialog.ShowDialog() != true)
            {
                ResetSelectedTemplateToCustomSilent();
                return;
            }

            UpdateLastBrowseDirectory(dstDialog.FolderName);
            ApplyTemplateResult(ActionTemplateBuilder.BuildForRobocopy(srcDialog.FolderName, dstDialog.FolderName));
            return;
        }

        var fileDialog = new OpenFileDialog
        {
            Title = "選擇範本目標檔案",
            Filter = ActionTemplateBuilder.GetFileFilter(kind),
            CheckFileExists = true
        };
        var initDir = ResolveInitialBrowseDirectory(FileName, isFilePath: true);
        if (!string.IsNullOrWhiteSpace(initDir))
        {
            fileDialog.InitialDirectory = initDir;
        }

        if (fileDialog.ShowDialog() != true)
        {
            ResetSelectedTemplateToCustomSilent();
            return;
        }

        UpdateLastBrowseDirectory(Path.GetDirectoryName(fileDialog.FileName));
        ApplyTemplateResult(ActionTemplateBuilder.BuildForFile(kind, fileDialog.FileName));
    }

    public bool ApplyTemplateResult(ActionTemplateResult template)
    {
        bool hasExisting = !string.IsNullOrWhiteSpace(FileName) || !string.IsNullOrWhiteSpace(Arguments);
        if (hasExisting)
        {
            var confirm = ConfirmOverwriteHandler
                ?? (msg => MessageBox.Show(msg, _apiService.FormatWindowTitle("確認"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
            if (!confirm("以範本取代目前的執行檔與引數？"))
            {
                return false;
            }
        }

        FileName = template.FileName;
        Arguments = template.Arguments;

        if (!string.IsNullOrWhiteSpace(template.WorkingDirectory) && string.IsNullOrWhiteSpace(WorkingDirectory))
        {
            WorkingDirectory = template.WorkingDirectory;
        }

        if (!string.IsNullOrWhiteSpace(template.OutputEncoding)
            && string.Equals(OutputEncoding, "OEM", StringComparison.OrdinalIgnoreCase))
        {
            OutputEncoding = template.OutputEncoding;
        }

        if (!string.IsNullOrWhiteSpace(template.SuccessExitCodes)
            && string.Equals(string.IsNullOrWhiteSpace(SuccessExitCodes) ? "0" : SuccessExitCodes.Trim(), "0", StringComparison.Ordinal))
        {
            SuccessExitCodes = template.SuccessExitCodes;
        }

        return true;
    }

    [RelayCommand]
    private void BrowseWorkingDirectory()
    {
        if (!CanBrowseLocalFiles)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "選擇工作目錄"
        };

        var initialDir = ResolveInitialBrowseDirectory(WorkingDirectory, isFilePath: false);
        if (!string.IsNullOrWhiteSpace(initialDir))
        {
            dialog.InitialDirectory = initialDir;
        }

        if (dialog.ShowDialog() == true)
        {
            WorkingDirectory = dialog.FolderName;
            UpdateLastBrowseDirectory(dialog.FolderName);
        }
    }

    [RelayCommand]
    private void AddTrigger()
    {
        var vm = new EditTriggerViewModel(null, _apiService, _settingsStore);
        var window = new EditTriggerWindow(vm);
        if (window.ShowDialog() == true)
        {
            Triggers.Add(vm.ToDto());
        }
    }

    private bool HasSelectedTrigger() => SelectedTrigger != null;

    [RelayCommand(CanExecute = nameof(HasSelectedTrigger))]
    private void EditTrigger()
    {
        if (SelectedTrigger == null) return;
        var vm = new EditTriggerViewModel(SelectedTrigger, _apiService, _settingsStore);
        var window = new EditTriggerWindow(vm);
        if (window.ShowDialog() == true)
        {
            var idx = Triggers.IndexOf(SelectedTrigger);
            Triggers[idx] = vm.ToDto();
            SelectedTrigger = Triggers[idx];
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedTrigger))]
    private void DeleteTrigger()
    {
        if (SelectedTrigger != null)
        {
            Triggers.Remove(SelectedTrigger);
            SelectedTrigger = null;
        }
    }

    [RelayCommand]
    private async Task CreateOrUpdateAsync(Window window)
    {
        await TrySaveAsync(window);
    }

    internal Action<string>? ShowMessageHandler { get; set; }

    private void NotifyMessage(string message)
    {
        if (ShowMessageHandler != null)
        {
            ShowMessageHandler(message);
        }
        else
        {
            MessageBox.Show(message);
        }
    }

    public async Task<bool> TrySaveAsync(Window? window)
    {
        if (string.IsNullOrWhiteSpace(JobName))
        {
            NotifyMessage("任務名稱為必填欄位。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(JobGroup))
        {
            NotifyMessage("任務群組為必填欄位。");
            return false;
        }

        if (SystemJobs.IsSystemGroup(JobGroup))
        {
            NotifyMessage("群組名稱 System 為系統保留。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(FileName))
        {
            NotifyMessage("執行檔路徑為必填欄位。");
            return false;
        }

        var request = BuildScheduleRequest();

        try
        {
            ScheduleRequestValidator.Validate(request);
        }
        catch (System.ArgumentException ex)
        {
            NotifyMessage(ex.Message);
            return false;
        }

        if (IsImportPreviewMode)
        {
            ResultRequest = request;
            CloseWindowAsSaved(window);
            return true;
        }

        try
        {
            string targetName = request.JobName.Trim();
            string targetGroup = request.JobGroup.Trim();
            request.JobName = targetName;
            request.JobGroup = targetGroup;

            bool needsRename = IsEditMode && !IsImportPreviewMode
                && (!string.Equals(targetName, _originalJobName, StringComparison.Ordinal)
                    || !string.Equals(targetGroup, _originalJobGroup, StringComparison.Ordinal));

            if (needsRename)
            {
                bool sameCaseInsensitiveKey =
                    string.Equals(targetGroup, _originalJobGroup, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(targetName, _originalJobName, StringComparison.OrdinalIgnoreCase);

                if (!sameCaseInsensitiveKey)
                {
                    var existingJobs = await _apiService.GetAllJobsAsync();
                    if (existingJobs.Any(j =>
                            string.Equals(j.JobGroup, targetGroup, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(j.JobName, targetName, StringComparison.OrdinalIgnoreCase)))
                    {
                        NotifyMessage($"目標排程「{targetGroup}.{targetName}」已存在，請使用其他名稱。");
                        return false;
                    }
                }

                // 先以原名稱更新排程內容，避免改名成功但內容更新失敗導致「名改內容未改」
                var originalKeyRequest = BuildScheduleRequest();
                originalKeyRequest.JobGroup = _originalJobGroup;
                originalKeyRequest.JobName = _originalJobName;
                await _apiService.CreateJobAsync(originalKeyRequest, isCreateMode: false);

                try
                {
                    await _apiService.RenameJobAsync(_originalJobGroup, _originalJobName, targetGroup, targetName);
                }
                catch (Exception renameEx)
                {
                    NotifyMessage($"內容已更新，但名稱變更失敗：{renameEx.Message}");
                    return false;
                }

                _originalJobGroup = targetGroup;
                _originalJobName = targetName;
            }
            else
            {
                await _apiService.CreateJobAsync(request, IsCreationMode);
            }

            if (IsEditMode)
            {
                _historyGroup = targetGroup;
                _historyName = targetName;
            }
            ResultRequest = request;
            MarkCleanSnapshot();
            CloseWindowAsSaved(window);
            return true;
        }
        catch (System.Exception ex)
        {
            NotifyMessage($"建立/更新失敗: {ex.Message}");
            return false;
        }
    }

    private static void CloseWindowAsSaved(Window? window)
    {
        if (window == null)
        {
            return;
        }

        if (window is AddJobWindow addWin)
        {
            addWin.MarkSavedAndClosing();
        }

        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            window.DialogResult = true;
        }
        window.Close();
    }

    public int? ComputeMaxRunTimeSeconds()
    {
        if (!HasMaxRunTime)
        {
            return null;
        }

        int multiplier = MaxRunTimeUnitIndex switch
        {
            0 => 1,
            1 => 60,
            2 => 3600,
            _ => 86400
        };
        return System.Math.Max(1, MaxRunTimeValue) * multiplier;
    }
}
