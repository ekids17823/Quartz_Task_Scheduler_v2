using System.Windows;
using System.Windows.Threading;
using Scheduler.Ui.ViewModels;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class EditTriggerWindow : FluentWindow
{
    public EditTriggerViewModel ViewModel { get; }

    public EditTriggerWindow(EditTriggerViewModel viewModel)
    {
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = ViewModel;
        ViewModel.PreviewReady += ShowPreview;
        ViewModel.InvalidField += FocusInvalidField;
        Closed += (_, _) =>
        {
            ViewModel.PreviewReady -= ShowPreview;
            ViewModel.InvalidField -= FocusInvalidField;
        };
        ViewModel.ApiService.TrackWindow(this, Title);
    }

    private void ShowPreview()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible) return;
            System.Windows.Input.FocusManager.SetFocusedElement(this, PreviewButton);
            PreviewButton.Focus();
            PreviewList.UpdateLayout();
            if (PreviewList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first)
                first.BringIntoView();
        }, DispatcherPriority.ContextIdle);
    }

    private void FocusInvalidField(string field)
    {
        FrameworkElement target = field switch
        {
            nameof(ViewModel.StartupDelaySeconds) => StartupDelaySecondsBox,
            nameof(ViewModel.IntervalValue) => IntervalValueBox,
            nameof(ViewModel.DailyInterval) => DailyIntervalBox,
            nameof(ViewModel.WeeklyInterval) => WeeklyIntervalBox,
            nameof(ViewModel.WeekSun) => SundayBox,
            nameof(ViewModel.MonthsList) => MonthsPopupToggle,
            nameof(ViewModel.MonthDaysList) => DaysPopupToggle,
            nameof(ViewModel.RepeatInterval) => RepeatIntervalBox,
            nameof(ViewModel.RepeatDuration) => RepeatDurationBox,
            nameof(ViewModel.StartAtDate) => StartDatePicker,
            nameof(ViewModel.StartAtTimeString) => StartTimePicker.TimeTextBox,
            nameof(ViewModel.EndAtTimeString) => EndTimePicker.TimeTextBox,
            _ => EndDatePicker
        };
        if (!target.IsVisible)
        {
            ViewModel.RevealAdvancedSettings();
            UpdateLayout();
        }
        target.Focus();
        target.BringIntoView();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
