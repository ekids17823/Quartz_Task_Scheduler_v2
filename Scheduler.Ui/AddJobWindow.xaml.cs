using System;
using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class AddJobWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;

    public AddJobWindow(JobItemViewModel? existingJob = null, SchedulerApiService? apiService = null)
        : this(new AddJobViewModel(existingJob, apiService), null)
    {
    }

    public AddJobWindow(AddJobViewModel viewModel)
        : this(viewModel, null)
    {
    }

    internal AddJobWindow(AddJobViewModel viewModel, UiSettingsStore? settingsStore)
    {
        _settingsStore = settingsStore ?? UiSettingsStore.Default;
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ApiService.TrackWindow(this, "", viewModel.RefreshTitle);
        viewModel.RequestScrollHistoryOutputToTop += OnRequestScrollHistoryOutputToTop;
        UiSettingsStore.ApplyWindowSize(this, _settingsStore, "AddJobWindow", HistoryLogsGrid);
        Closed += (_, _) =>
        {
            viewModel.RequestScrollHistoryOutputToTop -= OnRequestScrollHistoryOutputToTop;
            UiSettingsStore.SaveWindowSize(this, _settingsStore, "AddJobWindow", HistoryLogsGrid);
        };
    }

    private void OnRequestScrollHistoryOutputToTop()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(OnRequestScrollHistoryOutputToTop);
            return;
        }

        if (HistoryLogsGrid.SelectedItem != null)
        {
            HistoryLogsGrid.ScrollIntoView(HistoryLogsGrid.SelectedItem);
        }
        DetailsView.OutputScroll.ScrollToTop();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        this.DialogResult = false;
        this.Close();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // 歷程關閉可以取消儲存提示，不能讓 IsCancel 自動關掉編輯窗。
        if (!e.Handled && e.Key == System.Windows.Input.Key.Escape && HistoryCloseButton.IsVisible)
        {
            e.Handled = true;
            HistoryClose_Click(HistoryCloseButton, e);
        }
    }

    private async void HistoryClose_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AddJobViewModel vm && vm.HasUnsavedChanges)
        {
            var choice = PromptSaveChanges(this);
            if (choice == System.Windows.MessageBoxResult.Cancel)
            {
                return;
            }

            if (choice == System.Windows.MessageBoxResult.Yes)
            {
                await vm.TrySaveAsync(this);
                return;
            }
        }

        this.DialogResult = false;
        this.Close();
    }

    private static System.Windows.MessageBoxResult PromptSaveChanges(Window owner)
    {
        var result = System.Windows.MessageBoxResult.Cancel;
        var prompt = CreateSaveChangesPrompt(value => result = value);
        if (owner.DataContext is AddJobViewModel model)
            model.ApiService.TrackWindow(prompt, prompt.Title);
        prompt.Owner = owner;
        prompt.ShowDialog();
        return result;
    }

    internal static Window CreateSaveChangesPrompt(Action<System.Windows.MessageBoxResult> complete)
    {
        var prompt = new Window
        {
            Title = "儲存變更",
            Width = 340,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var text = new System.Windows.Controls.TextBlock
        {
            Text = "是否儲存變更？",
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        root.Children.Add(text);

        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        System.Windows.Controls.Grid.SetRow(buttons, 1);

        var saveBtn = new Wpf.Ui.Controls.Button { Content = "儲存", Appearance = ControlAppearance.Primary, Width = 76, Margin = new Thickness(0, 0, 8, 0) };
        saveBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.Yes); prompt.Close(); };

        var discardBtn = new Wpf.Ui.Controls.Button { Content = "不儲存", Width = 76, Margin = new Thickness(0, 0, 8, 0) };
        discardBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.No); prompt.Close(); };

        var cancelBtn = new Wpf.Ui.Controls.Button { Content = "取消", IsCancel = true, Width = 76 };
        cancelBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.Cancel); prompt.Close(); };

        buttons.Children.Add(saveBtn);
        buttons.Children.Add(discardBtn);
        buttons.Children.Add(cancelBtn);
        root.Children.Add(buttons);

        prompt.Content = root;
        return prompt;
    }
}
