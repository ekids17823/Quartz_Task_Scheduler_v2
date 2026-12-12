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
    string? ErrorMessage = null,
    string? TaskName = null,
    bool IsLegacy = false);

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
    internal const string LegacyTaskName = "QuartzTaskSchedulerApi";
    private const int TaskNameLimit = 200;
    public const string RegisterScriptFileName = "register-startup-task.ps1";
    public const string UnregisterScriptFileName = "unregister-startup-task.ps1";

    private readonly string _uiBaseDirectory;
    private readonly Func<string, string?> _queryTaskXml;
    private readonly Func<IReadOnlyList<string>, string, Task<StartupTaskScriptResult>> _runScript;

    public StartupTaskManager(string? uiBaseDirectory = null)
        : this(uiBaseDirectory, ReadTaskXml, RunElevatedPowerShellAsync)
    {
    }

    internal StartupTaskManager(string? uiBaseDirectory, Func<string, string?> queryTaskXml,
        Func<IReadOnlyList<string>, string, Task<StartupTaskScriptResult>> runScript)
    {
        _uiBaseDirectory = string.IsNullOrWhiteSpace(uiBaseDirectory) ? AppContext.BaseDirectory : uiBaseDirectory;
        _queryTaskXml = queryTaskXml;
        _runScript = runScript;
    }

    internal static string BuildTaskName(string apiExePath) =>
        FormatTaskName(Path.GetFileName(Path.GetDirectoryName(apiExePath)) ?? string.Empty);

    internal static string FormatTaskName(string directory)
    {
        var sanitized = string.Concat(directory.Select(c =>
            char.IsWhiteSpace(c) || @"\/:*?""<>|".Contains(c) ? '_' : c));
        int length = Math.Min(sanitized.Length, TaskNameLimit - LegacyTaskName.Length - 1);
        if (length > 0 && char.IsHighSurrogate(sanitized[length - 1]))
        {
            length--;
        }

        return $"{LegacyTaskName}_{sanitized[..length]}";
    }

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
                return ParseTaskXml(currentXml, currentApiExePath) with { TaskName = taskName };
            }

            var legacy = ParseTaskXml(_queryTaskXml(LegacyTaskName) ?? string.Empty, currentApiExePath);
            if (legacy.IsRegistered && !string.IsNullOrWhiteSpace(legacy.RegisteredExePath) && !legacy.IsPathMismatch)
            {
                return legacy with { TaskName = LegacyTaskName, IsLegacy = true };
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
        var args = new List<string> { "-ExePath", apiExePath, "-TaskName", BuildTaskName(apiExePath) };
        if (QueryStatus(apiExePath).IsLegacy)
        {
            args.Add("-MigrateLegacy");
        }

        return RunScript(RegisterScriptFileName, args, "註冊自動啟動");
    }

    public Task<StartupTaskScriptResult> UnregisterAsync(string apiExePath)
    {
        var task = QueryStatus(apiExePath);
        var args = new List<string> { "-TaskName", task.TaskName ?? BuildTaskName(apiExePath) };
        if (task.IsLegacy)
        {
            args.Add("-ExpectedExePath");
            args.Add(apiExePath);
        }

        return RunScript(UnregisterScriptFileName, args, "移除自動啟動");
    }

    private Task<StartupTaskScriptResult> RunScript(string fileName, IReadOnlyList<string> arguments, string actionLabel)
    {
        var scriptPath = GetScriptPath(fileName);
        if (!File.Exists(scriptPath))
        {
            return Task.FromResult(new StartupTaskScriptResult(false, null, $"找不到腳本：{scriptPath}"));
        }

        return _runScript(new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath }
            .Concat(arguments).ToArray(), actionLabel);
    }

    public string GetScriptPath(string scriptFileName)
    {
        return Path.Combine(_uiBaseDirectory, "scripts", scriptFileName);
    }

    private static async Task<StartupTaskScriptResult> RunElevatedPowerShellAsync(IReadOnlyList<string> arguments, string actionLabel)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = true,
                Verb = "runas"
            };
            foreach (var argument in arguments)
            {
                psi.ArgumentList.Add(argument);
            }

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
