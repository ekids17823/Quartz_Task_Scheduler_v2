using System.Collections.Generic;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class BatchResultWindow : FluentWindow
{
    public BatchResultWindow(string title, string summary, IReadOnlyList<string> details)
    {
        InitializeComponent();
        Title = title;
        SummaryText.Text = summary;
        ResultList.ItemsSource = details;
    }
}
