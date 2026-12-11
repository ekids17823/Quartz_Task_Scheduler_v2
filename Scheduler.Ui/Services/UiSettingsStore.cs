using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Scheduler.Ui.Services;

public sealed class ColumnLayoutSetting
{
    public string Header { get; set; } = string.Empty;
    public double Width { get; set; }
    public int DisplayIndex { get; set; }
    public bool Visible { get; set; } = true;
}

public sealed class MainWindowLayoutSetting
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1600;
    public double Height { get; set; } = 900;
    public bool Maximized { get; set; }
    public List<ColumnLayoutSetting> Columns { get; set; } = new();
    public string? SortColumn { get; set; }
    public string? SortDirection { get; set; }
    public double GroupPaneWidth { get; set; } = 220;
}

public sealed class WindowLayoutSetting
{
    public double? Width { get; set; }
    public double? Height { get; set; }
    public List<ColumnLayoutSetting> Columns { get; set; } = new();
}

public sealed class UiSettingsData
{
    public MainWindowLayoutSetting MainWindow { get; set; } = new();
    public bool ShowAdvancedSettings { get; set; }
    public string LastBrowseDirectory { get; set; } = string.Empty;
    public Dictionary<string, WindowLayoutSetting> Windows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 讀寫 UI 本機版面與操作偏好設定（%LOCALAPPDATA%\QuartzTaskScheduler\ui-settings.json）。
/// </summary>
public sealed class UiSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();

    public static UiSettingsStore Default { get; } = new(GetDefaultFilePath());

    public string FilePath { get; }

    public UiSettingsStore(string filePath)
    {
        FilePath = filePath;
    }

    public static string GetDefaultFilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "QuartzTaskScheduler", "ui-settings.json");
    }

    public UiSettingsData Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return CreateDefault();
                }

                var json = File.ReadAllText(FilePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return CreateDefault();
                }

                var loaded = JsonSerializer.Deserialize<UiSettingsData>(json, JsonOptions);
                if (loaded == null)
                {
                    return CreateDefault();
                }

                loaded.MainWindow ??= new MainWindowLayoutSetting();
                loaded.MainWindow.Columns ??= new List<ColumnLayoutSetting>();
                if (loaded.MainWindow.Width <= 200) loaded.MainWindow.Width = 1600;
                if (loaded.MainWindow.Height <= 150) loaded.MainWindow.Height = 900;
                if (loaded.MainWindow.GroupPaneWidth < 140) loaded.MainWindow.GroupPaneWidth = 220;
                loaded.Windows ??= new Dictionary<string, WindowLayoutSetting>(StringComparer.OrdinalIgnoreCase);
                loaded.LastBrowseDirectory ??= string.Empty;
                return loaded;
            }
            catch
            {
                return CreateDefault();
            }
        }
    }

    public void Save(UiSettingsData settings)
    {
        if (settings == null)
        {
            return;
        }

        lock (_sync)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var tmpPath = FilePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, FilePath, overwrite: true);
            }
            catch
            {
            }
        }
    }

    public void Update(Action<UiSettingsData> mutator)
    {
        lock (_sync)
        {
            var data = Load();
            mutator(data);
            Save(data);
        }
    }

    private static UiSettingsData CreateDefault()
    {
        return new UiSettingsData
        {
            MainWindow = new MainWindowLayoutSetting
            {
                Width = 1600,
                Height = 900,
                Maximized = false,
                GroupPaneWidth = 220
            },
            ShowAdvancedSettings = false,
            Windows = new Dictionary<string, WindowLayoutSetting>(StringComparer.OrdinalIgnoreCase)
            {
                ["AddJobWindow"] = new WindowLayoutSetting { Width = 900, Height = 780 },
                ["LogViewerWindow"] = new WindowLayoutSetting(),
                ["SystemLogViewerWindow"] = new WindowLayoutSetting(),
                ["ExecutionHistoryWindow"] = new WindowLayoutSetting()
            }
        };
    }

    public static void CaptureColumns(DataGrid grid, List<ColumnLayoutSetting> target, bool allowHide = true)
    {
        target.Clear();
        foreach (var col in grid.Columns)
        {
            var header = col.Header?.ToString();
            if (string.IsNullOrWhiteSpace(header))
            {
                continue;
            }

            double width = col.ActualWidth > 0
                ? col.ActualWidth
                : (col.Width.IsAbsolute ? col.Width.Value : 120);

            target.Add(new ColumnLayoutSetting
            {
                Header = header,
                Width = Math.Round(width, 1),
                DisplayIndex = col.DisplayIndex,
                Visible = !allowHide || col.Visibility == Visibility.Visible
            });
        }
    }

    public static void ApplyColumns(DataGrid grid, IReadOnlyList<ColumnLayoutSetting>? saved, string? nonHideableHeader = null)
    {
        if (saved == null || saved.Count == 0)
        {
            return;
        }

        var map = saved
            .Where(c => !string.IsNullOrWhiteSpace(c.Header))
            .GroupBy(c => c.Header, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var col in grid.Columns)
        {
            var header = col.Header?.ToString();
            if (string.IsNullOrWhiteSpace(header) || !map.TryGetValue(header, out var setting))
            {
                continue;
            }

            if (setting.Width > 20)
            {
                col.Width = new DataGridLength(setting.Width);
            }

            if (!string.Equals(header, nonHideableHeader, StringComparison.Ordinal))
            {
                col.Visibility = setting.Visible ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                col.Visibility = Visibility.Visible;
            }
        }

        // 依 DisplayIndex 升冪逐一重設，確保索引不超出 [0, Columns.Count - 1]
        var ordered = grid.Columns
            .Select((col, idx) =>
            {
                var header = col.Header?.ToString() ?? string.Empty;
                bool hasSaved = map.TryGetValue(header, out var setting);
                int targetIndex = hasSaved ? setting!.DisplayIndex : idx;
                return (col, targetIndex, hasSaved, idx);
            })
            .OrderBy(x => x.targetIndex)
            .ThenBy(x => x.hasSaved ? 0 : 1)
            .ThenBy(x => x.idx)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            try
            {
                ordered[i].col.DisplayIndex = i;
            }
            catch
            {
            }
        }
    }

    public static void ApplyWindowSize(Window window, UiSettingsStore store, string windowKey, DataGrid? grid = null)
    {
        var data = store.Load();
        if (!data.Windows.TryGetValue(windowKey, out var layout))
        {
            return;
        }

        if (layout.Width is >= 320 and <= 3840)
        {
            window.Width = layout.Width.Value;
        }

        if (layout.Height is >= 240 and <= 2160)
        {
            window.Height = layout.Height.Value;
        }

        if (grid != null && layout.Columns is { Count: > 0 })
        {
            ApplyColumns(grid, layout.Columns);
        }
    }

    public static void SaveWindowSize(Window window, UiSettingsStore store, string windowKey, DataGrid? grid = null)
    {
        if (double.IsNaN(window.Width) || double.IsNaN(window.Height))
        {
            return;
        }

        store.Update(data =>
        {
            if (!data.Windows.TryGetValue(windowKey, out var layout))
            {
                layout = new WindowLayoutSetting();
                data.Windows[windowKey] = layout;
            }

            layout.Width = Math.Round(window.ActualWidth > 0 ? window.ActualWidth : window.Width, 1);
            layout.Height = Math.Round(window.ActualHeight > 0 ? window.ActualHeight : window.Height, 1);

            if (grid != null)
            {
                layout.Columns ??= new List<ColumnLayoutSetting>();
                CaptureColumns(grid, layout.Columns, allowHide: false);
            }
        });
    }
}

public static class WindowPlacementHelper
{
    public static Rect ResolvePlacement(
        Rect? desiredBounds,
        IReadOnlyList<Rect> monitorWorkAreas,
        Rect primaryWorkArea)
    {
        double defaultW = Math.Min(desiredBounds?.Width ?? 1600, Math.Max(600, primaryWorkArea.Width));
        double defaultH = Math.Min(desiredBounds?.Height ?? 900, Math.Max(400, primaryWorkArea.Height));

        if (desiredBounds == null)
        {
            return CenterIn(primaryWorkArea, defaultW, defaultH);
        }

        var rect = desiredBounds.Value;
        if (rect.Width < 300 || rect.Height < 200)
        {
            return CenterIn(primaryWorkArea, defaultW, defaultH);
        }

        foreach (var area in monitorWorkAreas)
        {
            var intersect = Rect.Intersect(rect, area);
            if (!intersect.IsEmpty
                && intersect.Width >= Math.Min(120, rect.Width * 0.3)
                && intersect.Height >= 60
                && rect.Top >= area.Top - 10
                && rect.Top <= area.Bottom - 40)
            {
                return rect;
            }
        }

        return CenterIn(primaryWorkArea, Math.Min(rect.Width, primaryWorkArea.Width), Math.Min(rect.Height, primaryWorkArea.Height));
    }

    private static Rect CenterIn(Rect area, double width, double height)
    {
        double w = Math.Max(400, Math.Min(width, area.Width));
        double h = Math.Max(300, Math.Min(height, area.Height));
        double left = area.Left + Math.Max(0, (area.Width - w) / 2.0);
        double top = area.Top + Math.Max(0, (area.Height - h) / 2.0);
        return new Rect(Math.Round(left), Math.Round(top), Math.Round(w), Math.Round(h));
    }

    public static IReadOnlyList<Rect> GetMonitorWorkAreas(Window? referenceWindow = null)
    {
        var areas = new List<Rect>();
        double scaleX = 1.0;
        double scaleY = 1.0;

        try
        {
            if (referenceWindow != null)
            {
                var source = PresentationSource.FromVisual(referenceWindow);
                if (source?.CompositionTarget != null)
                {
                    scaleX = source.CompositionTarget.TransformFromDevice.M11;
                    scaleY = source.CompositionTarget.TransformFromDevice.M22;
                }
            }

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT lprc, IntPtr data) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    var w = info.rcWork;
                    areas.Add(new Rect(
                        w.Left * scaleX,
                        w.Top * scaleY,
                        (w.Right - w.Left) * scaleX,
                        (w.Bottom - w.Top) * scaleY));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
        }

        if (areas.Count == 0)
        {
            areas.Add(SystemParameters.WorkArea);
        }

        return areas;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }
}
