using System;
using System.Collections.Generic;

namespace Scheduler.Core.Models;

/// <summary>
/// 系統狀態回應 DTO（GET /api/admin/status）。
/// </summary>
public sealed class SystemStatusDto
{
    public Guid InstanceId { get; set; }
    public string DisplayName { get; set; } = "";
    public string EffectiveDisplayName { get; set; } = "";
    public string AccentColor { get; set; } = "";
    public string ApiVersion { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public int ProcessId { get; set; }
    public double WorkingSetMB { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public DatabaseStatusDto Database { get; set; } = new();
    public JobsSummaryStatusDto Jobs { get; set; } = new();
    public List<SystemJobStatusItemDto> SystemJobs { get; set; } = new();
}

public sealed class DatabaseStatusDto
{
    public string Path { get; set; } = string.Empty;
    public double SizeMB { get; set; }
    public double WalSizeMB { get; set; }
    public double FreeDiskMB { get; set; }
}

public sealed class JobsSummaryStatusDto
{
    public int Total { get; set; }
    public int Enabled { get; set; }
    public int Disabled { get; set; }
    public int Running { get; set; }
}

public sealed class SystemJobStatusItemDto
{
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Schedule { get; set; } = string.Empty;
    public DateTime? NextFireTimeUtc { get; set; }
    public DateTime? LastRunTimeUtc { get; set; }
    public string LastResult { get; set; } = string.Empty;
    public string LastMessage { get; set; } = string.Empty;
    public string? BackupDirectory { get; set; }
    public int? BackupCount { get; set; }
}
