namespace Scheduler.Core.Models;

public sealed class TriggerPreviewRequest
{
    public TriggerDto Trigger { get; set; } = new();
    public bool MisfireActionFireAndProceed { get; set; } = true;
    public int MisfireGraceMinutes { get; set; } = 10;
    public int Count { get; set; } = 10;
}

public sealed class TriggerPreviewResponse
{
    public List<DateTime> NextFireTimesLocal { get; set; } = new();
    public List<DateTimeOffset> NextFireTimesUtc { get; set; } = new();
}
