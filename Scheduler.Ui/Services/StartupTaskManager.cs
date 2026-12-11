using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Scheduler.Ui.Services;

public sealed record StartupTaskQueryResult(
    bool IsRegistered,
    string RegisteredExePath,
    bool IsPathMismatch,
    string? ErrorMessage = null);

public sealed record StartupTaskScriptResult(
    bool Launched,
    int? ExitCode,
    string Message);

public interface IStartupTaskService
{
    StartupTaskQueryResult QueryStatus(string? currentApiExePath);
    Task<StartupTaskScriptResult> RegisterOrUpdateAsync(string apiExePath);
    Task<StartupTaskScriptResult> UnregisterAsync();
}

/// <summary>
/// 透過 schtasks.exe 查詢 QuartzTaskSchedulerApi 狀態，並以提升權限執行附帶的註冊／移除腳本。
/// </summary>
public sealed class StartupTaskManager : IStartupTaskService
{
    public const string TaskName = "QuartzTaskSchedulerApi";
    public const string RegisterScriptFileName = "register-startup-task.ps1";
    public const string UnregisterScriptFileName = "unregister-startup-task.ps1";

    private readonly string _uiBaseDirectory;

    public StartupTaskManager(string? uiBaseDirectory = null)
    {
        _uiBaseDirectory = string.IsNullOrWhiteSpace(uiBaseDirectory)
            ? AppContext.BaseDirectory
            : uiBaseDirectory;
    }

    public StartupTaskQueryResult QueryStatus(string? currentApiExePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\" /XML",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new StartupTaskQueryResult(false, string.Empty, false, "無法啟動 schtasks.exe。");
            }

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(10000);

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return new StartupTaskQueryResult(false, string.Empty, false);
            }

            return ParseTaskXml(stdout, currentApiExePath);
        }
        catch (Exception ex)
        {
            return new StartupTaskQueryResult(false, string.Empty, false, ex.Message);
        }
    }

    public static StartupTaskQueryResult ParseTaskXml(string xml, string? currentApiExePath)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return new StartupTaskQueryResult(false, string.Empty, false);
        }

        try
        {
            var doc = XDocument.Parse(xml);
            var commandText = doc.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Command", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim() ?? string.Empty;

            commandText = UnquotePath(commandText);
            bool mismatch = IsExePathMismatch(commandText, currentApiExePath);
            return new StartupTaskQueryResult(true, commandText, mismatch);
        }
        catch (Exception ex)
        {
            return new StartupTaskQueryResult(false, string.Empty, false, $"解析工作 XML 失敗：{ex.Message}");
        }
    }

    public static bool IsExePathMismatch(string? registeredExePath, string? currentApiExePath)
    {
        var regNorm = NormalizePathOrEmpty(registeredExePath);
        var curNorm = NormalizePathOrEmpty(currentApiExePath);
        if (string.IsNullOrEmpty(regNorm) || string.IsNullOrEmpty(curNorm))
        {
            return false;
        }

        return !string.Equals(regNorm, curNorm, StringComparison.OrdinalIgnoreCase);
    }

    public Task<StartupTaskScriptResult> RegisterOrUpdateAsync(string apiExePath)
    {
        var scriptPath = GetScriptPath(RegisterScriptFileName);
        if (!File.Exists(scriptPath))
        {
            return Task.FromResult(new StartupTaskScriptResult(false, null, $"找不到腳本：{scriptPath}"));
        }

        string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -ExePath \"{apiExePath}\"";
        return RunElevatedPowerShellAsync(args, "註冊自動啟動");
    }

    public Task<StartupTaskScriptResult> UnregisterAsync()
    {
        var scriptPath = GetScriptPath(UnregisterScriptFileName);
        if (!File.Exists(scriptPath))
        {
            return Task.FromResult(new StartupTaskScriptResult(false, null, $"找不到腳本：{scriptPath}"));
        }

        string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"";
        return RunElevatedPowerShellAsync(args, "移除自動啟動");
    }

    public string GetScriptPath(string scriptFileName)
    {
        return Path.Combine(_uiBaseDirectory, "scripts", scriptFileName);
    }

    private static async Task<StartupTaskScriptResult> RunElevatedPowerShellAsync(string arguments, string actionLabel)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new StartupTaskScriptResult(false, null, $"{actionLabel}失敗：無法啟動 PowerShell。");
            }

            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? new StartupTaskScriptResult(true, 0, $"{actionLabel}成功（結束代碼 0）。")
                : new StartupTaskScriptResult(true, process.ExitCode, $"{actionLabel}結束（結束代碼 {process.ExitCode}）。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new StartupTaskScriptResult(false, null, $"{actionLabel}已取消（未授與系統管理員權限）。");
        }
        catch (Exception ex)
        {
            return new StartupTaskScriptResult(false, null, $"{actionLabel}失敗：{ex.Message}");
        }
    }

    private static string UnquotePath(string value)
    {
        if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
        {
            return value[1..^1].Trim();
        }

        return value.Trim();
    }

    private static string NormalizePathOrEmpty(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(UnquotePath(path));
        }
        catch
        {
            return UnquotePath(path);
        }
    }
}
