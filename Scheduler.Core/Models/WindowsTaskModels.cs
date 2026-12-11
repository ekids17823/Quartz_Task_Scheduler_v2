using System.Collections.Generic;

namespace Scheduler.Core.Models;

public sealed class WindowsTaskConversion
{
    public string SourcePath { get; set; } = string.Empty;
    public string Status { get; set; } = "Unsupported"; // "Full" | "Partial" | "Unsupported"
    public ScheduleRequest? Request { get; set; }
    public List<string> Notes { get; set; } = new();
    public List<string> ValidationErrors { get; set; } = new();
}

public sealed class WindowsTaskConvertItem
{
    public string Path { get; set; } = string.Empty;
    public string Xml { get; set; } = string.Empty;
}

public sealed class LocalWindowsTaskSummary
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public DateTime? LastRunTime { get; set; }
    public DateTime? NextRunTime { get; set; }
}

public sealed class LocalWindowsTasksResponse
{
    public List<LocalWindowsTaskSummary> Tasks { get; set; } = new();
    public List<string> SkippedFolders { get; set; } = new();
}

public sealed class ConvertLocalWindowsTasksRequest
{
    public List<string> Paths { get; set; } = new();
}

public sealed class DisableWindowsTasksRequest
{
    public List<string> Paths { get; set; } = new();
}

public sealed class DisableWindowsTaskItemResult
{
    public string Path { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? Error { get; set; }
}

public sealed class DisableWindowsTasksResponse
{
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public List<DisableWindowsTaskItemResult> Results { get; set; } = new();
}
