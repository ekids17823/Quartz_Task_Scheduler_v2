using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Scheduler.Core.Helpers;

namespace Scheduler.Ui.Services;

/// <summary>
/// 尋找與啟動本機 Scheduler.Api.exe 執行檔。
/// </summary>
public static class LocalApiLauncher
{
    public const string ApiExeFileName = "Scheduler.Api.exe";

    public static string? ReadConfiguredApiExePath(string? uiBaseDirectory = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(uiBaseDirectory)
            ? AppContext.BaseDirectory
            : uiBaseDirectory;
        var jsonPath = Path.Combine(baseDir, "appsettings.json");
        if (!File.Exists(jsonPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(jsonPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("SchedulerApi", out var apiEl)
                && apiEl.TryGetProperty("ApiExePath", out var pathEl))
            {
                return pathEl.GetString();
            }
        }
        catch
        {
        }

        return null;
    }

    public static string? ResolveApiExePath(string? uiBaseDirectory = null, string? configuredPathOverride = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(uiBaseDirectory)
            ? AppContext.BaseDirectory
            : uiBaseDirectory;

        var configured = configuredPathOverride ?? ReadConfiguredApiExePath(baseDir);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var resolvedConfigured = Path.IsPathRooted(configured.Trim())
                ? Path.GetFullPath(configured.Trim())
                : Path.GetFullPath(Path.Combine(baseDir, configured.Trim()));
            if (File.Exists(resolvedConfigured))
            {
                return resolvedConfigured;
            }
        }

        var parentApiPath = Path.GetFullPath(Path.Combine(baseDir, "..", "api", ApiExeFileName));
        if (File.Exists(parentApiPath))
        {
            return parentApiPath;
        }

        var siblingApiPath = Path.GetFullPath(Path.Combine(baseDir, ApiExeFileName));
        if (File.Exists(siblingApiPath))
        {
            return siblingApiPath;
        }

        return ProbeDevBuildApiExePath(baseDir);
    }

    public static string? ProbeDevBuildApiExePath(string? startDirectory = null)
    {
        var start = string.IsNullOrWhiteSpace(startDirectory) ? AppContext.BaseDirectory : startDirectory;
        var dir = new DirectoryInfo(start);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
            {
                string[] candidates =
                {
                    Path.Combine(dir.FullName, "Scheduler.Api", ApiExeFileName),
                    Path.Combine(dir.FullName, "Scheduler.Api", "bin", "Release", "net8.0-windows", "win-x64", "publish", ApiExeFileName),
                    Path.Combine(dir.FullName, "Scheduler.Api", "bin", "Release", "net8.0-windows", ApiExeFileName),
                    Path.Combine(dir.FullName, "Scheduler.Api", "bin", "Debug", "net8.0-windows", ApiExeFileName)
                };
                foreach (var candidate in candidates)
                {
                    if (File.Exists(candidate))
                    {
                        return Path.GetFullPath(candidate);
                    }
                }
                break;
            }
            dir = dir.Parent;
        }

        return null;
    }

    public static bool StartApiProcess(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        var workingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        ManualStopFlagHelper.ClearFlag(workingDirectory);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDirectory,
            Arguments = "--clear-manual-stop",
            UseShellExecute = true
        };

        using var process = Process.Start(psi);
        return process != null;
    }
}
