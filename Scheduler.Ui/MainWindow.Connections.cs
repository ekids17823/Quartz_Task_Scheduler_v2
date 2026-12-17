using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using Scheduler.Core.Constants;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;

namespace Scheduler.Ui;

public partial class MainWindow
{
    internal SchedulerApiService Connection => ((MainViewModel)DataContext).ApiService;
    internal ConnectionWindows? Connections { get; init; }

    private void Connections_Click(object sender, RoutedEventArgs e)
    {
        if (Connections == null) return;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
        foreach (var saved in Connections.List())
        {
            var label = string.IsNullOrEmpty(saved.Name) ? saved.Url : $"{saved.Name}   {saved.Url}";
            var item = new MenuItem { Header = new TextBlock { Text = label } };
            if (InstanceColors.Palette.ContainsKey(saved.Color ?? ""))
                item.Icon = new Ellipse { Width = 12, Height = 12, Fill = InstanceVisuals.BrushFor(saved.Color!) };
            item.Click += (_, _) => Connections.Open(saved.Url, this);
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var add = new MenuItem { Header = "新增連線…" };
        add.Click += (_, _) =>
        {
            var dialog = new ConnectionDialog(this, Connections, false);
            if (dialog.ShowDialog() == true)
            {
                Connections.Open(dialog.Url!, this, dialog.Verified);
                if (!string.IsNullOrWhiteSpace(dialog.VerifiedExePath))
                {
                    Connections.PrefillLocalApiExePath(dialog.Url!, dialog.VerifiedExePath);
                }
            }
        };
        var manage = new MenuItem { Header = "管理連線…" };
        manage.Click += (_, _) => OpenManageConnectionsDialog();
        menu.Items.Add(add);
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    internal void OpenManageConnectionsDialog()
    {
        if (Connections == null) return;
        new ConnectionDialog(this, Connections, true).ShowDialog();
    }
}
