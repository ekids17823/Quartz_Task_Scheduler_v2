using Microsoft.AspNetCore.Mvc;
using Quartz;
using Scheduler.Api.Controllers;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public class Round13TriggerTests
{
    [Theory]
    [InlineData(1, "Second", 1)]
    [InlineData(365, "Day", 31536000)]
    [InlineData(1, "Minute", 60)]
    public void c1b_IntervalSummary(int value, string unit, int seconds)
    {
        var dto = new TriggerDto { TriggerName = "repeat", TriggerGroup = "test",
            RepeatInterval = unit == "Minute" ? null : value, RepeatIntervalUnit = unit,
            RepeatIntervalMinutes = unit == "Minute" ? value : null };
        var trigger = new TriggerFactory().BuildForCreate(new JobKey("test"), dto, false)!;
        Assert.Equal(trigger.StartTimeUtc.AddSeconds(seconds), trigger.GetFireTimeAfter(trigger.StartTimeUtc));
        Assert.DoesNotContain("執行一次", dto.HumanDescription);
    }

    [Theory]
    [InlineData("0 0 9 ? * 2/2")]
    [InlineData("0 0 9 * * ? 2032")]
    [InlineData("0 0 9,18 * * ?")]
    public void c1c_RejectLossyRepeat(string expression)
    {
        Assert.True(CronExpression.IsValidExpression(expression));
        Assert.Throws<ArgumentException>(() => TriggerValidationHelper.ValidateTrigger(new TriggerDto
        {
            TriggerName = "repeat", TriggerGroup = "test", CronExpression = expression, RepeatInterval = 10
        }));
    }

    [Theory]
    [InlineData("29 FEB ? 2032", "2032 年")]
    [InlineData("LW * ?", "最後一個工作日")]
    [InlineData("15W * ?", "最接近 15 日")]
    [InlineData("L * ?", "最後一天")]
    [InlineData("? * MON#2", "第二個 星期一")]
    public void c1a_CalendarSummaryAndPreview(string rule, string expected)
    {
        var start = new DateTimeOffset(2031, 12, 31, 19, 0, 0, TimeSpan.Zero);
        var dto = new TriggerDto { TriggerGroup = "test", TriggerName = "calendar",
            StartAt = start, CronExpression = $"7 30 9 {rule}" };
        var cron = new CronExpression(dto.CronExpression) { TimeZone = TimeZoneInfo.Local };
        var result = new TriggersController(new TriggerFactory()).Preview(new() { Trigger = dto, Count = 1 });
        var preview = Assert.IsType<TriggerPreviewResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var next = Assert.Single(preview.NextFireTimesUtc);
        Assert.Equal(cron.GetNextValidTimeAfter(start), next);
        Assert.Equal(next.ToLocalTime().DateTime, Assert.Single(preview.NextFireTimesLocal));
        Assert.Contains("09:30:07", dto.HumanDescription);
        Assert.Contains(expected, dto.HumanDescription);
    }
}
