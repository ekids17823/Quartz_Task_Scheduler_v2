using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Scheduler.Ui.Services;
using Wpf.Ui.Appearance;

namespace Scheduler.Ui;

public partial class App : Application
{
    internal ConnectionWindows Connections { get; } = new(UiSettingsStore.Default);
    public App() => WindowPlacementHelper.Register();

    private ResourceDictionary? _palette;

    internal void ApplyTheme(ApplicationTheme theme)
    {
        ApplicationThemeManager.Apply(theme);
        var name = theme switch
        {
            ApplicationTheme.HighContrast => "HighContrast",
            ApplicationTheme.Dark => "Dark",
            _ => "Light"
        };
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Scheduler.Ui;component/Themes/{name}.xaml")
        };
        var dictionaries = Resources.MergedDictionaries;
        if (_palette == null)
            dictionaries.Add(palette);
        else
            dictionaries[dictionaries.IndexOf(_palette)] = palette;
        _palette = palette;

        // Native backdrops do not follow DynamicResource changes; disable Mica in High Contrast.
        foreach (var window in Windows.OfType<Wpf.Ui.Controls.FluentWindow>().Where(w => w.IsLoaded))
        {
            WindowPlacementHelper.ApplyBackdropForTheme(window, theme);
        }
    }

    private static ApplicationTheme ReadSystemTheme()
    {
        if (SystemParameters.HighContrast)
            return ApplicationTheme.HighContrast;

        try
        {
            // Windows can use different modes for the shell and applications.
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0 ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ApplicationTheme.Light;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // SystemEvents can notify on a background thread, several times per change.
        Dispatcher.InvokeAsync(() => SyncSystemTheme(ReadSystemTheme()));
    }

    internal void SyncSystemTheme(ApplicationTheme theme)
    {
        if (_palette == null || ApplicationThemeManager.GetAppTheme() != theme)
            ApplyTheme(theme);
    }

    private UiHandoff? _handoff;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var address = ConnectionWindows.FromArguments(e.Args) ?? Connections.DefaultUrl;
            _handoff = new UiHandoff();
            if (!_handoff.IsPrimary)
            {
                if (await _handoff.ForwardAsync(address))
                {
                    Shutdown();
                    return;
                }
                // The last window may have closed during handoff. Take over if the name is free.
                _handoff.Dispose();
                _handoff = new UiHandoff();
            }

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SyncSystemTheme(ReadSystemTheme());
            Connections.LastClosed += () =>
            {
                _handoff.Dispose();
                Shutdown();
            };
            Connections.Open(address);
            if (_handoff.IsPrimary) _handoff.Listen(Dispatcher, url => Connections.OpenForwarded(url));
        }
        catch (Exception ex)
        {
            RecordUnhandledException("StartupFailed", ex);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _handoff?.Dispose();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        RecordUnhandledException("DispatcherUnhandledException", e.Exception);
        if (MainWindow == null || !MainWindow.IsLoaded)
        {
            e.Handled = true;
            Shutdown(1);
            return;
        }

        MessageBox.Show($"操作失敗: {e.Exception.Message}", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        RecordUnhandledException("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    public static void RecordUnhandledException(string source, Exception exception, string? directoryOverride = null)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(directoryOverride)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuartzTaskScheduler",
                    "logs",
                    "connections")
                : directoryOverride;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"ui-unhandled-{DateTime.Now:yyyyMMdd}.jsonl");
            var payload = JsonSerializer.Serialize(new
            {
                Event = source,
                LoggedAtUtc = DateTime.UtcNow,
                Message = exception.Message,
                Detail = exception.ToString()
            });
            File.AppendAllText(path, payload + Environment.NewLine);
        }
        catch
        {
        }
    }
}
