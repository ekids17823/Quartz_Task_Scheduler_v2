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
