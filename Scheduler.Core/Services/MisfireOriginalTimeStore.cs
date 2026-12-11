using System.Collections.Concurrent;
using Quartz;

namespace Scheduler.Core.Services;

/// <summary>
/// 於記憶體中記錄每個觸發器發生 Misfire 當下原本的排定時間，供補跑執行檢核補跑時間窗 (331) 時取用。
/// </summary>
public sealed class MisfireOriginalTimeStore
{
    private readonly ConcurrentDictionary<TriggerKey, DateTimeOffset> _missedTimes = new();

    public void Record(TriggerKey triggerKey, DateTimeOffset originalScheduledTimeUtc)
    {
        _missedTimes[triggerKey] = originalScheduledTimeUtc;
    }

    public bool TryConsume(TriggerKey triggerKey, out DateTimeOffset originalScheduledTimeUtc)
    {
        return _missedTimes.TryRemove(triggerKey, out originalScheduledTimeUtc);
    }

    public void Remove(TriggerKey triggerKey)
    {
        _missedTimes.TryRemove(triggerKey, out _);
    }
}
