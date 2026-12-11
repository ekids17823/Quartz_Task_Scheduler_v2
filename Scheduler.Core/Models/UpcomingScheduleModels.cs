using System;
using System.Collections.Generic;

namespace Scheduler.Core.Models;

public sealed class UpcomingOccurrenceDto
{
    public string JobGroup { get; set; } = string.Empty;
    public string JobName { get; set; } = string.Empty;
    public string TriggerName { get; set; } = string.Empty;
    public string TriggerDescription { get; set; } = string.Empty;
    public DateTime FireTimeUtc { get; set; }
}

public sealed class UpcomingScheduleResponse
{
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public bool Truncated { get; set; }
    public List<UpcomingOccurrenceDto> Items { get; set; } = new();
}
