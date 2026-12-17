using System.IO;
using System.Windows;
using Microsoft.Win32;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;

namespace Scheduler.Ui;

public partial class ConnectionDialog : Window
{
    private readonly ConnectionWindows _connections;
    private bool _suppressLocalSettingSync;
    internal string? Url { get; private set; }
    internal InstanceInfo? Verified { get; private set; }
    internal string? VerifiedExePath { get; private set; }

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
            Saved.SelectionChanged += (_, _) =>
            {
                Remove.IsEnabled = Saved.SelectedItem is SavedConnection;
                PopulateSelectedLocalSettings();
            };
            Saved.ItemsSource = connections.List();
        }
        else
        {
            Saved.Visibility = Remove.Visibility = Visibility.Collapsed;
            LocalLaunchPanel.Visibility = Visibility.Collapsed;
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

    private void PopulateSelectedLocalSettings()
    {
        if (Saved.SelectedItem is not SavedConnection current || !LocalApiUrlHelper.IsLoopbackAddress(current.Url))
        {
            LocalLaunchPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _suppressLocalSettingSync = true;
        try
        {
            LocalLaunchPanel.Visibility = Visibility.Visible;
            AllowUiLaunchCheckBox.IsChecked = current.CanLaunchFromUi;
            LocalExePathBox.Text = current.LocalApiExePath ?? string.Empty;
            UpdateLocalStatusText(current);
        }
        finally
        {
            _suppressLocalSettingSync = false;
        }
    }

    private void UpdateLocalStatusText(SavedConnection conn)
    {
        if (string.IsNullOrWhiteSpace(conn.LocalApiExePath))
        {
            LocalExeStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            LocalExeStatusText.Text = "尚未指定本機 API 執行檔路徑（可點選「瀏覽…」或首次連線後自動預填）。";
        }
        else if (!File.Exists(conn.LocalApiExePath))
        {
            LocalExeStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "ErrorTextBrush");
            LocalExeStatusText.Text = "⚠ 找不到指定的執行檔，請重新瀏覽確認路徑。";
        }
        else if (!conn.IsExePathConfirmed)
        {
            LocalExeStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            LocalExeStatusText.Text = "由本機 API 自動預填（尚未經使用者確認；點選「套用路徑」或啟動時將請您確認）。";
        }
        else
        {
            LocalExeStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
            LocalExeStatusText.Text = "✓ 已確認此本機 API 執行檔路徑。";
        }
    }

    private void AllowUiLaunch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressLocalSettingSync || Saved.SelectedItem is not SavedConnection current)
        {
            return;
        }

        var exePath = LocalExePathBox.Text?.Trim() ?? string.Empty;
        bool allow = AllowUiLaunchCheckBox.IsChecked == true;
        _connections.UpdateLocalApiSettings(current.Url, exePath, allow, current.IsExePathConfirmed);
        RefreshSavedListKeepingSelection(current.Url);
    }

    private void BrowseLocalExe_Click(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not SavedConnection current)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "選取 Scheduler.Api.exe",
            Filter = "Scheduler.Api.exe|Scheduler.Api.exe|執行檔 (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (!string.IsNullOrWhiteSpace(LocalExePathBox.Text))
        {
            try
            {
                var dir = Path.GetDirectoryName(LocalExePathBox.Text.Trim());
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    dialog.InitialDirectory = dir;
                }
            }
            catch
            {
            }
        }

        if (dialog.ShowDialog() == true)
        {
            LocalExePathBox.Text = dialog.FileName;
            SaveSelectedExePath(current, dialog.FileName);
        }
    }

    private void SaveLocalExe_Click(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not SavedConnection current)
        {
            return;
        }

        SaveSelectedExePath(current, LocalExePathBox.Text?.Trim() ?? string.Empty);
    }

    private void SaveSelectedExePath(SavedConnection current, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath) && !File.Exists(exePath))
        {
            LocalExeStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "ErrorTextBrush");
            LocalExeStatusText.Text = $"找不到檔案：{exePath}";
            return;
        }

        bool allow = AllowUiLaunchCheckBox.IsChecked == true;
        bool confirmed = !string.IsNullOrWhiteSpace(exePath);
        _connections.UpdateLocalApiSettings(current.Url, exePath, allow, confirmed);
        RefreshSavedListKeepingSelection(current.Url);
    }

    private void RefreshSavedListKeepingSelection(string url)
    {
        var items = _connections.List();
        Saved.ItemsSource = items;
        Saved.SelectedItem = items.Find(c => c.Url == url);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Saved.SelectedItem is not SavedConnection current) return;
        _connections.Remove(current.Url);
        Saved.ItemsSource = _connections.List();
        Saved.SelectedIndex = -1;
        LocalLaunchPanel.Visibility = Visibility.Collapsed;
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
            if (LocalApiUrlHelper.IsLoopbackAddress(Url))
            {
                try
                {
                    var status = await api.GetSystemStatusAsync(timeout.Token);
                    VerifiedExePath = status.ExecutablePath;
                }
                catch
                {
                }
            }
            Verified = api.Instance;
            if (IsLoaded) DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = $"連線失敗：{ex.Message}"; }
        finally { Address.IsEnabled = Connect.IsEnabled = true; }
    }
}
