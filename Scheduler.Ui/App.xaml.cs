using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Scheduler.Ui.Services;

namespace Scheduler.Ui;

public partial class App : Application
{
    public SchedulerApiService ApiService { get; } = new();

    public App() => WindowPlacementHelper.Register();

    public static SchedulerApiService GetSharedApiService()
    {
        return (Current as App)?.ApiService ?? new SchedulerApiService();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            RecordUnhandledException("StartupFailed", ex);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ApiService.Dispose();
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
