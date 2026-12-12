using System.Collections.Generic;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
using Wpf.Ui.Controls;

namespace Scheduler.Ui;

public partial class BatchResultWindow : FluentWindow
{
    internal static IReadOnlyList<string> GroupDetails(IEnumerable<JobImportDetail> details)
    {
        var lines = new List<string>();
        var groups = details.GroupBy(d => (d.Action, d.Message))
            .OrderByDescending(g => g.Key.Action.EndsWith("失敗", StringComparison.Ordinal));
        foreach (var group in groups)
        {
            var (action, message) = group.Key;
            var reason = string.IsNullOrWhiteSpace(message) ? action : $"{action}（{message}）";
            bool shared = !action.EndsWith("失敗", StringComparison.Ordinal) && group.Count() > 1;
            bool first = true;
            foreach (var detail in group)
            {
                if (!shared)
                    lines.Add($"{detail.JobKey}：{reason}");
                else
                    lines.Add(first ? $"{reason}\n{detail.JobKey}" : detail.JobKey);
                first = false;
            }
        }
        return lines;
    }

    public BatchResultWindow(string title, string summary, IReadOnlyList<string> details, SchedulerApiService? apiService = null)
    {
        Services.WindowPlacementHelper.ReleaseThemeOnClose(this);
        InitializeComponent();
        (apiService ?? new SchedulerApiService()).TrackWindow(this, title);
        SummaryText.Text = summary;
        ResultList.ItemsSource = details;
    }
}
