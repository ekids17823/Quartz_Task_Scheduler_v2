using System;
using System.Collections.Generic;

namespace Scheduler.Core.Models;

public class JobExportPackage
{
    public int Version { get; set; } = 1;
    public DateTimeOffset ExportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<JobExportItem> Jobs { get; set; } = new();
}

public class JobExportItem : ScheduleRequest
{
    public bool IsDisabled { get; set; }
    public DateTimeOffset? CreatedAtUtc { get; set; }
}

public class JobImportResult
{
    public int ImportedCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }
    public bool DryRun { get; set; }
    public List<string> ImportedJobs { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<JobImportDetail> Details { get; set; } = new();
}

public class JobImportDetail
{
    public string JobKey { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Message { get; set; }
}
