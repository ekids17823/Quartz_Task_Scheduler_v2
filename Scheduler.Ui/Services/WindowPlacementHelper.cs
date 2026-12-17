using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Scheduler.Ui.Services;

public static class WindowPlacementHelper
{
    private const double WorkAreaFraction = 0.95;
    private const uint MonitorDefaultToNearest = 2;
    private const uint NoZOrderOrActivation = 0x0014;
    private static readonly DependencyProperty PlacedProperty =
        DependencyProperty.RegisterAttached("Placed", typeof(bool), typeof(WindowPlacementHelper));
    private static readonly DependencyProperty SavedBackdropProperty =
        DependencyProperty.RegisterAttached("SavedBackdrop", typeof(Wpf.Ui.Controls.WindowBackdropType?), typeof(WindowPlacementHelper));
    private static bool _registered;

    // WPF-UI 4.2 subscribes each FluentWindow to this static event in its constructor.
    // The handler is private. Remove only that window's delegate via the public event.
    private static readonly System.Reflection.MethodInfo? ThemeHandler =
        typeof(Wpf.Ui.Controls.FluentWindow).GetMethod("<.ctor>b__15_0",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

    internal static void ReleaseThemeOnClose(Wpf.Ui.Controls.FluentWindow window)
    {
        if (ThemeHandler == null) return;
        var handler = ThemeHandler.CreateDelegate<Wpf.Ui.Appearance.ThemeChangedEvent>(window);
        window.Closed += (_, _) => Wpf.Ui.Appearance.ApplicationThemeManager.Changed -= handler;
    }

    internal static void Register()
    {
        if (_registered)
        {
            return;
        }

        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnWindowLoaded));
        _registered = true;
    }

    public static Rect ResolvePlacement(Rect? desiredBounds, IReadOnlyList<Rect> monitorWorkAreas, Rect primaryWorkArea)
    {
        var desired = desiredBounds ?? new Rect(0, 0, 1600, 900);
        if (desiredBounds.HasValue && desired.Width >= 300 && desired.Height >= 200)
        {
            foreach (var area in monitorWorkAreas)
            {
                var visible = Rect.Intersect(desired, area);
                if (!visible.IsEmpty && visible.Width >= 120 && visible.Height >= 60
                    && desired.Top >= area.Top - 10 && desired.Top <= area.Bottom - 40)
                {
                    return FitToWorkArea(desired, area);
                }
            }
        }

        return FitToWorkArea(desired, primaryWorkArea, center: true);
    }

    internal static Rect FitToWorkArea(Rect desired, Rect workArea, bool center = false, Rect? ownerBounds = null)
    {
        double width = Math.Min(desired.Width, Math.Floor(workArea.Width * WorkAreaFraction));
        double height = Math.Min(desired.Height, Math.Floor(workArea.Height * WorkAreaFraction));
        var anchor = ownerBounds ?? workArea;
        double left = center ? Math.Round(anchor.Left + (anchor.Width - width) / 2) : desired.Left;
        double top = center ? Math.Round(anchor.Top + (anchor.Height - height) / 2) : desired.Top;

        return new Rect(Math.Clamp(left, workArea.Left, workArea.Right - width),
            Math.Clamp(top, workArea.Top, workArea.Bottom - height), width, height);
    }

    internal static Rect ApplyWorkArea(Window window, Rect currentBounds, Rect workArea, Rect? ownerBounds = null)
    {
        var fit = FitToWorkArea(currentBounds, workArea,
            window.WindowStartupLocation != WindowStartupLocation.Manual, ownerBounds);
        window.MinWidth = Math.Min(window.MinWidth, fit.Width);
        window.MinHeight = Math.Min(window.MinHeight, fit.Height);
        window.Width = fit.Width;
        window.Height = fit.Height;
        return fit;
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || e.OriginalSource != window || (bool)window.GetValue(PlacedProperty))
        {
            return;
        }

        window.SetValue(PlacedProperty, true);
        if (window is Wpf.Ui.Controls.FluentWindow fluentWindow
            && Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.HighContrast)
        {
            ApplyBackdropForTheme(fluentWindow, Wpf.Ui.Appearance.ApplicationTheme.HighContrast);
        }

        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        var owner = window.Owner ?? Application.Current.Windows.OfType<Window>()
            .LastOrDefault(candidate => candidate != window && candidate.IsVisible);
        var ownerHandle = owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        var monitor = MonitorFromWindow(ownerHandle == IntPtr.Zero ? handle : ownerHandle, MonitorDefaultToNearest);
        if (!TryGetWorkArea(monitor, out var physicalArea) || !GetWindowRect(handle, out var windowRect))
        {
            return;
        }

        double dpi = GetMonitorScale(monitor);
        var workArea = physicalArea.ToDips(dpi);
        Rect? anchor = ownerHandle != IntPtr.Zero && GetWindowRect(ownerHandle, out var ownerRect)
            ? ownerRect.ToDips(dpi)
            : null;
        var current = new Rect(windowRect.Left / dpi, windowRect.Top / dpi,
            window.ActualWidth, window.ActualHeight);
        var fit = ApplyWorkArea(window, current, workArea, anchor);
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Round(fit.Left * dpi), (int)Math.Round(fit.Top * dpi),
            (int)Math.Round(fit.Width * dpi), (int)Math.Round(fit.Height * dpi), NoZOrderOrActivation);
    }

    internal static void ApplyBackdropForTheme(
        Wpf.Ui.Controls.FluentWindow window,
        Wpf.Ui.Appearance.ApplicationTheme theme)
    {
        if (theme == Wpf.Ui.Appearance.ApplicationTheme.HighContrast)
        {
            if (window.WindowBackdropType != Wpf.Ui.Controls.WindowBackdropType.None)
            {
                if (window.GetValue(SavedBackdropProperty) is not Wpf.Ui.Controls.WindowBackdropType)
                {
                    window.SetValue(SavedBackdropProperty, window.WindowBackdropType);
                }

                window.WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.None;
            }
        }
        else if (window.GetValue(SavedBackdropProperty) is Wpf.Ui.Controls.WindowBackdropType saved)
        {
            window.ClearValue(SavedBackdropProperty);
            if (window.WindowBackdropType != saved)
            {
                window.WindowBackdropType = saved;
            }
        }

        if (window.IsLoaded)
        {
            Wpf.Ui.Appearance.WindowBackgroundManager.UpdateBackground(window, theme, window.WindowBackdropType);
        }
    }

    public static IReadOnlyList<Rect> GetMonitorWorkAreas()
    {
        var areas = new List<Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref NativeRect bounds, IntPtr _) =>
        {
            if (TryGetWorkArea(monitor, out var area))
            {
                areas.Add(area.ToDips(GetMonitorScale(monitor)));
            }

            return true;
        }, IntPtr.Zero);
        if (areas.Count == 0)
        {
            areas.Add(SystemParameters.WorkArea);
        }

        return areas;
    }

    private static bool TryGetWorkArea(IntPtr monitor, out NativeRect workArea)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        bool found = GetMonitorInfo(monitor, ref info);
        workArea = info.WorkArea;
        return found;
    }

    private static double GetMonitorScale(IntPtr monitor) =>
        GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96d : 1;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect bounds, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;

        public readonly Rect ToDips(double scale) =>
            new(Left / scale, Top / scale, (Right - Left) / scale, (Bottom - Top) / scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds;
        public NativeRect WorkArea;
        public uint Flags;
    }
}
