using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class JsonImportWindow : FluentWindow
{
    private readonly JsonImportViewModel _viewModel;
    private readonly UiSettingsStore _settingsStore;

    public JsonImportViewModel ViewModel => _viewModel;

    public JsonImportWindow(JobExportPackage package, SchedulerApiService? apiService = null)
        : this(new JsonImportViewModel(package, apiService), null)
    {
    }

    internal JsonImportWindow(JsonImportViewModel viewModel, UiSettingsStore? settingsStore = null)
    {
        _viewModel = viewModel;
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        DataContext = _viewModel;
        Title = _viewModel.ApiService.FormatWindowTitle(Title);
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "JsonImportWindow", ImportPreviewGrid);
        Closed += (_, _) => UiSettingsStore.SaveWindowSize(this, _settingsStore, "JsonImportWindow", ImportPreviewGrid);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshPreviewAsync();
    }

    internal static BatchResultWindow CreateResultDialog(JobImportResult result, SchedulerApiService? apiService = null)
    {
        var details = result.Details.Select(detail =>
        {
            if (string.IsNullOrWhiteSpace(detail.Message))
            {
                return detail;
            }

            var message = Regex.Replace(detail.Message, @"(?<![A-Za-z0-9_]) *(overwrite|skipExisting|createOnly)(?![A-Za-z0-9_]) *",
                match =>
                {
                    var mode = match.Groups[1].Value.ToUpperInvariant() switch
                    {
                        "OVERWRITE" => JsonImportViewModel.ModeOverwrite,
                        "SKIPEXISTING" => JsonImportViewModel.ModeSkipExisting,
                        _ => JsonImportViewModel.ModeCreateOnly
                    };
                    return $"「{mode}」";
                }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return new JobImportDetail { JobKey = detail.JobKey, Action = detail.Action, Message = message };
        }).ToList();

        var summary = $"匯入完成：成功 {result.ImportedCount} 筆、略過 {result.SkippedCount} 筆、失敗 {result.FailedCount} 筆。";
        return new BatchResultWindow("匯入完成", summary, BatchResultWindow.GroupDetails(details), apiService);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
