using Quartz;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public class CronDaysTests
{
    [Theory]
    [InlineData("SUN,MON,TUE,WED,THU,FRI,SAT", "0123456")]
    [InlineData("1,2,3,4,5,6,7", "0123456")]
    [InlineData("MON-FRI", "12345")]
    [InlineData("2-6", "12345")]
    [InlineData("mOn-WeD,FRI,3", "1235")]
    [InlineData("SAT-SUN", "06")]
    [InlineData("6-2", "0156")]
    [InlineData("*", "0123456")]
    [InlineData("?", "0123456")]
    public void w1_Parse(string field, string expected) =>
        Assert.Equal(expected, string.Concat(CronDays.Parse(field).Select(d => (int)d)));

    [Theory]
    [InlineData("MON-FRI", null)]
    [InlineData("MON-FRI", 15)]
    [InlineData("2-6", 15)]
    [InlineData("mon-wed,FRI", 15)]
    public void w1_NextFire(string field, int? repeat)
    {
        var monday = new DateTimeOffset(new DateTime(2030, 1, 7, 7, 30, 0, DateTimeKind.Local));
        var dto = new TriggerDto
        {
            TriggerName = "range", TriggerGroup = "tests", StartAt = monday,
            CronExpression = $"0 30 7 ? * {field}", WeeklyInterval = 2, RepeatInterval = repeat
        };
        var trigger = new TriggerFactory().BuildForCreate(new JobKey("job"), dto, false, monday.AddDays(-1))!;
        var anchor = WeeklyIntervalHelper.ResolveAnchorSunday(trigger.JobDataMap, monday);
        Assert.False(WeeklyIntervalHelper.IsActiveWeek(anchor, 2, monday.AddDays(7)));
        foreach (int offset in new[] { 1, 2, 3, 15 })
        {
            var day = monday.AddDays(offset);
            var next = trigger.GetFireTimeAfter(day.AddMinutes(-1));
            Assert.Equal(field.Contains(',') && offset == 3 ? day.AddDays(1) : day, next);
            Assert.True(WeeklyIntervalHelper.IsActiveWeek(anchor, 2, next!.Value));
        }
    }
}
