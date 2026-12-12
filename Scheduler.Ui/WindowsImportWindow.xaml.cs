using System.Windows;
using System.Windows.Input;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class WindowsImportWindow : FluentWindow
{
    public WindowsImportWindow(SchedulerApiService? apiService = null)
        : this(new WindowsImportViewModel(apiService))
    {
    }

    public WindowsImportWindow(WindowsImportViewModel viewModel)
    {
        ApplicationThemeManager.Apply(ApplicationTheme.Light);
        InitializeComponent();
        DataContext = viewModel;
        Title = viewModel.ApiService.FormatWindowTitle(Title);
        viewModel.PropertyChanged += PreviewStateChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= PreviewStateChanged;
    }

    private void PreviewStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WindowsImportViewModel.HasValidPreview)
            || DataContext is not WindowsImportViewModel vm) return;

        ConvertButton.Appearance = vm.HasValidPreview ? ControlAppearance.Secondary : ControlAppearance.Primary;
        ImportButton.Appearance = vm.HasValidPreview ? ControlAppearance.Primary : ControlAppearance.Secondary;
        PreviewRow.Height = new GridLength(1, GridUnitType.Star);
        SourceRow.Height = new GridLength(1, GridUnitType.Star);
        if (!vm.HasValidPreview) return;

        // Keep the tab strip and toolbar, then fit the header and up to three source rows.
        SourceTabs.UpdateLayout();
        var grid = vm.IsLocalSourceTabSelected ? LocalTasksGrid : XmlFilesGrid;
        var chrome = SourceTabs.ActualHeight - grid.ActualHeight;
        SourceRow.Height = new GridLength(chrome + grid.ColumnHeaderHeight
            + Math.Min(3, grid.Items.Count) * grid.RowHeight + grid.BorderThickness.Top + grid.BorderThickness.Bottom);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is WindowsImportViewModel vm && vm.LocalTasks.Count == 0)
        {
            await vm.LoadLocalTasksAsync();
        }
    }

    private void PreviewDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is WindowsImportViewModel vm && vm.EditPreviewItemCommand.CanExecute(vm.SelectedPreviewItem))
        {
            vm.EditPreviewItemCommand.Execute(vm.SelectedPreviewItem);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
