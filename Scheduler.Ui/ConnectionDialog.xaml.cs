using System.Windows;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui;

public partial class ConnectionDialog : Window
{
    private readonly ConnectionWindows _connections;
    internal string? Url { get; private set; }
    internal InstanceInfo? Verified { get; private set; }

    internal ConnectionDialog(MainWindow source, ConnectionWindows connections, bool manage)
    {
        InitializeComponent();
        _connections = connections;
        source.Connection.TrackWindow(this, manage ? "管理連線" : "新增連線");
        if (manage)
        {
            AddPanel.Visibility = Connect.Visibility = Visibility.Collapsed;
            Cancel.Content = "關閉";
            Remove.IsEnabled = false;
            Saved.SelectionChanged += (_, _) => Remove.IsEnabled = Saved.SelectedItem is SavedConnection;
            Saved.ItemsSource = connections.List();
        }
        else
        {
            Saved.Visibility = Remove.Visibility = Visibility.Collapsed;
            Loaded += (_, _) => Address.Focus();
            Address.TextChanged += (_, _) =>
            {
                if (_invalidAddress && ConnectionWindows.Normalize(Address.Text) != null)
                {
                    _invalidAddress = false;
                    ErrorText.Text = string.Empty;
                }
            };
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not SavedConnection current) return;
        _connections.Remove(current.Url);
        Saved.ItemsSource = _connections.List();
        Saved.SelectedIndex = -1;
        if (Saved.HasItems) Saved.Focus();
        else Cancel.Focus();
    }

    private bool _invalidAddress;

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        Url = ConnectionWindows.Normalize(Address.Text);
        _invalidAddress = Url == null;
        if (Url == null)
        {
            ErrorText.Text = "請輸入 HTTP 或 HTTPS 網址。";
            return;
        }
        ErrorText.Text = string.Empty;
        Address.IsEnabled = Connect.IsEnabled = false;
        try
        {
            using var api = new SchedulerApiService(Url);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var health = await api.CheckHealthAsync(timeout.Token);
            if (health.ProcessId <= 0) throw new InvalidOperationException("無法取得 API 狀態。");
            await api.RefreshInstanceAsync();
            Verified = api.Instance;
            if (IsLoaded) DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = $"連線失敗：{ex.Message}"; }
        finally { Address.IsEnabled = Connect.IsEnabled = true; }
    }
}
