using System.Windows;
using System.Windows.Controls;
using Scheduler.Core.Constants;
using Scheduler.Ui.ViewModels;

namespace Scheduler.Ui.Controls;

public partial class LogDetail : UserControl
{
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
        Grid.SetRow(ErrorOutput, failed ? 1 : 3);
        Grid.SetRow(StandardOutput, failed ? 3 : 1);
        Summary.Text = string.Empty;
        if (failed && entry != null)
        {
            var code = entry.ExitCode is int exit ? $" · 結束碼 {exit}" : "";
            var duration = entry.RunTimeMs >= 1000 ? $"{entry.RunTimeMs / 1000.0:0.##} 秒" : $"{entry.RunTimeMs} 毫秒";
            Summary.Text = $"執行失敗{code} · {duration}";
        }
        (Parent as ScrollViewer)?.ScrollToTop();
    }
}
