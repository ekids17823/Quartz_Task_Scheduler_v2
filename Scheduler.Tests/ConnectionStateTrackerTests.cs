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

    [Fact]
    public void N07_JobsRefreshConsecutiveFailures_ShowsDegradedDataRefreshFailure()
    {
        var tracker = new ConnectionStateTracker(offlineFailureThreshold: 3);
        tracker.ApplySuccess(1);

        var firstFail = tracker.ApplyJobsRefreshFailure();
        var secondFail = tracker.ApplyJobsRefreshFailure();
        Assert.Equal("Connected", firstFail.VisualState);
        Assert.Equal("Connected", secondFail.VisualState);

        var thirdFail = tracker.ApplyJobsRefreshFailure();
        Assert.True(thirdFail.IsConnected);
        Assert.Equal("Degraded", thirdFail.VisualState);
        Assert.Equal("已連線（資料更新失敗）", thirdFail.StatusText);

        var healthProbe = tracker.ApplySuccess(2);
        Assert.Equal("Degraded", healthProbe.VisualState);
        Assert.Equal("已連線（資料更新失敗）", healthProbe.StatusText);

        var refreshedAt = new DateTimeOffset(2026, 12, 8, 14, 30, 5, TimeSpan.FromHours(8));
        var recovered = tracker.ApplyJobsRefreshSuccess(refreshedAt);
        Assert.True(recovered.IsConnected);
        Assert.Equal("Connected", recovered.VisualState);
        Assert.Equal("已連線", recovered.StatusText);
        Assert.Equal("最後更新 14:30:05", recovered.LastUpdatedText);
    }
}
