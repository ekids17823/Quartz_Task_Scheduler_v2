using Scheduler.Ui.ViewModels;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using System.Windows;
using System.Windows.Input;

namespace Scheduler.Ui
{
    public partial class MainWindow : FluentWindow
    {
        public MainWindow()
        {
            ApplicationThemeManager.Apply(ApplicationTheme.Light);
            InitializeComponent();
            Closed += async (_, _) =>
            {
                if (DataContext is MainViewModel viewModel)
                {
                    await viewModel.DisposeAsync();
                }
            };
        }

        private void DataGridRow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is MainViewModel vm && vm.EditJobCommand.CanExecute(null))
            {
                vm.EditJobCommand.Execute(null);
            }
        }

        private void GroupTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.SelectGroupNode(e.NewValue as GroupTreeNodeViewModel);
            }
        }
    }
}
