namespace Scheduler.Api.Services;

public sealed class ShutdownReasonTracker
{
    private volatile string _reason = "其他";

    public string Reason => _reason;

    public void SetReason(string reason)
    {
        if (!string.IsNullOrWhiteSpace(reason))
        {
            _reason = reason;
        }
    }
}
