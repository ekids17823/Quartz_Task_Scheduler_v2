using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Quartz;
using Scheduler.Core.Helpers;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public sealed class TrayApplicationService : IHostedService, IDisposable
{
    private const int SwHide = 0;
    private const int SwShow = 5;
    private const uint MfByCommand = 0x00000000;
    private const uint ScClose = 0xF060;
    private const int StdInputHandle = -10;
    private const uint EnableQuickEditMode = 0x0040;
    private const uint EnableExtendedFlags = 0x0080;
    private const string DefaultInstanceTitle = "Quartz Task Scheduler API";
    private const int NotifyIconTextLimit = 127;

    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly IServer _server;
    private readonly InstanceStore _instances;
    private System.Windows.Forms.Timer? _refresh;
    private Core.Models.InstanceInfo? _shown;
    private int _shownSize;
    private string _consoleTitle = DefaultInstanceTitle;
    private readonly ISchedulerFactory _schedulerFactory;
    private readonly ILogger<TrayApplicationService> _logger;
    private readonly ShutdownReasonTracker? _shutdownReasonTracker;
    private readonly string _instanceDataDirectory;
    private readonly object _trayStateLock = new();
    private readonly TaskCompletionSource _trayStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _trayThread;
    private Control? _trayDispatcher;
    private NotifyIcon? _notifyIcon;
    private System.Drawing.Icon? _ownedTrayIcon;
    private ApplicationContext? _applicationContext;
    private string _instanceTitle = DefaultInstanceTitle;
    private bool _isExitRequested;
    private volatile bool _isTrayShutdownRequested;
    private CancellationTokenRegistration _applicationStartedRegistration;
    private CancellationTokenRegistration _applicationStoppingRegistration;

    public TrayApplicationService(
        IHostApplicationLifetime applicationLifetime,
        IServer server,
        InstanceStore instances,
        ISchedulerFactory schedulerFactory,
        ILogger<TrayApplicationService> logger,
        ShutdownReasonTracker? shutdownReasonTracker = null,
        ISchedulerDatabase? database = null)
    {
        _applicationLifetime = applicationLifetime;
        _server = server;
        _instances = instances;
        _schedulerFactory = schedulerFactory;
        _logger = logger;
        _shutdownReasonTracker = shutdownReasonTracker;
        _instanceDataDirectory = Path.GetDirectoryName(database?.DbPath) ?? AppContext.BaseDirectory;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // StopAsync for this service can run only after Quartz has finished waiting
        // for active jobs. Listen to ApplicationStopping as well so the tray icon is
        // removed as soon as shutdown begins, rather than after that potentially long wait.
        _applicationStoppingRegistration = _applicationLifetime.ApplicationStopping.Register(RequestTrayShutdown);

        _trayThread = new Thread(RunTrayApplication)
        {
            IsBackground = true,
            Name = "Scheduler API Tray"
        };
        _trayThread.SetApartmentState(ApartmentState.STA);
        _trayThread.Start();

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        RequestTrayShutdown();
        await _trayStopped.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        _applicationStartedRegistration.Dispose();
        _applicationStoppingRegistration.Dispose();
        RequestTrayShutdown();
    }

    private void RunTrayApplication()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var dispatcher = new Control();
            _ = dispatcher.Handle; // Create a handle used to marshal cleanup to this UI thread.
            var applicationContext = new ApplicationContext();
            var trayIcon = LoadTrayIcon(_logger, out var ownsTrayIcon);
            if (ownsTrayIcon)
            {
                _ownedTrayIcon = trayIcon;
            }
            var notifyIcon = new NotifyIcon
            {
                Icon = trayIcon,
                Text = DefaultInstanceTitle,
                Visible = true,
                ContextMenuStrip = CreateContextMenu()
            };
            notifyIcon.DoubleClick += (_, _) => ToggleConsoleWindow();

            lock (_trayStateLock)
            {
                _trayDispatcher = dispatcher;
                _applicationContext = applicationContext;
                _notifyIcon = notifyIcon;
            }

            HideConsoleWindow();

            _applicationStartedRegistration = _applicationLifetime.ApplicationStarted.Register(
                () => RunOnTrayThread(UpdateStartedDisplay));

            if (_isTrayShutdownRequested)
            {
                DisposeTrayIconOnTrayThread();
            }
            else
            {
                Application.Run(applicationContext);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "通知區域服務發生未預期錯誤。");
        }
        finally
        {
            DisposeTrayIconOnTrayThread();

            lock (_trayStateLock)
            {
                _trayDispatcher?.Dispose();
                _trayDispatcher = null;
            }

            _trayStopped.TrySetResult();
        }
    }

    private void UpdateStartedDisplay()
    {
        if (_notifyIcon is not { } icon)
        {
            return;
        }

        RefreshInstance();
        _refresh = new System.Windows.Forms.Timer { Interval = 750 };
        _refresh.Tick += (_, _) => RefreshInstance();
        _refresh.Start();

        icon.BalloonTipTitle = _instanceTitle;
        icon.BalloonTipText = "API 已在背景執行。可從通知區域顯示、隱藏主控台或結束服務。";
        icon.BalloonTipIcon = ToolTipIcon.Info;
        icon.ShowBalloonTip(3000);
    }

    private void RefreshInstance()
    {
        if (_notifyIcon is not { } icon) return;
        var current = _instances.Current;
        int size = TraySize(GetDpiForSystem());
        if (_shown == current && _shownSize == size) return;
        var addresses = _server.Features.Get<IServerAddressesFeature>()?.Addresses;
        var name = current.EffectiveDisplayName;
        (_instanceTitle, _consoleTitle) = Titles(addresses ?? Array.Empty<string>(), name);
        icon.Text = _instanceTitle;
        icon.ContextMenuStrip!.Items[0].Text = _instanceTitle;
        if (GetConsoleWindow() != IntPtr.Zero) SetConsoleTitle(_consoleTitle);
        if (_shown?.AccentColor != current.AccentColor || size != _shownSize)
        {
            var replacement = CreateIcon(size, current.AccentColor);
            icon.Icon = replacement;
            _ownedTrayIcon?.Dispose();
            _ownedTrayIcon = replacement;
        }
        _shown = current;
        _shownSize = size;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    public static int TraySize(uint dpi) => dpi switch
    {
        < 108 => 16, < 132 => 20, < 168 => 24, _ => 32
    };

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    public static System.Drawing.Icon CreateIcon(int size, string color)
    {
        using var bitmap = ClockIcon.Draw(size, color);
        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = System.Drawing.Icon.FromHandle(handle);
            return (System.Drawing.Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    public static (string Tooltip, string ConsoleTitle) Titles(IEnumerable<string> addresses, string name)
    {
        var port = Uri.TryCreate(addresses.FirstOrDefault(), UriKind.Absolute, out var address) && address.Port > 0
            ? $" :{address.Port}" : "";
        var suffix = port.Length > 0 ? " ·" + port : "";
        int length = Math.Min(name.Length, NotifyIconTextLimit - suffix.Length);
        if (length > 0 && char.IsHighSurrogate(name[length - 1])) length--;
        return (name[..length] + suffix, $"{name} — {DefaultInstanceTitle}{port}");
    }

    private ContextMenuStrip CreateContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(_instances.Current.EffectiveDisplayName) { Enabled = false, AutoToolTip = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("顯示主控台", null, (_, _) => ShowConsoleWindow());
        menu.Items.Add("隱藏主控台（縮小到通知區域）", null, (_, _) => HideConsoleWindow(showTip: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("結束 API", null, async (_, _) => await RequestExitAsync());
        return menu;
    }

    private async Task RequestExitAsync()
    {
        if (_isExitRequested)
        {
            return;
        }

        try
        {
            var scheduler = await _schedulerFactory.GetScheduler();
            var executingJobs = await scheduler.GetCurrentlyExecutingJobs();

            if (executingJobs.Count == 0 || ConfirmExitWhileJobsAreRunning(executingJobs))
            {
                if (!ConfirmAndHandleAutoRestartOnExit())
                {
                    return;
                }

                _isExitRequested = true;
                _shutdownReasonTracker?.SetReason("Tray 選單結束");
                DisposeTrayIconOnTrayThread();
                _applicationLifetime.StopApplication();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "無法檢查目前是否有排程執行中。");

            var result = MessageBox.Show(
                "無法確認目前是否有排程仍在執行。仍要結束 API 嗎？",
                "確認結束 API",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            if (result == DialogResult.Yes)
            {
                if (!ConfirmAndHandleAutoRestartOnExit())
                {
                    return;
                }

                _isExitRequested = true;
                _shutdownReasonTracker?.SetReason("Tray 選單結束");
                DisposeTrayIconOnTrayThread();
                _applicationLifetime.StopApplication();
            }
        }
    }

    private bool ConfirmAndHandleAutoRestartOnExit()
    {
        if (!IsStartupTaskRegisteredForCurrentExecutable())
        {
            return true;
        }

        var pauseBtn = new TaskDialogCommandLinkButton("結束並暫停自動復原", "本機工作階段內不再由每 5 分鐘巡檢自動重啟，直到重新登入或由 UI 手動啟動");
        var onceBtn = new TaskDialogCommandLinkButton("僅結束本次", "Windows 工作排程器將在 5 分鐘內自動重新拉起 API");
        var cancelBtn = TaskDialogButton.Cancel;

        var page = new TaskDialogPage
        {
            Caption = "確認結束 API",
            Heading = "偵測到已註冊自動啟動／每 5 分鐘巡檢任務",
            Text = "請選擇結束方式：",
            Icon = TaskDialogIcon.Information,
            Buttons = { pauseBtn, onceBtn, cancelBtn },
            DefaultButton = pauseBtn
        };

        var clicked = TaskDialog.ShowDialog(page);
        if (clicked == cancelBtn)
        {
            return false;
        }

        if (clicked == pauseBtn)
        {
            ManualStopFlagHelper.WriteFlag(_instanceDataDirectory);
        }

        return true;
    }

    private static bool IsStartupTaskRegisteredForCurrentExecutable()
    {
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe))
        {
            return false;
        }

        var candidateNames = new List<string> { StartupTaskNameHelper.BuildTaskName(currentExe) };
        candidateNames.AddRange(StartupTaskNameHelper.GetLegacyCandidateTaskNames(currentExe));

        foreach (var taskName in candidateNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var xml = ReadScheduledTaskXml(taskName);
            if (string.IsNullOrWhiteSpace(xml))
            {
                continue;
            }

            try
            {
                var doc = XDocument.Parse(xml.Trim());
                var commandText = doc.Descendants()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Command", StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim().Trim('"') ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(commandText)
                    && string.Equals(Path.GetFullPath(commandText), Path.GetFullPath(currentExe), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    private static string? ReadScheduledTaskXml(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/Query");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(@"\" + taskName);
            psi.ArgumentList.Add("/XML");

            using var proc = Process.Start(psi);
            if (proc == null) return null;
            proc.BeginErrorReadLine();
            string xml = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return proc.ExitCode == 0 ? xml : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool ConfirmExitWhileJobsAreRunning(IReadOnlyCollection<IJobExecutionContext> executingJobs)
    {
        var jobNames = executingJobs
            .Select(x => $"{x.JobDetail.Key.Group}/{x.JobDetail.Key.Name}")
            .Distinct()
            .Take(5)
            .ToList();
        var extraJobCount = executingJobs
            .Select(x => x.JobDetail.Key)
            .Distinct()
            .Count() - jobNames.Count;
        var jobList = string.Join(Environment.NewLine, jobNames.Select(name => $"  {name}"));
        var remainingText = extraJobCount > 0
            ? $"{Environment.NewLine}  另有 {extraJobCount} 個排程"
            : string.Empty;

        var result = MessageBox.Show(
            $"目前有 {executingJobs.Count} 個排程執行個體仍在執行：{Environment.NewLine}{jobList}{remainingText}{Environment.NewLine}{Environment.NewLine}確認後 API 會停止接受新的操作，並等待目前執行中的排程結束後退出。是否繼續？",
            "確認結束 API",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        return result == DialogResult.Yes;
    }

    private void RequestTrayShutdown()
    {
        _isTrayShutdownRequested = true;
        RunOnTrayThread(DisposeTrayIconOnTrayThread);
    }

    private void RunOnTrayThread(Action action)
    {
        Control? dispatcher;
        lock (_trayStateLock)
        {
            dispatcher = _trayDispatcher;
        }

        if (dispatcher is null || dispatcher.IsDisposed)
        {
            return;
        }

        try
        {
            if (dispatcher.InvokeRequired)
            {
                dispatcher.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "通知區域執行緒已結束，無須再次清理。");
        }
    }

    private void DisposeTrayIconOnTrayThread()
    {
        try
        {
            var notifyIcon = _notifyIcon;
            _notifyIcon = null;
            _refresh?.Dispose();
            _refresh = null;

            if (notifyIcon is not null)
            {
                // Setting Visible to false sends NIM_DELETE immediately; relying on
                // finalization alone can leave a stale Explorer notification icon.
                notifyIcon.Visible = false;
                notifyIcon.ContextMenuStrip?.Dispose();
                notifyIcon.Dispose();
            }

            _ownedTrayIcon?.Dispose();
            _ownedTrayIcon = null;

            var applicationContext = _applicationContext;
            _applicationContext = null;
            applicationContext?.ExitThread();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "清理通知區域圖示時發生錯誤。");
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

    private void ShowConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle == IntPtr.Zero && AllocConsole())
        {
            DisableConsoleQuickEditStatic(_logger);
            TrayConsoleOutput.Initialize();
            handle = GetConsoleWindow();
            Console.WriteLine($"[{DateTime.Now:yyyy/MM/dd HH:mm:ss}] Quartz Task Scheduler API is running.");
            Console.WriteLine("請使用通知區域選單隱藏主控台（縮小到通知區域）或結束 API。主控台右上角關閉鈕已停用，避免誤關服務。");
        }

        if (handle != IntPtr.Zero)
        {
            SetConsoleTitle(_consoleTitle);
            DisableConsoleCloseButton(handle);
            ShowWindow(handle, SwShow);
            SetForegroundWindow(handle);
        }
    }

    public static System.Drawing.Icon LoadTrayIcon(ILogger? logger = null)
    {
        return LoadTrayIcon(logger, out _);
    }

    public static System.Drawing.Icon LoadTrayIcon(ILogger? logger, out bool ownsIcon)
    {
        const string resourceName = "Scheduler.Api.Assets.scheduler-api.ico";
        try
        {
            using var stream = typeof(TrayApplicationService).Assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                ownsIcon = true;
                return new System.Drawing.Icon(stream);
            }

            logger?.LogWarning("找不到嵌入圖示資源 {ResourceName}，改用系統預設圖示。", resourceName);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "載入通知區域圖示資源 {ResourceName} 失敗，改用系統預設圖示。", resourceName);
        }

        ownsIcon = false;
        return System.Drawing.SystemIcons.Application;
    }

    private void DisableConsoleQuickEdit(ILogger logger) => DisableConsoleQuickEditStatic(logger);

    private static void DisableConsoleQuickEditStatic(ILogger logger)
    {
        try
        {
            var stdInput = GetStdHandle(StdInputHandle);
            if (stdInput == IntPtr.Zero || stdInput == new IntPtr(-1))
            {
                logger.LogWarning("無法取得主控台標準輸入控制代碼，略過停用 QuickEdit。");
                return;
            }

            if (!GetConsoleMode(stdInput, out uint mode))
            {
                logger.LogWarning("無法讀取主控台模式，略過停用 QuickEdit。");
                return;
            }

            uint updatedMode = (mode & ~EnableQuickEditMode) | EnableExtendedFlags;
            if (!SetConsoleMode(stdInput, updatedMode))
            {
                logger.LogWarning("設定主控台停用 QuickEdit 失敗。");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "停用主控台 QuickEdit 模式時發生錯誤。");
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
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetConsoleTitle(string title);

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
