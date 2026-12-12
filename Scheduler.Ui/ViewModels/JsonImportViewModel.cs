using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui.ViewModels;

public partial class JsonImportItemViewModel : ObservableObject
{
    public JobExportItem Item { get; }

    [ObservableProperty]
    private bool _isSelected = true;

    [ObservableProperty]
    private bool _canSelect = true;

    [ObservableProperty]
    private string _previewStatus = "待預覽";

    public string JobGroup => Item.JobGroup;
    public string JobName => Item.JobName;
    public string TriggerSummary { get; }

    public JsonImportItemViewModel(JobExportItem item)
    {
        Item = item;
        if (item.Triggers == null || item.Triggers.Any(t => t == null))
        {
            TriggerSummary = "觸發器資料不可空白。";
        }
        else if (item.Triggers.Count == 0)
        {
            TriggerSummary = "無排程 (僅手動)";
        }
        else if (item.Triggers.Count == 1)
        {
            TriggerSummary = TriggerDescriptionHelper.GetDescription(item.Triggers[0]);
        }
        else
        {
            TriggerSummary = "已定義多個觸發程序";
        }
    }
}

public partial class JsonImportViewModel : ObservableObject
{
    private readonly JobExportPackage _package;
    private readonly SchedulerApiService _apiService;
    internal SchedulerApiService ApiService => _apiService;
    private bool _suppressPreviewOnModeChange;
    private int _previewVersion;
    private bool _updatingRows;
    private int _selected;
    private int _skipped;

    public string PreviewCounts { get; private set; } = string.Empty;

    private void UpdateCounts()
    {
        if (_updatingRows) return;
        _selected = _skipped = 0;
        int importing = 0;
        foreach (var row in Items.Where(row => row.IsSelected))
        {
            _selected++;
            if (row.PreviewStatus == "略過") _skipped++;
            if (row.PreviewStatus is "新增" or "覆蓋") importing++;
        }
        PreviewCounts = importing + _skipped == _selected
            ? $"已選 {_selected} · 將匯入 {importing} · 略過 {_skipped}"
            : $"已選 {_selected} · 將匯入 — · 略過 —";
        OnPropertyChanged(nameof(PreviewCounts));
        ExecuteImportCommand.NotifyCanExecuteChanged();
    }

    private bool _previewReady;
    private bool _importing;
    private readonly Dictionary<JsonImportItemViewModel, JobImportDetail> _skips = new();
    private static bool Writable(JsonImportItemViewModel row) =>
        row.IsSelected && row.CanSelect && row.PreviewStatus is "新增" or "覆蓋";

    private bool CanImport() => !IsBusy && !_apiService.JobsOffline && _previewReady && Items.Any(Writable);

    internal void OnAvailabilityChanged(bool offline)
    {
        if (_importing) return;
        if (!offline) _ = RefreshPreviewAsync();
        else InvalidatePreview();
    }

    private void InvalidatePreview()
    {
        _previewVersion++;
        _previewReady = false;
        _skips.Clear();
        foreach (var row in Items)
        {
            row.CanSelect = false;
            row.PreviewStatus = "待預覽";
        }
        IsBusy = false;
        UpdateCounts();
    }

    public const string ModeSkipExisting = "略過已存在";
    public const string ModeOverwrite = "覆蓋";
    public const string ModeCreateOnly = "只新增";

    public ObservableCollection<JsonImportItemViewModel> Items { get; } = new();

    public IReadOnlyList<string> ConflictModeOptions { get; } = new[]
    {
        ModeSkipExisting,
        ModeOverwrite,
        ModeCreateOnly
    };

    [ObservableProperty]
    private string _selectedConflictMode = ModeSkipExisting;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteImportCommand))]
    private bool _isBusy;

    public JobImportResult? FinalResult { get; private set; }
    public List<JobExportItem> ImportedItemsSnapshot { get; private set; } = new();

    public JsonImportViewModel(JobExportPackage package, SchedulerApiService? apiService = null)
    {
        _package = package ?? new JobExportPackage();
        _apiService = apiService ?? new SchedulerApiService();

        foreach (var job in _package.Jobs ?? [])
        {
            var row = new JsonImportItemViewModel(job ?? new JobExportItem { JobName = "", FileName = "" });
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(row.IsSelected)) UpdateCounts();
            };
            Items.Add(row);
        }
        UpdateCounts();
    }

    partial void OnSelectedConflictModeChanged(string value)
    {
        if (_importing) return;
        if (_suppressPreviewOnModeChange) InvalidatePreview();
        if (!_suppressPreviewOnModeChange)
        {
            _ = RefreshPreviewAsync();
        }
    }

    public string ToApiMode() => SelectedConflictMode switch
    {
        ModeOverwrite => "overwrite",
        ModeCreateOnly => "createOnly",
        _ => "skipExisting"
    };

    public void SetConflictModeWithoutAutoRefresh(string modeDisplay)
    {
        _suppressPreviewOnModeChange = true;
        try
        {
            SelectedConflictMode = modeDisplay;
        }
        finally
        {
            _suppressPreviewOnModeChange = false;
        }
    }

    internal Task CurrentPreview { get; private set; } = Task.CompletedTask;

    public Task RefreshPreviewAsync() => CurrentPreview = LoadPreviewAsync();

    private async Task LoadPreviewAsync()
    {
        if (_importing) return;
        InvalidatePreview();
        if (_apiService.JobsOffline || Items.Count == 0)
        {
            return;
        }

        var version = _previewVersion;
        IsBusy = true;

        try
        {
            var pkg = new JobExportPackage
            {
                Version = _package.Version,
                ExportedAtUtc = _package.ExportedAtUtc,
                Jobs = Items.Select(i => i.Item).ToList()
            };

            var preview = await _apiService.ImportJobsAsync(pkg, ToApiMode(), dryRun: true);
            if (version != _previewVersion) return;
            _updatingRows = true;
            for (int i = 0; i < Items.Count; i++)
            {
                var row = Items[i];
                var detail = i < preview.Details.Count ? preview.Details[i] : null;
                if (detail == null || detail.Action is not ("新增" or "覆蓋" or "略過" or "驗證失敗")
                    || (detail.JobKey.Length > 0 && detail.JobKey != $"{row.JobGroup}/{row.JobName}"))
                {
                    row.PreviewStatus = "未知";
                    row.CanSelect = false;
                    row.IsSelected = false;
                    continue;
                }

                if (string.Equals(detail.Action, "驗證失敗", StringComparison.Ordinal))
                {
                    row.PreviewStatus = $"錯誤：{detail.Message}";
                    row.CanSelect = false;
                    row.IsSelected = false;
                }
                else if (string.Equals(detail.Action, "略過", StringComparison.Ordinal))
                {
                    _skips[row] = detail;
                    row.PreviewStatus = "略過";
                    row.CanSelect = true;
                }
                else
                {
                    row.PreviewStatus = detail.Action; // 新增 / 覆蓋
                    row.CanSelect = true;
                }
            }
            _previewReady = true;
        }
        catch (Exception ex)
        {
            if (version != _previewVersion) return;
            foreach (var row in Items)
            {
                row.PreviewStatus = $"預覽失敗：{ex.Message}";
            }
        }
        finally
        {
            if (version == _previewVersion)
            {
                _updatingRows = false;
                UpdateCounts();
                IsBusy = false;
            }
        }
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(true);

    [RelayCommand]
    private void ClearSelection() => SetSelection(false);

    private void SetSelection(bool selected)
    {
        _updatingRows = true;
        foreach (var item in Items) item.IsSelected = selected && item.CanSelect;
        _updatingRows = false;
        UpdateCounts();
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ExecuteImportAsync(Window? window)
    {
        if (!CanImport()) return;
        var selected = Items.Where(i => Writable(i) || (i.IsSelected && _skips.ContainsKey(i))).ToList();
        var selectedItems = selected.Where(Writable).ToList();
        _importing = true;
        _previewReady = false;
        IsBusy = true;
        try
        {
            var pkg = new JobExportPackage
            {
                Version = _package.Version,
                ExportedAtUtc = _package.ExportedAtUtc,
                Jobs = selectedItems.Select(i => i.Item).ToList()
            };

            FinalResult = await _apiService.ImportJobsAsync(pkg, ToApiMode(), dryRun: false);
            ImportedItemsSnapshot = selectedItems.Zip(FinalResult.Details)
                .Where(pair => pair.Second.Action is "新增" or "覆蓋")
                .Select(pair => pair.First.Item)
                .ToList();

            for (int i = 0; i < selected.Count; i++)
            {
                if (!_skips.TryGetValue(selected[i], out var skipped)) continue;
                FinalResult.Details.Insert(Math.Min(i, FinalResult.Details.Count), skipped);
                FinalResult.SkippedCount++;
            }

            if (window != null)
            {
                window.DialogResult = true;
                window.Close();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"匯入失敗: {ex.Message}", "匯入失敗");
        }
        finally
        {
            _importing = false;
            IsBusy = false;
        }
    }
}
