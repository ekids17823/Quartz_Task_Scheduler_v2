using System.Collections.Generic;
using Scheduler.Ui.Services;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class BatchResultWindow : FluentWindow
{
    public BatchResultWindow(string title, string summary, IReadOnlyList<string> details, SchedulerApiService? apiService = null)
    {
        InitializeComponent();
        Title = (apiService ?? App.GetSharedApiService()).FormatWindowTitle(title);
        SummaryText.Text = summary;
        ResultList.ItemsSource = details;
    }
}
