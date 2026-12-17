using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui
{
    public partial class MainWindow : FluentWindow
    {
        private readonly UiSettingsStore _settingsStore;
        private double _savedGroupPaneWidth = 220;
        private string? _sortColumnHeader;
        private ListSortDirection? _sortDirection;
        private Rect _normalBounds;
        private bool _isSyncingSelection;

        public MainWindow() : this(null)
        {
        }

        internal MainWindow(UiSettingsStore? settingsStore, SchedulerApiService? apiService = null)
        {
            _settingsStore = settingsStore ?? UiSettingsStore.Default;
            var model = new MainViewModel(apiService, _settingsStore);
            model.ApiService.Owner = this;
            DataContext = model;
            Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
            InitializeComponent();
            model.ApiService.TrackWindow(this, Title);
            var identityTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            identityTimer.Tick += async (_, _) => await model.ApiService.RefreshInstanceAsync();
            Loaded += async (_, _) =>
            {
                identityTimer.Start();
                await model.ApiService.RefreshInstanceAsync();
            };
            Closed += (_, _) => identityTimer.Stop();
            ApplyPersistedSettings();
            InitializeColumnHeaderContextMenu();

            LocationChanged += (_, _) => TrackNormalBounds();
            SizeChanged += (_, _) => TrackNormalBounds();

            if (DataContext is MainViewModel vm)
            {
                AttachMenuDataContext(ImportExportMenu, vm);
                AttachMenuDataContext(ViewMenu, vm);
                AttachMenuDataContext(SystemMenu, vm);
                AttachMenuDataContext(MoreMenu, vm);
                vm.PropertyChanged += MainViewModel_PropertyChanged;
                vm.FocusSearchRequested += MainViewModel_FocusSearchRequested;
                vm.RestoreMultiSelectionRequested += MainViewModel_RestoreMultiSelectionRequested;
                vm.RevealJobRequested += MainViewModel_RevealJobRequested;
                vm.ManageConnectionsRequested += OpenManageConnectionsDialog;
                SyncGroupColumnWidth(vm.IsGroupPaneVisible);
            }

            Closed += async (_, _) =>
            {
                SavePersistedSettings();
                if (DataContext is MainViewModel viewModel)
                {
                    viewModel.PropertyChanged -= MainViewModel_PropertyChanged;
                    viewModel.FocusSearchRequested -= MainViewModel_FocusSearchRequested;
                    viewModel.RestoreMultiSelectionRequested -= MainViewModel_RestoreMultiSelectionRequested;
                    viewModel.RevealJobRequested -= MainViewModel_RevealJobRequested;
                    viewModel.ManageConnectionsRequested -= OpenManageConnectionsDialog;
                    await viewModel.DisposeAsync();
                }
            };
        }

        internal void UpdateIdentity(string? name, System.Windows.Media.Brush? brush)
        {
            InstanceLabel.Text = name ?? "";
            InstanceDot.Fill = brush;
            InstanceDot.Visibility = brush == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private double _wideActionsWidth;

        private void ActionBar_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (WideActions.Visibility == Visibility.Visible)
                _wideActionsWidth = WideActions.DesiredSize.Width;

            var fullWidth = ActionBar.Children.OfType<FrameworkElement>().Sum(group => group.DesiredSize.Width)
                - MoreActions.DesiredSize.Width - WideActions.DesiredSize.Width + _wideActionsWidth;
            bool compact = e.NewSize.Width < Math.Ceiling(fullWidth);
            WideActions.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            MoreActions.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void AttachMenuDataContext(ContextMenu menu, object dataContext)
        {
            menu.DataContext = dataContext;
            foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
            {
                item.DataContext = dataContext;
            }
            menu.Opened += (_, _) =>
            {
                menu.DataContext = dataContext;
                foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
                {
                    item.DataContext = dataContext;
                }
            };
        }

        private void MainViewModel_RevealJobRequested(JobItemViewModel target)
        {
            JobsDataGrid.SelectedItem = target;
            JobsDataGrid.ScrollIntoView(target);
        }

        private void MainViewModel_RestoreMultiSelectionRequested(System.Collections.Generic.IReadOnlyList<JobItemViewModel> items)
        {
            if (_isSyncingSelection)
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                JobsDataGrid.SelectedItems.Clear();
                foreach (var item in items)
                {
                    JobsDataGrid.SelectedItems.Add(item);
                }
            }
            finally
            {
                _isSyncingSelection = false;
            }
        }

        private void JobsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingSelection || DataContext is not MainViewModel vm)
            {
                return;
            }

            _isSyncingSelection = true;
            try
            {
                var selected = JobsDataGrid.SelectedItems.OfType<JobItemViewModel>().ToList();
                vm.SetSelectedJobs(selected);
            }
            finally
            {
                _isSyncingSelection = false;
            }
        }

        private void MainViewModel_FocusSearchRequested()
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
        }

        private void JobsDataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
            {
                return;
            }

            if (DataContext is not MainViewModel vm)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                if (JobsDataGrid.SelectedItems.Count == 1 && vm.EditJobCommand.CanExecute(null))
                {
                    vm.EditJobCommand.Execute(null);
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                if (JobsDataGrid.SelectedItems.Count >= 1 && vm.DeleteJobCommand.CanExecute(null))
                {
                    vm.DeleteJobCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (JobsDataGrid.SelectionMode == DataGridSelectionMode.Extended)
                {
                    JobsDataGrid.SelectAll();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape && JobsDataGrid.SelectedItems.Count > 0)
            {
                ClearJobSelection();
                e.Handled = true;
            }
        }

        private void JobsDataGrid_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            if (HasAncestorOfType<DataGridRow>(source)
                || HasAncestorOfType<DataGridColumnHeader>(source)
                || HasAncestorOfType<System.Windows.Controls.Primitives.ScrollBar>(source))
            {
                return;
            }

            if (JobsDataGrid.SelectedItems.Count > 0 || (DataContext is MainViewModel vm && vm.SelectedJob != null))
            {
                ClearJobSelection();
            }
        }

        internal void ClearJobSelection()
        {
            JobsDataGrid.UnselectAll();
            if (DataContext is MainViewModel vm)
            {
                vm.SelectedJob = null;
                vm.SetSelectedJobs(Array.Empty<JobItemViewModel>());
            }
        }

        private static bool HasAncestorOfType<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T)
                {
                    return true;
                }

                current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private void TrackNormalBounds()
        {
            if (WindowState == WindowState.Normal && Width > 0 && Height > 0)
            {
                _normalBounds = new Rect(Left, Top, Width, Height);
            }
        }

        private void MainViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.IsGroupPaneVisible) && DataContext is MainViewModel vm)
            {
                SyncGroupColumnWidth(vm.IsGroupPaneVisible);
            }
        }

        private void SyncGroupColumnWidth(bool visible)
        {
            if (visible)
            {
                GroupColumn.MinWidth = 140;
                GroupColumn.Width = new GridLength(Math.Max(140, _savedGroupPaneWidth));
            }
            else
            {
                if (GroupColumn.ActualWidth >= 140)
                {
                    _savedGroupPaneWidth = GroupColumn.ActualWidth;
                }
                else if (GroupColumn.Width.IsAbsolute && GroupColumn.Width.Value >= 140)
                {
                    _savedGroupPaneWidth = GroupColumn.Width.Value;
                }

                GroupColumn.MinWidth = 0;
                GroupColumn.Width = new GridLength(0);
            }
        }

        private void ApplyPersistedSettings()
        {
            var data = _settingsStore.Load();
            var layout = data.MainWindow;

            _savedGroupPaneWidth = Math.Max(140, layout.GroupPaneWidth);
            GroupColumn.Width = new GridLength(_savedGroupPaneWidth);

            var areas = WindowPlacementHelper.GetMonitorWorkAreas();
            Rect resolved = layout.Left.HasValue && layout.Top.HasValue
                ? WindowPlacementHelper.ResolvePlacement(
                    new Rect(layout.Left.Value, layout.Top.Value, layout.Width, layout.Height), areas, SystemParameters.WorkArea)
                : WindowPlacementHelper.FitToWorkArea(new Rect(0, 0, layout.Width, layout.Height), SystemParameters.WorkArea, center: true);

            Left = resolved.Left;
            Top = resolved.Top;
            Width = resolved.Width;
            Height = resolved.Height;
            _normalBounds = resolved;

            if (layout.Maximized)
            {
                WindowState = WindowState.Maximized;
            }

            UiSettingsStore.ApplyColumns(JobsDataGrid, layout.Columns, nonHideableHeader: "名稱");

            // WPF 只能凍結最左側欄位，保留使用者已儲存的其他順序。
            JobsDataGrid.FrozenColumnCount = JobsDataGrid.Columns[0].DisplayIndex <= 0 ? 1 : 0;

            if (!string.IsNullOrWhiteSpace(layout.SortColumn) &&
                Enum.TryParse<ListSortDirection>(layout.SortDirection, true, out var dir))
            {
                ApplySort(layout.SortColumn, dir);
            }
        }

        internal void ApplySort(string columnHeader, ListSortDirection direction)
        {
            var col = JobsDataGrid.Columns.FirstOrDefault(c =>
                string.Equals(c.Header?.ToString(), columnHeader, StringComparison.Ordinal));
            if (col == null)
            {
                return;
            }

            var memberPath = col.SortMemberPath;
            if (string.IsNullOrWhiteSpace(memberPath) && col is DataGridBoundColumn boundCol &&
                boundCol.Binding is System.Windows.Data.Binding binding)
            {
                memberPath = binding.Path?.Path;
            }

            if (string.IsNullOrWhiteSpace(memberPath))
            {
                return;
            }

            foreach (var c in JobsDataGrid.Columns)
            {
                c.SortDirection = null;
            }

            col.SortDirection = direction;
            _sortColumnHeader = columnHeader;
            _sortDirection = direction;

            if (DataContext is MainViewModel vm)
            {
                vm.JobsView.SortDescriptions.Clear();
                vm.JobsView.SortDescriptions.Add(new SortDescription(memberPath, direction));
            }
        }

        private void JobsDataGrid_Sorting(object sender, DataGridSortingEventArgs e)
        {
            var nextDirection = e.Column.SortDirection != ListSortDirection.Ascending
                ? ListSortDirection.Ascending
                : ListSortDirection.Descending;

            _sortColumnHeader = e.Column.Header?.ToString();
            _sortDirection = nextDirection;
        }

        private void InitializeColumnHeaderContextMenu()
        {
            var contextMenu = new ContextMenu();
            contextMenu.Opened += (_, _) => RebuildColumnVisibilityMenu(contextMenu);

            var headerStyle = new Style(typeof(DataGridColumnHeader));
            var baseStyle = JobsDataGrid.ColumnHeaderStyle;
            if (baseStyle != null)
            {
                headerStyle.BasedOn = baseStyle;
            }

            headerStyle.Setters.Add(new Setter(ContextMenuProperty, contextMenu));
            JobsDataGrid.ColumnHeaderStyle = headerStyle;
        }

        private void RebuildColumnVisibilityMenu(ContextMenu menu)
        {
            menu.Items.Clear();
            foreach (var col in JobsDataGrid.Columns.OrderBy(c => c.DisplayIndex))
            {
                var header = col.Header?.ToString();
                if (string.IsNullOrWhiteSpace(header))
                {
                    continue;
                }

                bool isNameColumn = string.Equals(header, "名稱", StringComparison.Ordinal);
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = header,
                    IsCheckable = true,
                    IsChecked = col.Visibility == Visibility.Visible,
                    IsEnabled = !isNameColumn
                };
                item.Click += (_, _) =>
                {
                    if (!isNameColumn)
                    {
                        col.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                    }
                };
                menu.Items.Add(item);
            }
        }

        internal void SavePersistedSettings()
        {
            if (DataContext is MainViewModel vm && vm.IsGroupPaneVisible)
            {
                if (GroupColumn.ActualWidth >= 140)
                {
                    _savedGroupPaneWidth = GroupColumn.ActualWidth;
                }
                else if (GroupColumn.Width.IsAbsolute && GroupColumn.Width.Value >= 140)
                {
                    _savedGroupPaneWidth = GroupColumn.Width.Value;
                }
            }

            var bounds = WindowState == WindowState.Normal && ActualWidth > 0 && ActualHeight > 0
                ? new Rect(Left, Top, Width, Height)
                : (_normalBounds.Width >= 300 ? _normalBounds : new Rect(Left, Top, Width, Height));

            var sortedCol = JobsDataGrid.Columns.FirstOrDefault(c => c.SortDirection.HasValue);
            var sortHeader = sortedCol?.Header?.ToString() ?? _sortColumnHeader;
            var sortDir = (sortedCol?.SortDirection ?? _sortDirection)?.ToString();

            _settingsStore.Update(data =>
            {
                data.MainWindow.Left = Math.Round(bounds.Left, 1);
                data.MainWindow.Top = Math.Round(bounds.Top, 1);
                data.MainWindow.Width = Math.Round(bounds.Width, 1);
                data.MainWindow.Height = Math.Round(bounds.Height, 1);
                data.MainWindow.Maximized = WindowState == WindowState.Maximized;
                data.MainWindow.GroupPaneWidth = Math.Round(Math.Max(140, _savedGroupPaneWidth), 1);
                data.MainWindow.SortColumn = sortHeader;
                data.MainWindow.SortDirection = sortDir;
                data.MainWindow.Columns ??= new();
                UiSettingsStore.CaptureColumns(JobsDataGrid, data.MainWindow.Columns, allowHide: true);
            });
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

        private void GroupTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not System.Windows.Controls.TreeViewItem)
            {
                dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
            }

            if (dep is System.Windows.Controls.TreeViewItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }
    }
}
