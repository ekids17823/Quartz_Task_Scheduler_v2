using Scheduler.Api.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class TrayDisplayTests
{
    [Fact]
    public void m5_InstanceTitleUsesBoundPortAndFolder()
    {
        Assert.Equal("Quartz Task Scheduler API :5197（備份API）", TrayApplicationService.BuildInstanceTitle(
            new[] { "http://127.0.0.1:5197" }, @"D:\Scheduler\備份API\"));
    }

    [Fact]
    public void m5_InstanceTitleUsesFirstBoundAddress()
    {
        Assert.Equal("Quartz Task Scheduler API :5296（報表API）", TrayApplicationService.BuildInstanceTitle(
            new[] { "http://[::]:5296", "https://localhost:5297" }, @"D:\Scheduler\報表API"));
    }

    [Fact]
    public void m5_InstanceTitleOnlyTrimsFolderToNotifyIconLimit()
    {
        const string prefix = "Quartz Task Scheduler API :65535（";
        string folder = new('資', 200);
        string title = TrayApplicationService.BuildInstanceTitle(
            new[] { "http://127.0.0.1:65535" }, Path.Combine(@"D:\Scheduler", folder));
        Assert.Equal(prefix + new string('資', 127 - prefix.Length - 1) + "）", title);

        using var icon = new System.Windows.Forms.NotifyIcon { Text = title };
        Assert.Equal(title, icon.Text);
    }
}
