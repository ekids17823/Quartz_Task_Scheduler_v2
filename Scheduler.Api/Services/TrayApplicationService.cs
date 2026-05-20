using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Scheduler.Api.Services;

public sealed class TrayApplicationService : IHostedService, IDisposable
{
    private const int SwHide = 0;
    private const int SwShow = 5;

    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly IConfiguration _configuration;
    private Thread? _trayThread;
    private NotifyIcon? _notifyIcon;
    private ApplicationContext? _applicationContext;

    public TrayApplicationService(IHostApplicationLifetime applicationLifetime, IConfiguration configuration)
    {
        _applicationLifetime = applicationLifetime;
        _configuration = configuration;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _trayThread = new Thread(RunTrayApplication)
        {
            IsBackground = true,
            Name = "Scheduler API Tray"
        };
        _trayThread.SetApartmentState(ApartmentState.STA);
        _trayThread.Start();

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        DisposeTrayIcon();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeTrayIcon();
    }

    private void RunTrayApplication()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        _applicationContext = new ApplicationContext();
        _notifyIcon = new NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "Quartz Task Scheduler API",
            Visible = true,
            ContextMenuStrip = CreateContextMenu()
        };
        _notifyIcon.DoubleClick += (_, _) => OpenApiPage();

        HideConsoleWindow();

        _applicationLifetime.ApplicationStarted.Register(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                3000,
                "Quartz Task Scheduler API",
                "API 已在背景執行。可從通知區域開啟或結束服務。",
                ToolTipIcon.Info);
        });

        Application.Run(_applicationContext);
    }

    private ContextMenuStrip CreateContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("開啟 API", null, (_, _) => OpenApiPage());
        menu.Items.Add("顯示主控台", null, (_, _) => ShowConsoleWindow());
        menu.Items.Add("縮小到通知區域", null, (_, _) => HideConsoleWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("結束 API", null, (_, _) => _applicationLifetime.StopApplication());
        return menu;
    }

    private void OpenApiPage()
    {
        var url = _configuration["Tray:OpenUrl"] ?? "http://localhost:5196/swagger";
        Process.Start(new ProcessStartInfo(url)
        {
            UseShellExecute = true
        });
    }

    private void DisposeTrayIcon()
    {
        if (_notifyIcon == null && _applicationContext == null)
        {
            return;
        }

        try
        {
            _notifyIcon?.Dispose();
            _notifyIcon = null;
            _applicationContext?.ExitThread();
            _applicationContext = null;
        }
        catch
        {
            // Tray cleanup is best-effort during host shutdown.
        }
    }

    private static void HideConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle != IntPtr.Zero)
        {
            ShowWindow(handle, SwHide);
        }
    }

    private static void ShowConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle != IntPtr.Zero)
        {
            ShowWindow(handle, SwShow);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
