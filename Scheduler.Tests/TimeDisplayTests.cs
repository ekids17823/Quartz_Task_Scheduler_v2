using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public class TimeDisplayTests
{
    [Theory]
    [InlineData(null, null, "於 2026/02/03 09:05 執行一次")]
    [InlineData(null, 5, "從 2026/02/03 09:05 啟動循環")]
    [InlineData("0 5 9 * * ?", null, "每天的 09:05")]
    [InlineData("45 44 14 1/2 * ?", null, "每隔 2 天的 14:44:45")]
    [InlineData("0 0 0 ? * MON", null, "星期一 的 00:00")]
    [InlineData("7 5 9 15 * ?", null, "第 15 天 的 09:05:07")]
    [InlineData("0 30 12 ? * SUN#1", null, "第一個 星期日 的 12:30")]
    [InlineData("0 5 9 ? * FRIL", null, "最後一個 星期五 的 09:05")]
    public void u22_TriggerSummary(string? cron, int? repeat, string text)
    {
        var trigger = new TriggerDto
        {
            StartAt = new DateTimeOffset(new DateTime(2026, 2, 3, 9, 5, 0, DateTimeKind.Local)).ToUniversalTime(),
            CronExpression = cron, RepeatInterval = repeat
        };
        var summary = TriggerDescriptionHelper.GetDescription(trigger);
        Assert.Contains("2026/02/03", summary);
        Assert.Contains(text, summary);
        Assert.DoesNotContain("09:05:00", summary);
        if (cron == null)
        {
            trigger.StartAt = trigger.StartAt?.AddSeconds(8);
            Assert.Contains("09:05:08", trigger.HumanDescription);
        }
    }

    [Fact]
    public void u22_StartupAndCustom()
    {
        Assert.Equal("API 啟動時（延遲 30 秒）", new TriggerDto { UiTabType = "OnStartup" }.HumanDescription);
        Assert.Equal("自訂排程 (custom)", new TriggerDto { CronExpression = "custom" }.HumanDescription);
    }

    [Theory]
    [InlineData(SchedulerEventIds.ActionCompleted, "已成功完成工作")]
    [InlineData(SchedulerEventIds.ActionFailed, "未能順利完成工作")]
    public void u22_LocalTimeAndDescriptions(int eventId, string result)
    {
        var local = new DateTime(2026, 2, 3, 14, 44, 45, DateTimeKind.Local);
        const string expected = "2026/02/03 14:44:45";
        var entry = new JobLogEntry { FireTimeUtc = local.ToUniversalTime(), EventId = eventId, JobName = "備份" };
        var single = new JobLogEntryViewModel(entry);
        var cross = new CrossJobLogEntryViewModel(entry);
        var audit = new AuditLogEntry { EventTimeUtc = entry.FireTimeUtc, Description = "下午 2:44" };
        Assert.StartsWith(expected, JobItemViewModel.FormatNextFireTimeDisplay(local, local.AddMinutes(-1)));
        Assert.Equal(expected, single.EventTime);
        Assert.Equal(expected, cross.EventTime);
        Assert.Equal(expected, new SystemLogEntryViewModel(audit).EventTime);
        Assert.Equal("下午 2:44", audit.Description);
        Assert.StartsWith($"工作排程器於 {expected} {result}", single.Description);
        Assert.Equal(single.Description, cross.Description);
    }
}
