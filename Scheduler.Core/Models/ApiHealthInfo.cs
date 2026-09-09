namespace Scheduler.Core.Models;

public sealed class ApiHealthInfo
{
    public string Status { get; set; } = "Healthy";
    public DateTime ServerTimeUtc { get; set; }
    public int ProcessId { get; set; }
    public string RequestId { get; set; } = string.Empty;
}
