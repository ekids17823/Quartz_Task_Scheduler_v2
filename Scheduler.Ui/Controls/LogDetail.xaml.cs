using System.Windows;
using System.Windows.Controls;
using Scheduler.Core.Constants;
using Scheduler.Ui.ViewModels;

namespace Scheduler.Ui.Controls;

public partial class LogDetail : UserControl
{
    private int? _lastId;
    private double _restoreOffset;

    public LogDetail() => InitializeComponent();

    public static readonly DependencyProperty StdOutProperty = DependencyProperty.Register(
        nameof(StdOut), typeof(string), typeof(LogDetail), new PropertyMetadata("", OutputChanged));
    public static readonly DependencyProperty StdErrProperty = DependencyProperty.Register(
        nameof(StdErr), typeof(string), typeof(LogDetail), new PropertyMetadata("", OutputChanged));

    public string StdOut { get => (string)GetValue(StdOutProperty); set => SetValue(StdOutProperty, value); }
    public string StdErr { get => (string)GetValue(StdErrProperty); set => SetValue(StdErrProperty, value); }

    public event RoutedEventHandler? CopyRequested;
    private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, e);

    private static void OutputChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (LogDetail)sender;
        if (view._restoreOffset > 0 && e.NewValue is string { Length: > 0 })
        {
            view.OutputScroll.ScrollToVerticalOffset(view._restoreOffset);
            view._restoreOffset = 0;
        }
        view.StandardOutput.Visibility = string.IsNullOrEmpty(view.StdOut) ? Visibility.Collapsed : Visibility.Visible;
        view.ErrorOutput.Visibility = string.IsNullOrEmpty(view.StdErr) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EntryChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var entry = e.NewValue switch
        {
            JobLogEntryViewModel job => job.Original,
            CrossJobLogEntryViewModel query => query.Original,
            _ => null
        };
        Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        var failed = entry?.EventId is SchedulerEventIds.ActionFailed or SchedulerEventIds.ActionStopped;
        CopyButton.IsEnabled = entry != null;
        Grid.SetRow(ErrorOutput, failed ? 0 : 2);
        Grid.SetRow(StandardOutput, failed ? 2 : 0);
        Summary.Text = string.Empty;
        if (failed && entry != null)
        {
            var code = entry.ExitCode is int exit ? $" · 結束碼 {exit}" : "";
            var duration = entry.RunTimeMs >= 1000 ? $"{entry.RunTimeMs / 1000.0:0.##} 秒" : $"{entry.RunTimeMs} 毫秒";
            Summary.Text = $"{SchedulerEventDescriptions.GetTitle(entry.EventId)}{code} · {duration}";
        }
        // Rebinding the grid can briefly clear selection before the same ID returns.
        if (entry == null)
        {
            _restoreOffset = OutputScroll.VerticalOffset;
            return;
        }
        if (_lastId != entry.Id || entry.Id == 0)
        {
            _restoreOffset = 0;
            OutputScroll.ScrollToTop();
        }
        else
        {
            _restoreOffset = Math.Max(_restoreOffset, OutputScroll.VerticalOffset);
            OutputScroll.ScrollToVerticalOffset(_restoreOffset);
        }
        _lastId = entry.Id;
    }
}
