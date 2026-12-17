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

    internal SavedConnection? GetSaved(string url)
    {
        var norm = Normalize(url);
        if (norm == null) return null;
        return _store.Load().Connections.Find(c => c.Url == norm);
    }

    internal void UpdateLocalApiSettings(string url, string exePath, bool allowUiLaunch, bool isConfirmed)
    {
        var norm = Normalize(url);
        if (norm == null) return;
        _store.Update(data =>
        {
            var idx = data.Connections.FindIndex(c => c.Url == norm);
            if (idx < 0) return;
            var old = data.Connections[idx];
            data.Connections[idx] = old with
            {
                LocalApiExePath = exePath.Trim(),
                AllowUiLaunch = allowUiLaunch,
                IsExePathConfirmed = isConfirmed
            };
        });
        NotifyLocalApiSettingsChanged(norm);
    }

    internal void PrefillLocalApiExePath(string url, string exePath)
    {
        var norm = Normalize(url);
        if (norm == null || string.IsNullOrWhiteSpace(exePath) || !LocalApiUrlHelper.IsLoopbackAddress(norm)) return;
        bool updated = false;
        _store.Update(data =>
        {
            var idx = data.Connections.FindIndex(c => c.Url == norm);
            if (idx < 0) return;
            var old = data.Connections[idx];
            if (!string.IsNullOrWhiteSpace(old.LocalApiExePath)) return;
            data.Connections[idx] = old with
            {
                LocalApiExePath = exePath.Trim(),
                IsExePathConfirmed = false
            };
            updated = true;
        });
        if (updated) NotifyLocalApiSettingsChanged(norm);
    }

    private void NotifyLocalApiSettingsChanged(string normalizedUrl)
    {
        if (_open.TryGetValue(normalizedUrl, out var window)
            && window.DataContext is ViewModels.MainViewModel vm)
        {
            vm.ReloadLocalApiSettings();
        }
    }

    private void Remember(SchedulerApiService api, bool opened)
    {
        _store.Update(data =>
        {
            var old = data.Connections.Find(c => c.Url == api.BaseUrl);
            if (!opened && old == null) return;
            data.Connections.RemoveAll(c => c.Url == api.BaseUrl);
            var prefillPath = !string.IsNullOrWhiteSpace(old?.LocalApiExePath)
                ? old.LocalApiExePath
                : (LocalApiUrlHelper.IsLoopbackAddress(api.BaseUrl) ? (api.ReportedExecutablePath ?? "") : "");
            data.Connections.Add(new SavedConnection(
                api.BaseUrl,
                api.Instance?.EffectiveDisplayName ?? "",
                api.Instance?.AccentColor ?? "",
                opened ? DateTime.UtcNow : old!.LastUsedUtc,
                prefillPath,
                old?.AllowUiLaunch,
                old?.IsExePathConfirmed ?? false));
        });
    }

    private void UpdateTitles()
    {
        var endpoints = _open.Values.Select(w => w.Connection)
            .Select(api => (Api: api, Address: new Uri(api.BaseUrl)));
        foreach (var group in endpoints.GroupBy(e => e.Api.Instance?.EffectiveDisplayName, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var (api, address) in group)
            {
                var suffix = "";
                if (group.Key != null && group.Count() > 1)
                {
                    var samePort = group.Where(e => e.Address.Port == address.Port).ToList();
                    suffix = samePort.Count == 1 ? $" · :{address.Port}"
                        : samePort.Count(e => e.Address.Host == address.Host) == 1 ? $" · {address.Host}:{address.Port}"
                        : $" · {address.GetLeftPart(UriPartial.Path)}";
                }
                api.SetTitleSuffix(suffix);
            }
        }
    }

    // A connection handed over by another process opens offset from the window in use, like the connection menu.
    internal MainWindow OpenForwarded(string url) =>
        Open(url, _open.Values.FirstOrDefault(w => w.IsActive) ?? _open.Values.LastOrDefault());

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
        UpdateTitles();
        void Cache()
        {
            Remember(api, false);
            UpdateTitles();
        }
        api.InstanceChanged += Cache;
        window.Closed += (_, _) =>
        {
            api.InstanceChanged -= Cache;
            _open.Remove(url);
            UpdateTitles();
            if (_open.Count == 0) LastClosed?.Invoke();
            else if (Application.Current.MainWindow == window) Application.Current.MainWindow = _open.Values.First();
        };
        window.Show();
        return window;
    }
}
