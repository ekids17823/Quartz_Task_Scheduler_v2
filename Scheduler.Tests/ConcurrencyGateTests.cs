using Quartz;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class ConcurrencyGateTests
{
    [Fact]
    public async Task R11_DoNotStart_ConcurrentTriggers_OneExecutesAndOneSkips()
    {
        var gate = new JobConcurrencyGate();
        var jobKey = new JobKey("ConcurrentJob", "GateTests");
        using var startBarrier = new Barrier(2);

        var t1 = Task.Run(async () =>
        {
            startBarrier.SignalAndWait();
            return await gate.EnterAsync(jobKey, "inst-1", "corr-1", "DoNotStart", _ => Task.CompletedTask);
        });
        var t2 = Task.Run(async () =>
        {
            startBarrier.SignalAndWait();
            return await gate.EnterAsync(jobKey, "inst-2", "corr-2", "DoNotStart", _ => Task.CompletedTask);
        });

        var results = await Task.WhenAll(t1, t2);
        Assert.Equal(1, results.Count(r => r.Allowed));
        Assert.Equal(1, results.Count(r => !r.Allowed && !string.IsNullOrEmpty(r.BlockingCorrelationId)));

        gate.Exit(jobKey, "inst-1");
        gate.Exit(jobKey, "inst-2");
        Assert.Equal(0, gate.TrackedSlotCount);
    }

    [Fact]
    public async Task R11_StopExisting_WaitsForOldInstanceBeforeStartingNew()
    {
        var gate = new JobConcurrencyGate();
        var jobKey = new JobKey("StopExistingJob", "GateTests");

        var first = await gate.EnterAsync(jobKey, "old-1", "corr-old", "StopExisting", _ => Task.CompletedTask);
        Assert.True(first.Allowed);

        bool oldExitedBeforeNewAllowed = false;
        var secondTask = Task.Run(async () =>
        {
            var res = await gate.EnterAsync(
                jobKey,
                "new-2",
                "corr-new",
                "StopExisting",
                async oldId =>
                {
                    Assert.Equal("old-1", oldId);
                    await Task.Delay(80);
                    oldExitedBeforeNewAllowed = true;
                    gate.Exit(jobKey, oldId);
                },
                TimeSpan.FromSeconds(5));
            return res;
        });

        var second = await secondTask;
        Assert.True(second.Allowed);
        Assert.False(second.StopExistingTimedOut);
        Assert.True(oldExitedBeforeNewAllowed);

        gate.Exit(jobKey, "new-2");
        Assert.Equal(0, gate.TrackedSlotCount);
    }

    [Fact]
    public async Task R11_GateCleanup_NoLeakedEntriesAfter100Runs()
    {
        var gate = new JobConcurrencyGate();
        var jobKey = new JobKey("LeakTestJob", "GateTests");

        for (int i = 0; i < 100; i++)
        {
            var fireId = $"inst-{i}";
            var res = await gate.EnterAsync(jobKey, fireId, $"corr-{i}", "DoNotStart", _ => Task.CompletedTask);
            Assert.True(res.Allowed);
            gate.Exit(jobKey, fireId);
        }

        Assert.Equal(0, gate.GetActiveCount(jobKey));
        Assert.Equal(0, gate.TrackedSlotCount);
    }
}
