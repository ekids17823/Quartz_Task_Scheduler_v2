using System.Collections;
using System.Reflection;
using Microsoft.Win32;
using Xunit;

namespace Scheduler.Tests;

public sealed class HostLifetimeTests
{
    [Fact]
    public void c4c_UnsubscribesSessionEnding()
    {
        // 只讀 .NET 8 的訂閱數，不引發 Windows 登出事件。
        int before = SubscriptionCount();
        using (var host = new JobsApiIntegrationFixture())
            Assert.True(SubscriptionCount() > before);

        Assert.True(SpinWait.SpinUntil(() => SubscriptionCount() == before, TimeSpan.FromSeconds(5)));
    }

    private static int SubscriptionCount()
    {
        static object? Field(string name) => typeof(SystemEvents)
            .GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);

        lock (Field("s_eventLockObject")!)
        {
            var handlers = (IDictionary?)Field("s_handlers");
            return (handlers?[Field("s_onSessionEndingEvent")!] as ICollection)?.Count ?? 0;
        }
    }
}
