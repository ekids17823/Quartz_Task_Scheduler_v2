using Scheduler.Ui.Services;
using Xunit;

namespace Scheduler.Tests;

public class ConnectionStateTrackerTests
{
    [Fact]
    public void SingleFailureAfterSuccess_IsDegradedButStillConnected()
    {
        var tracker = new ConnectionStateTracker(offlineFailureThreshold: 3);
        tracker.ApplySuccess(1);

        var result = tracker.ApplyFailure(2);

        Assert.True(result.Applied);
        Assert.True(result.IsConnected);
        Assert.Equal("Degraded", result.VisualState);
        Assert.Equal(1, result.ConsecutiveFailures);
    }

    [Fact]
    public void ThirdConsecutiveFailure_ChangesStateToDisconnected()
    {
        var tracker = new ConnectionStateTracker(offlineFailureThreshold: 3);
        tracker.ApplySuccess(1);
        tracker.ApplyFailure(2);
        tracker.ApplyFailure(3);

        var result = tracker.ApplyFailure(4);

        Assert.False(result.IsConnected);
        Assert.Equal("Disconnected", result.VisualState);
        Assert.Equal("未連線", result.StatusText);
    }

    [Fact]
    public void OlderProbeResult_CannotOverwriteNewerResult()
    {
        var tracker = new ConnectionStateTracker(offlineFailureThreshold: 1);
        var current = tracker.ApplySuccess(10);

        var stale = tracker.ApplyFailure(9);

        Assert.True(current.IsConnected);
        Assert.False(stale.Applied);
        Assert.True(stale.IsConnected);
        Assert.Equal("Connected", stale.VisualState);
        Assert.Equal(10, stale.LastAppliedProbeId);
    }
}
