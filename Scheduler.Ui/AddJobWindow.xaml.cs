using System;
using System.ComponentModel;
using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class AddJobWindow : FluentWindow
{
    private readonly UiSettingsStore _settingsStore;
    private bool _allowDiscardClose;
    private bool _isPromptingOrSavingClose;
    internal Func<Window, System.Windows.MessageBoxResult>? SaveChangesPromptHandler { get; set; }

    internal void MarkSavedAndClosing() => _allowDiscardClose = true;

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
        Close();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void HistoryClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowDiscardClose || DialogResult == true || (!IsLoaded && !IsVisible))
        {
            base.OnClosing(e);
            return;
        }

        if (DataContext is AddJobViewModel vm && vm.HasUnsavedChanges)
        {
            if (_isPromptingOrSavingClose)
            {
                e.Cancel = true;
                return;
            }

            _isPromptingOrSavingClose = true;
            var choice = (SaveChangesPromptHandler ?? PromptSaveChanges)(this);
            if (choice == System.Windows.MessageBoxResult.Cancel)
            {
                _isPromptingOrSavingClose = false;
                e.Cancel = true;
                return;
            }

            if (choice == System.Windows.MessageBoxResult.No)
            {
                _isPromptingOrSavingClose = false;
                _allowDiscardClose = true;
                base.OnClosing(e);
                return;
            }

            e.Cancel = true;
            _ = SaveAndCloseAfterPromptAsync(vm);
            return;
        }

        base.OnClosing(e);
    }

    private async System.Threading.Tasks.Task SaveAndCloseAfterPromptAsync(AddJobViewModel vm)
    {
        try
        {
            await System.Windows.Threading.Dispatcher.Yield();
            bool saved = await vm.TrySaveAsync(this);
            if (saved && IsLoaded)
            {
                _allowDiscardClose = true;
                Close();
            }
        }
        finally
        {
            _isPromptingOrSavingClose = false;
        }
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
            Width = 380,
            Height = 156,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        prompt.SetResourceReference(BackgroundProperty, "PanelBrush");
        prompt.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var text = new System.Windows.Controls.TextBlock
        {
            Text = "目前有尚未儲存的修改，請問要如何處理？",
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        root.Children.Add(text);

        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        System.Windows.Controls.Grid.SetRow(buttons, 1);

        var saveBtn = new Wpf.Ui.Controls.Button { Content = "儲存變更", Appearance = ControlAppearance.Primary, MinWidth = 92, Margin = new Thickness(0, 0, 8, 0) };
        saveBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.Yes); prompt.Close(); };

        var discardBtn = new Wpf.Ui.Controls.Button { Content = "捨棄變更", MinWidth = 92, Margin = new Thickness(0, 0, 8, 0) };
        discardBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.No); prompt.Close(); };

        var cancelBtn = new Wpf.Ui.Controls.Button { Content = "返回編輯", IsCancel = true, MinWidth = 92 };
        cancelBtn.Click += (_, _) => { complete(System.Windows.MessageBoxResult.Cancel); prompt.Close(); };

        buttons.Children.Add(saveBtn);
        buttons.Children.Add(discardBtn);
        buttons.Children.Add(cancelBtn);
        root.Children.Add(buttons);

        prompt.Content = root;
        return prompt;
    }
}
