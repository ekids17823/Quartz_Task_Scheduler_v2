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

    [Fact]
    public void w2_CustomSummary()
    {
        var dto = new TriggerDto { CronExpression = "JAN-MAR MON-FRI" };
        Assert.Equal("自訂排程 (一月-三月 星期一-星期五)", dto.HumanDescription);
    }

    [Theory]
    [InlineData("? * MON-FRI", "星期一至星期五")]
    [InlineData("? * 2-6", "星期一至星期五")]
    [InlineData("? * MON,WED,FRI", "星期一、星期三、星期五")]
    [InlineData("? * MON,TUE", "星期一、星期二")]
    [InlineData("? * mon-wed,FRI", "星期一至星期三、星期五")]
    [InlineData("? * FRI-SUN", "星期五至星期日")]
    [InlineData("? * 1-7", "每天")]
    [InlineData("? * MON#2", "第二個 星期一")]
    [InlineData("? * 6L", "最後一個 星期五")]
    [InlineData("? jan-mar,DEC friL", "一月至三月、十二月 的 最後一個 星期五")]
    [InlineData("1 1-3,JUN ?", "一月至三月、六月")]
    [InlineData("? APR-AUG MON-FRI", "四月至八月，每個星期的 星期一至星期五")]
    [InlineData("1 JAN,FEB,MAR,APR,MAY,JUN,JUL,AUG,SEP,OCT,NOV,DEC ?", "九月、十月、十一月、十二月")]
    public void w2_ChineseSummary(string fields, string expected)
    {
        var dto = new TriggerDto { CronExpression = $"0 30 7 {fields}" };
        Assert.Contains(expected, dto.HumanDescription);
        Assert.DoesNotMatch("[a-zA-Z]", dto.HumanDescription);
        Assert.EndsWith("07:30", dto.HumanDescription);
    }
}
