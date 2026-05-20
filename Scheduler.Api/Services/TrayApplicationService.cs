using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Scheduler.Api.Services;

public sealed class TrayApplicationService : IHostedService, IDisposable
{
    private const int SwHide = 0;
    private const int SwShow = 5;
    private const uint MfByCommand = 0x00000000;
    private const uint ScClose = 0xF060;

    private readonly IHostApplicationLifetime _applicationLifetime;
    private Thread? _trayThread;
    private NotifyIcon? _notifyIcon;
    private ApplicationContext? _applicationContext;

    public TrayApplicationService(IHostApplicationLifetime applicationLifetime)
    {
        _applicationLifetime = applicationLifetime;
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
        _notifyIcon.DoubleClick += (_, _) => ToggleConsoleWindow();

        HideConsoleWindow();

        _applicationLifetime.ApplicationStarted.Register(() =>
        {
            _notifyIcon?.ShowBalloonTip(
                3000,
                "Quartz Task Scheduler API",
                "API 已在背景執行。可從通知區域顯示、隱藏主控台或結束服務。",
                ToolTipIcon.Info);
        });

        Application.Run(_applicationContext);
    }

    private ContextMenuStrip CreateContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("顯示主控台", null, (_, _) => ShowConsoleWindow());
        menu.Items.Add("隱藏主控台（縮小到通知區域）", null, (_, _) => HideConsoleWindow(showTip: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("結束 API", null, (_, _) => _applicationLifetime.StopApplication());
        return menu;
    }

    private void DisposeTrayIcon()
    {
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

    private void HideConsoleWindow(bool showTip = false)
    {
        var handle = GetConsoleWindow();
        if (handle != IntPtr.Zero)
        {
            ShowWindow(handle, SwHide);
            if (showTip)
            {
                _notifyIcon?.ShowBalloonTip(
                    1500,
                    "Quartz Task Scheduler API",
                    "主控台已隱藏，API 仍在通知區域背景執行。",
                    ToolTipIcon.Info);
            }
        }
    }

    private void ToggleConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle != IntPtr.Zero && IsWindowVisible(handle))
        {
            HideConsoleWindow();
            return;
        }

        ShowConsoleWindow();
    }

    private static void ShowConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle == IntPtr.Zero && AllocConsole())
        {
            TrayConsoleOutput.Initialize();
            handle = GetConsoleWindow();
            Console.Title = "Quartz Task Scheduler API";
            Console.WriteLine($"[{DateTime.Now:yyyy/MM/dd HH:mm:ss}] Quartz Task Scheduler API is running.");
            Console.WriteLine("請使用通知區域選單隱藏主控台（縮小到通知區域）或結束 API。主控台右上角關閉鈕已停用，避免誤關服務。");
        }

        if (handle != IntPtr.Zero)
        {
            DisableConsoleCloseButton(handle);
            ShowWindow(handle, SwShow);
            SetForegroundWindow(handle);
        }
    }

    private static void DisableConsoleCloseButton(IntPtr handle)
    {
        var menu = GetSystemMenu(handle, false);
        if (menu != IntPtr.Zero)
        {
            DeleteMenu(menu, ScClose, MfByCommand);
            DrawMenuBar(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("user32.dll")]
    private static extern bool DeleteMenu(IntPtr hMenu, uint uPosition, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DrawMenuBar(IntPtr hWnd);
}
