using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Scheduler.Core.Helpers;

namespace Scheduler.Ui.Services;

public sealed record StartupTaskQueryResult(
    bool IsRegistered,
    string RegisteredExePath,
    bool IsPathMismatch,
    string? ErrorMessage = null,
    string? TaskName = null,
    bool IsLegacy = false,
    bool IsNameConflict = false);

public sealed record StartupTaskScriptResult(
    bool Launched,
    int? ExitCode,
    string Message);

public interface IStartupTaskService
{
    StartupTaskQueryResult QueryStatus(string? currentApiExePath);
    Task<StartupTaskScriptResult> RegisterOrUpdateAsync(string apiExePath);
    Task<StartupTaskScriptResult> UnregisterAsync(string apiExePath);
}

/// <summary>
/// 查詢目前 API 的自動啟動工作，並以提升權限執行附帶的註冊／移除腳本。
/// </summary>
public sealed class StartupTaskManager : IStartupTaskService
{
    internal const string LegacyTaskName = StartupTaskNameHelper.LegacyTaskName;
    public const string RegisterScriptFileName = "register-startup-task.ps1";
    public const string UnregisterScriptFileName = "unregister-startup-task.ps1";

    private readonly string _uiBaseDirectory;
    private readonly Func<string, string?> _queryTaskXml;
    private readonly Func<IReadOnlyList<string>, string, Task<StartupTaskScriptResult>> _runScript;
    private readonly Func<string, bool> _fileExists;

    public StartupTaskManager(string? uiBaseDirectory = null)
        : this(uiBaseDirectory, ReadTaskXml, RunElevatedPowerShellAsync)
    {
    }

    internal StartupTaskManager(string? uiBaseDirectory, Func<string, string?> queryTaskXml,
        Func<IReadOnlyList<string>, string, Task<StartupTaskScriptResult>> runScript,
        Func<string, bool>? fileExists = null)
    {
        _uiBaseDirectory = string.IsNullOrWhiteSpace(uiBaseDirectory) ? AppContext.BaseDirectory : uiBaseDirectory;
        _queryTaskXml = queryTaskXml;
        _runScript = runScript;
        _fileExists = fileExists ?? File.Exists;
    }

    internal static string BuildTaskName(string apiExePath) =>
        StartupTaskNameHelper.BuildTaskName(apiExePath);

    internal static string FormatTaskName(string directory) =>
        StartupTaskNameHelper.FormatLegacyTaskName(directory);

    public StartupTaskQueryResult QueryStatus(string? currentApiExePath)
    {
        if (string.IsNullOrWhiteSpace(currentApiExePath))
        {
            return new StartupTaskQueryResult(false, string.Empty, false);
        }

        string taskName = BuildTaskName(currentApiExePath);
        try
        {
            var currentXml = _queryTaskXml(taskName);
            if (!string.IsNullOrWhiteSpace(currentXml))
            {
                var current = ParseTaskXml(currentXml, currentApiExePath) with { TaskName = taskName };
                // 名稱不含雜湊：同名工作指向另一個仍存在的 API 執行檔，代表被其他實例使用（撞名），不可覆蓋；
                // 原執行檔已不存在（搬移或升級）則視為本實例的舊設定，可更新。
                bool conflict = current.IsRegistered && current.IsPathMismatch
                    && !string.IsNullOrWhiteSpace(current.RegisteredExePath)
                    && _fileExists(current.RegisteredExePath);
                return current with { IsNameConflict = conflict };
            }

            // 僅當舊版工作名稱確實指向目前 API 執行檔時，才視為本實例的舊排程（可遷移）；
            // 若舊排程屬於其他目錄的 API（路徑不符），則忽略以免誤判為「更新自動啟動」並覆蓋其他實例。
            foreach (var candidate in StartupTaskNameHelper.GetLegacyCandidateTaskNames(currentApiExePath))
            {
                var legacy = ParseTaskXml(_queryTaskXml(candidate) ?? string.Empty, currentApiExePath);
                if (legacy.IsRegistered && !string.IsNullOrWhiteSpace(legacy.RegisteredExePath) && !legacy.IsPathMismatch)
                {
                    return legacy with { TaskName = candidate, IsLegacy = true };
                }
            }

            return new StartupTaskQueryResult(false, string.Empty, false, TaskName: taskName);
        }
        catch (Exception ex)
        {
            return new StartupTaskQueryResult(false, string.Empty, false, ex.Message, taskName);
        }
    }

    private static string? ReadTaskXml(string taskName)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "/Query", "/TN", @"\" + taskName, "/XML" })
        {
            psi.ArgumentList.Add(argument);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("無法啟動 schtasks.exe。");
        process.BeginErrorReadLine();
        string xml = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? xml : null;
    }

    public static StartupTaskQueryResult ParseTaskXml(string xml, string? currentApiExePath)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return new StartupTaskQueryResult(false, string.Empty, false);
        }

        try
        {
            var doc = XDocument.Parse(xml.Trim());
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
        var taskName = BuildTaskName(apiExePath);
        var args = new List<string> { "-ExePath", apiExePath, "-TaskName", taskName };
        var status = QueryStatus(apiExePath);
        if (status.IsNameConflict)
        {
            return Task.FromResult(new StartupTaskScriptResult(false, null,
                BuildNameConflictMessage(taskName, status.RegisteredExePath)));
        }

        if (status.IsLegacy && !string.IsNullOrWhiteSpace(status.TaskName))
        {
            if (string.Equals(status.TaskName, LegacyTaskName, StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-MigrateLegacy");
            }
            else
            {
                args.Add("-MigrateLegacyTaskName");
                args.Add(status.TaskName);
            }
        }

        return RunScript(RegisterScriptFileName, args, "註冊自動啟動");
    }

    public Task<StartupTaskScriptResult> UnregisterAsync(string apiExePath)
    {
        var task = QueryStatus(apiExePath);
        if (task.IsNameConflict)
        {
            return Task.FromResult(new StartupTaskScriptResult(false, null,
                $"工作「{task.TaskName}」屬於另一個實例（{task.RegisteredExePath}），未移除。"));
        }

        var args = new List<string> { "-TaskName", task.TaskName ?? BuildTaskName(apiExePath) };
        if (task.IsLegacy)
        {
            args.Add("-ExpectedExePath");
            args.Add(apiExePath);
        }

        return RunScript(UnregisterScriptFileName, args, "移除自動啟動");
    }

    internal static string BuildNameConflictMessage(string taskName, string otherExePath) =>
        $"工作名稱「{taskName}」已被另一個實例使用：{otherExePath}。請將此 API 的實例資料夾改成不同名稱後再註冊。";

    private async Task<StartupTaskScriptResult> RunScript(string fileName, IReadOnlyList<string> arguments, string actionLabel)
    {
        var scriptPath = GetScriptPath(fileName);
        if (!File.Exists(scriptPath))
        {
            return new StartupTaskScriptResult(false, null, $"找不到腳本：{scriptPath}");
        }

        // PowerShell 以隱藏視窗執行，腳本把結果寫入此檔，再由 UI 顯示於狀態列。
        var resultPath = Path.Combine(Path.GetTempPath(), $"QuartzStartupTask_{Guid.NewGuid():N}.txt");
        try
        {
            var result = await _runScript(new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath }
                .Concat(arguments).Concat(new[] { "-ResultPath", resultPath }).ToArray(), actionLabel);
            return WithScriptOutput(result, ReadResultFile(resultPath), actionLabel);
        }
        finally
        {
            try { File.Delete(resultPath); } catch { }
        }
    }

    private static string ReadResultFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            var lines = File.ReadAllLines(path)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);
            return string.Join("；", lines);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static StartupTaskScriptResult WithScriptOutput(StartupTaskScriptResult result, string scriptOutput, string actionLabel)
    {
        if (!result.Launched || string.IsNullOrWhiteSpace(scriptOutput))
        {
            return result;
        }

        return result with
        {
            Message = result.ExitCode == 0
                ? $"{actionLabel}成功：{scriptOutput}"
                : $"{actionLabel}失敗（結束代碼 {result.ExitCode}）：{scriptOutput}"
        };
    }

    /// <summary>
    /// 以系統管理員權限、隱藏視窗啟動 Windows PowerShell（仍會出現 UAC 確認）。
    /// </summary>
    internal static ProcessStartInfo BuildElevatedStartInfo(IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        return psi;
    }

    public string GetScriptPath(string scriptFileName)
    {
        return Path.Combine(_uiBaseDirectory, "scripts", scriptFileName);
    }

    private static async Task<StartupTaskScriptResult> RunElevatedPowerShellAsync(IReadOnlyList<string> arguments, string actionLabel)
    {
        try
        {
            var psi = BuildElevatedStartInfo(arguments);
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
