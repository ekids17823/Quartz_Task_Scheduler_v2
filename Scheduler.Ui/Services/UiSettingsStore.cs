using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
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

public sealed record SavedConnection(
    string Url,
    string Name,
    string Color,
    DateTime LastUsedUtc,
    string LocalApiExePath = "",
    bool? AllowUiLaunch = null,
    bool IsExePathConfirmed = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanLaunchFromUi => AllowUiLaunch ?? true;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasDisplayName => !string.IsNullOrWhiteSpace(Name);
}

public sealed class UiSettingsData
{
    public List<SavedConnection> Connections { get; set; } = new();
    public MainWindowLayoutSetting MainWindow { get; set; } = new();
    public bool ShowAdvancedSettings { get; set; }
    public bool ShowTriggerAdvancedSettings { get; set; }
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

    public static UiSettingsStore Default { get; internal set; } = new(GetDefaultFilePath());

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

                loaded.Connections = (loaded.Connections ?? [])
                    .Where(c => c != null && ConnectionWindows.Normalize(c.Url) != null)
                    .Select(c => c with
                    {
                        Url = ConnectionWindows.Normalize(c.Url)!,
                        LocalApiExePath = c.LocalApiExePath ?? string.Empty
                    })
                    .DistinctBy(c => c.Url).ToList();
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
            ShowTriggerAdvancedSettings = false,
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
                col.Width = new DataGridLength(Math.Max(col.MinWidth, setting.Width));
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
