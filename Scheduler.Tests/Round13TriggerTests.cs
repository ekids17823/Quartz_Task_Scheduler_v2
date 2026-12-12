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
