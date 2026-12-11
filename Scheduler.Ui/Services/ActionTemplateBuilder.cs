using System;
using System.Collections.Generic;
using System.IO;

namespace Scheduler.Ui.Services;

public enum ActionTemplateKind
{
    Custom,
    Batch,
    PowerShell,
    Python,
    Executable,
    Robocopy
}

public sealed record ActionTemplateResult(
    string FileName,
    string Arguments,
    string? WorkingDirectory,
    string? OutputEncoding,
    string? SuccessExitCodes);

/// <summary>
/// 依範本類型或副檔名產生動作分頁的執行檔、引數與預設欄位。
/// </summary>
public static class ActionTemplateBuilder
{
    public const string CustomDisplay = "自訂";
    public const string BatchDisplay = "批次檔 (.bat/.cmd)";
    public const string PowerShellDisplay = "PowerShell 腳本";
    public const string PythonDisplay = "Python 腳本";
    public const string ExecutableDisplay = "執行檔 (.exe)";
    public const string RobocopyDisplay = "Robocopy 複製";

    public static IReadOnlyList<string> DisplayOptions { get; } = new[]
    {
        CustomDisplay,
        BatchDisplay,
        PowerShellDisplay,
        PythonDisplay,
        ExecutableDisplay,
        RobocopyDisplay
    };

    public static ActionTemplateKind ParseDisplay(string? display) => display switch
    {
        BatchDisplay => ActionTemplateKind.Batch,
        PowerShellDisplay => ActionTemplateKind.PowerShell,
        PythonDisplay => ActionTemplateKind.Python,
        ExecutableDisplay => ActionTemplateKind.Executable,
        RobocopyDisplay => ActionTemplateKind.Robocopy,
        _ => ActionTemplateKind.Custom
    };

    public static ActionTemplateKind? DetectFromFileExtension(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var ext = Path.GetExtension(filePath.Trim());
        return ext.ToLowerInvariant() switch
        {
            ".bat" or ".cmd" => ActionTemplateKind.Batch,
            ".ps1" => ActionTemplateKind.PowerShell,
            ".py" => ActionTemplateKind.Python,
            _ => null
        };
    }

    public static string GetFileFilter(ActionTemplateKind kind) => kind switch
    {
        ActionTemplateKind.Batch => "批次檔 (*.bat;*.cmd)|*.bat;*.cmd|所有檔案 (*.*)|*.*",
        ActionTemplateKind.PowerShell => "PowerShell 腳本 (*.ps1)|*.ps1|所有檔案 (*.*)|*.*",
        ActionTemplateKind.Python => "Python 腳本 (*.py)|*.py|所有檔案 (*.*)|*.*",
        ActionTemplateKind.Executable => "執行檔 (*.exe)|*.exe|所有檔案 (*.*)|*.*",
        _ => "所有檔案 (*.*)|*.*"
    };

    public static ActionTemplateResult BuildForFile(ActionTemplateKind kind, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath) ?? string.Empty;
        return kind switch
        {
            ActionTemplateKind.Batch => new ActionTemplateResult(
                "cmd.exe",
                $"/c \"{filePath}\"",
                dir,
                null,
                null),
            ActionTemplateKind.PowerShell => new ActionTemplateResult(
                "powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{filePath}\"",
                dir,
                null,
                null),
            ActionTemplateKind.Python => new ActionTemplateResult(
                "python.exe",
                $"-u \"{filePath}\"",
                dir,
                "UTF8",
                null),
            ActionTemplateKind.Executable => new ActionTemplateResult(
                filePath,
                string.Empty,
                dir,
                null,
                null),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "不支援的檔案範本類型")
        };
    }

    public static ActionTemplateResult BuildForRobocopy(string sourceDirectory, string destinationDirectory)
    {
        var src = sourceDirectory.TrimEnd('\\');
        var dst = destinationDirectory.TrimEnd('\\');
        return new ActionTemplateResult(
            "robocopy.exe",
            $"\"{src}\" \"{dst}\" /E /R:2 /W:5",
            null,
            null,
            "0-7");
    }
}
