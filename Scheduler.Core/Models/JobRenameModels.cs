using System.Collections.Generic;

namespace Scheduler.Core.Models;

public sealed class RenameJobRequest
{
    public string NewGroup { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
}

public sealed class RenameGroupRequest
{
    public string OldGroup { get; set; } = string.Empty;
    public string NewGroup { get; set; } = string.Empty;
    public bool DryRun { get; set; }
}

public sealed class RenameGroupItem
{
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

public sealed class RenameGroupErrorItem
{
    public string From { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public sealed class RenameGroupResponse
{
    public List<RenameGroupItem> Renamed { get; set; } = new();
    public List<RenameGroupErrorItem> Failed { get; set; } = new();
}
