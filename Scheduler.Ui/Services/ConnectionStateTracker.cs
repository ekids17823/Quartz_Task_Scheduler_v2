namespace Scheduler.Ui.Services;

public sealed record ConnectionStateUpdate(
    bool Applied,
    bool IsConnected,
    string VisualState,
    string StatusText,
    int ConsecutiveFailures,
    long LastAppliedProbeId,
    string LastUpdatedText = "");

public sealed class ConnectionStateTracker
{
    private readonly int _offlineFailureThreshold;
    private long _lastAppliedProbeId;
    private int _consecutiveFailures;
    private int _jobsRefreshConsecutiveFailures;
    private bool _hasConnectedSuccessfully;
    private bool _isConnected;
    private string _visualState = "Checking";
    private string _statusText = "連線中...";
    private string _lastUpdatedText = string.Empty;

    public ConnectionStateTracker(int offlineFailureThreshold = 3)
    {
        if (offlineFailureThreshold < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(offlineFailureThreshold));
        }

        _offlineFailureThreshold = offlineFailureThreshold;
    }

    public ConnectionStateUpdate ApplySuccess(long probeId)
    {
        if (probeId < _lastAppliedProbeId)
        {
            return Snapshot(applied: false);
        }

        _lastAppliedProbeId = probeId;
        _consecutiveFailures = 0;
        _hasConnectedSuccessfully = true;
        _isConnected = true;
        if (_jobsRefreshConsecutiveFailures >= 3)
        {
            _visualState = "Degraded";
            _statusText = "已連線（資料更新失敗）";
        }
        else
        {
            _visualState = "Connected";
            _statusText = "已連線";
        }
        return Snapshot(applied: true);
    }

    public ConnectionStateUpdate ApplyJobsRefreshSuccess(DateTimeOffset updatedAtLocal)
    {
        _jobsRefreshConsecutiveFailures = 0;
        _lastUpdatedText = $"最後更新 {updatedAtLocal:HH:mm:ss}";
        if (_isConnected && _consecutiveFailures == 0)
        {
            _visualState = "Connected";
            _statusText = "已連線";
        }

        return Snapshot(applied: true);
    }

    public ConnectionStateUpdate ApplyJobsRefreshFailure()
    {
        _jobsRefreshConsecutiveFailures++;
        if (_isConnected && _consecutiveFailures == 0 && _jobsRefreshConsecutiveFailures >= 3)
        {
            _visualState = "Degraded";
            _statusText = "已連線（資料更新失敗）";
        }

        return Snapshot(applied: true);
    }

    public ConnectionStateUpdate ApplyFailure(long probeId)
    {
        if (probeId < _lastAppliedProbeId)
        {
            return Snapshot(applied: false);
        }

        _lastAppliedProbeId = probeId;
        _consecutiveFailures++;
        if (_consecutiveFailures >= _offlineFailureThreshold)
        {
            _isConnected = false;
            _visualState = "Disconnected";
            _statusText = "未連線";
            return Snapshot(applied: true);
        }

        _visualState = "Degraded";
        if (_hasConnectedSuccessfully)
        {
            _isConnected = true;
            _statusText = $"連線不穩定 ({_consecutiveFailures}/{_offlineFailureThreshold})";
        }
        else
        {
            _isConnected = false;
            _statusText = $"連線中... ({_consecutiveFailures}/{_offlineFailureThreshold})";
        }

        return Snapshot(applied: true);
    }

    private ConnectionStateUpdate Snapshot(bool applied)
    {
        return new ConnectionStateUpdate(
            applied,
            _isConnected,
            _visualState,
            _statusText,
            _consecutiveFailures,
            _lastAppliedProbeId,
            _lastUpdatedText);
    }
}
