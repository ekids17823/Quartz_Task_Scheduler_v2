using System.Windows;
using System.Windows.Media;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;

namespace Scheduler.Ui.Services;

internal sealed class ConnectionWindows
{
    private readonly Dictionary<string, MainWindow> _open = new();
    private readonly UiSettingsStore _store;
    internal string DefaultUrl { get; }
    internal event Action? LastClosed;

    internal ConnectionWindows(UiSettingsStore store)
    {
        _store = store;
        using var configured = new SchedulerApiService();
        DefaultUrl = Normalize(configured.BaseUrl) ?? configured.BaseUrl;
    }

    internal static string? Normalize(string? input)
    {
        if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Query != "" || uri.Fragment != "") return null;
        return uri.AbsoluteUri.TrimEnd('/') + "/";
    }

    internal static string? FromArguments(string[] args)
    {
        int i = Array.IndexOf(args, "--api");
        return i >= 0 && i + 1 < args.Length ? Normalize(args[i + 1]) : null;
    }

    internal List<SavedConnection> List() => _store.Load().Connections.OrderByDescending(c => c.LastUsedUtc).ToList();

    internal void Remove(string url) => _store.Update(data => data.Connections.RemoveAll(c => c.Url == url));

    private void Remember(SchedulerApiService api, bool opened)
    {
        _store.Update(data =>
        {
            var old = data.Connections.Find(c => c.Url == api.BaseUrl);
            if (!opened && old == null) return;
            data.Connections.RemoveAll(c => c.Url == api.BaseUrl);
            data.Connections.Add(new SavedConnection(api.BaseUrl, api.Instance?.EffectiveDisplayName ?? "",
                api.Instance?.AccentColor ?? "", opened ? DateTime.UtcNow : old!.LastUsedUtc));
        });
    }

    internal MainWindow Open(string url, MainWindow? source = null, InstanceInfo? verified = null)
    {
        url = Normalize(url) ?? throw new ArgumentException("網址格式不正確。");
        if (_open.TryGetValue(url, out var existing))
        {
            if (verified != null) existing.Connection.SetInstance(verified);
            Remember(existing.Connection, true);
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }

        var api = new SchedulerApiService(url) { IsDefaultConnection = url == DefaultUrl };
        var saved = List().Find(c => c.Url == url);
        if (verified != null) api.SetInstance(verified);
        else if (saved != null && !string.IsNullOrWhiteSpace(saved.Name) && InstanceColors.Palette.ContainsKey(saved.Color ?? ""))
            api.SetInstance(new InstanceInfo(Guid.Empty, "", saved.Color!, saved.Name));

        var window = new MainWindow(_store, api) { Connections = this };
        if (source != null)
        {
            var scale = VisualTreeHelper.GetDpi(source);
            window.WindowState = WindowState.Normal;
            window.Left = source.Left + 30 / scale.DpiScaleX;
            window.Top = source.Top + 30 / scale.DpiScaleY;
        }

        _open.Add(url, window);
        Remember(api, true);
        void Cache() => Remember(api, false);
        api.InstanceChanged += Cache;
        window.Closed += (_, _) =>
        {
            api.InstanceChanged -= Cache;
            _open.Remove(url);
            if (_open.Count == 0) LastClosed?.Invoke();
            else if (Application.Current.MainWindow == window) Application.Current.MainWindow = _open.Values.First();
        };
        window.Show();
        return window;
    }
}
