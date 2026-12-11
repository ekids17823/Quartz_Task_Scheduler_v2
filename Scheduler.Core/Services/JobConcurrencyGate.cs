using System.Collections.Concurrent;
using Quartz;

namespace Scheduler.Core.Services;

public sealed record ConcurrencyEnterResult(bool Allowed, string? BlockingCorrelationId, bool StopExistingTimedOut);

public sealed record InterruptContextInfo(string Source, string? TriggeredByCorrelationId);

/// <summary>
/// 控制同一個 Job 的並發執行檢查與 StopExisting 等待機制，消除同時觸發時的競態。
/// </summary>
public sealed class JobConcurrencyGate
{
    private sealed class RunningInstance
    {
        public RunningInstance(string fireInstanceId, string correlationId)
        {
            FireInstanceId = fireInstanceId;
            CorrelationId = correlationId;
        }

        public string FireInstanceId { get; }
        public string CorrelationId { get; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? InterruptSource { get; set; }
        public string? InterruptedByCorrelationId { get; set; }
    }

    private sealed class JobSlot
    {
        public object Sync { get; } = new();
        public Dictionary<string, RunningInstance> Active { get; } = new();
        public bool Disposed { get; set; }
    }

    private readonly ConcurrentDictionary<JobKey, JobSlot> _slots = new();

    public async Task<ConcurrencyEnterResult> EnterAsync(
        JobKey jobKey,
        string fireInstanceId,
        string correlationId,
        string concurrencyRule,
        Func<string, Task> interruptAsync,
        TimeSpan? stopWaitTimeout = null)
    {
        List<RunningInstance>? toInterrupt = null;

        while (true)
        {
            var slot = _slots.GetOrAdd(jobKey, _ => new JobSlot());
            lock (slot.Sync)
            {
                if (slot.Disposed)
                {
                    continue;
                }

                if (string.Equals(concurrencyRule, "DoNotStart", StringComparison.Ordinal) && slot.Active.Count > 0)
                {
                    var blocking = slot.Active.Values.First();
                    return new ConcurrencyEnterResult(false, blocking.CorrelationId, false);
                }

                if (string.Equals(concurrencyRule, "StopExisting", StringComparison.Ordinal) && slot.Active.Count > 0)
                {
                    toInterrupt = slot.Active.Values.ToList();
                    foreach (var old in toInterrupt)
                    {
                        old.InterruptSource = "並發規則 (StopExisting)";
                        old.InterruptedByCorrelationId = correlationId;
                    }
                }

                slot.Active[fireInstanceId] = new RunningInstance(fireInstanceId, correlationId);
                break;
            }
        }

        bool timedOut = false;
        if (toInterrupt is { Count: > 0 })
        {
            foreach (var old in toInterrupt)
            {
                try
                {
                    await interruptAsync(old.FireInstanceId);
                }
                catch
                {
                }
            }

            var waitTimeout = stopWaitTimeout ?? TimeSpan.FromSeconds(15);
            try
            {
                await Task.WhenAll(toInterrupt.Select(o => o.Completion.Task)).WaitAsync(waitTimeout);
            }
            catch (TimeoutException)
            {
                timedOut = true;
            }
        }

        return new ConcurrencyEnterResult(true, null, timedOut);
    }

    public void MarkManualInterrupt(JobKey jobKey)
    {
        if (!_slots.TryGetValue(jobKey, out var slot))
        {
            return;
        }

        lock (slot.Sync)
        {
            foreach (var inst in slot.Active.Values)
            {
                inst.InterruptSource ??= "使用者手動結束";
            }
        }
    }

    public InterruptContextInfo? GetInterruptInfo(JobKey jobKey, string fireInstanceId)
    {
        if (!_slots.TryGetValue(jobKey, out var slot))
        {
            return null;
        }

        lock (slot.Sync)
        {
            if (slot.Active.TryGetValue(fireInstanceId, out var inst) && !string.IsNullOrWhiteSpace(inst.InterruptSource))
            {
                return new InterruptContextInfo(inst.InterruptSource, inst.InterruptedByCorrelationId);
            }
        }

        return null;
    }

    public void Exit(JobKey jobKey, string fireInstanceId)
    {
        if (!_slots.TryGetValue(jobKey, out var slot))
        {
            return;
        }

        RunningInstance? removed = null;
        lock (slot.Sync)
        {
            if (slot.Active.Remove(fireInstanceId, out removed))
            {
                if (slot.Active.Count == 0)
                {
                    slot.Disposed = true;
                    _slots.TryRemove(new KeyValuePair<JobKey, JobSlot>(jobKey, slot));
                }
            }
        }

        removed?.Completion.TrySetResult();
    }

    public int GetActiveCount(JobKey? jobKey = null)
    {
        if (jobKey != null)
        {
            if (!_slots.TryGetValue(jobKey, out var slot))
            {
                return 0;
            }

            lock (slot.Sync)
            {
                return slot.Active.Count;
            }
        }

        return _slots.Values.Sum(s =>
        {
            lock (s.Sync)
            {
                return s.Active.Count;
            }
        });
    }

    public void RemoveIfIdle(JobKey jobKey)
    {
        if (!_slots.TryGetValue(jobKey, out var slot))
        {
            return;
        }

        lock (slot.Sync)
        {
            if (slot.Active.Count == 0)
            {
                slot.Disposed = true;
                _slots.TryRemove(new KeyValuePair<JobKey, JobSlot>(jobKey, slot));
            }
        }
    }

    public int TrackedSlotCount => _slots.Count;
}
