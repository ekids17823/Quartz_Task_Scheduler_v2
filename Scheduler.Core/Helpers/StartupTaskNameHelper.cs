using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 產生與解析 Windows 工作排程器自動啟動工作名稱（依實例資料夾命名），並提供舊版名稱相容查詢。
/// </summary>
public static class StartupTaskNameHelper
{
    public const string LegacyTaskName = "QuartzTaskSchedulerApi";
    public const int TaskNameLimit = 200;

    private static readonly HashSet<string> GenericFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "api",
        "scheduler.api",
        "ui",
        "scheduler.ui",
        "bin",
        "debug",
        "release",
        "publish",
        "win-x64",
        "win-x86",
        "win-arm64",
        "net8.0",
        "net8.0-windows",
        "net9.0",
        "net9.0-windows",
        "net10.0",
        "net10.0-windows"
    };

    /// <summary>
    /// 清理不適合作為工作排程名稱的字元（空白與路徑保留字元轉為底線）。
    /// </summary>
    public static string SanitizeSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return string.Empty;
        }

        return string.Concat(segment.Select(c =>
            char.IsWhiteSpace(c) || @"\/:*?""<>|".Contains(c) ? '_' : c));
    }

    /// <summary>
    /// 舊版規則（僅取最內層父資料夾名稱），保留用於查詢與遷移既有的舊排程名稱。
    /// </summary>
    public static string FormatLegacyTaskName(string directory)
    {
        var sanitized = SanitizeSegment(directory);
        int length = Math.Min(sanitized.Length, TaskNameLimit - LegacyTaskName.Length - 1);
        if (length > 0 && char.IsHighSurrogate(sanitized[length - 1]))
        {
            length--;
        }

        return $"{LegacyTaskName}_{sanitized[..length]}";
    }

    public static string BuildLegacyScopedTaskName(string apiExePath) =>
        FormatLegacyTaskName(Path.GetFileName(Path.GetDirectoryName(apiExePath)) ?? string.Empty);

    /// <summary>
    /// 由內而外尋找最內層非泛用的目錄名稱作為可讀標籤，若無則退回最內層目錄名稱。
    /// </summary>
    public static string ResolveReadableLabel(string apiExePath)
    {
        if (string.IsNullOrWhiteSpace(apiExePath))
        {
            return "App";
        }

        string? immediateDir;
        try
        {
            immediateDir = Path.GetDirectoryName(Path.GetFullPath(apiExePath));
        }
        catch
        {
            immediateDir = Path.GetDirectoryName(apiExePath);
        }

        var immediateName = Path.GetFileName(immediateDir) ?? string.Empty;
        var current = immediateDir;
        while (!string.IsNullOrWhiteSpace(current))
        {
            var folderName = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(folderName))
            {
                break;
            }

            if (!GenericFolderNames.Contains(folderName))
            {
                return folderName;
            }

            current = Path.GetDirectoryName(current);
        }

        return string.IsNullOrWhiteSpace(immediateName) ? "App" : immediateName;
    }

    /// <summary>
    /// 產生對應該執行檔的 Windows 工作排程名稱：QuartzTaskSchedulerApi_&lt;實例名稱&gt;（不加雜湊）。
    /// 實例名稱取自 exe 所在目錄往上第一個非泛用資料夾；同名但指向其他實例時由呼叫端拒絕註冊。
    /// 規則須與 scripts/register-startup-task.ps1 的 Get-StartupTaskName 一致。
    /// </summary>
    public static string BuildTaskName(string apiExePath)
    {
        var label = SanitizeSegment(ResolveReadableLabel(apiExePath));
        if (string.IsNullOrEmpty(label))
        {
            label = "App";
        }

        var prefix = $"{LegacyTaskName}_";
        int maxLabelLength = TaskNameLimit - prefix.Length;
        if (label.Length > maxLabelLength)
        {
            label = label[..maxLabelLength];
            if (char.IsHighSurrogate(label[^1]))
            {
                label = label[..^1];
            }
        }

        return $"{prefix}{label}";
    }

    /// <summary>
    /// 取得應納入相容性檢查的舊版候選工作排程名稱清單（含舊版目錄後綴與最早期無後綴名稱）。
    /// </summary>
    public static IReadOnlyList<string> GetLegacyCandidateTaskNames(string apiExePath)
    {
        var current = BuildTaskName(apiExePath);
        var candidates = new List<string>(2);
        var legacyScoped = BuildLegacyScopedTaskName(apiExePath);
        if (!string.IsNullOrWhiteSpace(legacyScoped)
            && !string.Equals(legacyScoped, current, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(legacyScoped);
        }

        if (!string.Equals(LegacyTaskName, current, StringComparison.OrdinalIgnoreCase)
            && !candidates.Contains(LegacyTaskName, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(LegacyTaskName);
        }

        return candidates;
    }
}
