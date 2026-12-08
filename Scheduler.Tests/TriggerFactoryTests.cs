using Quartz;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public class TriggerFactoryTests
{
    private readonly TriggerFactory _factory = new();
    private readonly JobKey _jobKey = new("TestJob", "TestGroup");

    [Fact]
    public void BuildForCreate_OneTimePastWithoutMisfire_ReturnsNull()
    {
        var now = new DateTimeOffset(2026, 4, 29, 10, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "PastOnce",
            TriggerGroup = "TestGroup",
            StartAt = now.AddMinutes(-5)
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        Assert.Null(trigger);
    }

    [Fact]
    public void BuildForCreate_IntervalWithoutMisfire_StartsAtNextFutureFire()
    {
        var now = new DateTimeOffset(2026, 4, 29, 10, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "Interval",
            TriggerGroup = "TestGroup",
            StartAt = now.AddMinutes(-10),
            RepeatInterval = 5,
            RepeatIntervalUnit = "Minute"
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        Assert.NotNull(trigger);
        Assert.True(trigger.StartTimeUtc > now);
        Assert.True(trigger.StartTimeUtc >= now.AddMinutes(5));
    }

    [Fact]
    public void BuildForCreate_IntervalWithMisfire_AlignsToNextFutureFireWithoutImmediateExecution()
    {
        var now = new DateTimeOffset(2026, 4, 29, 10, 1, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "IntervalCatchUp",
            TriggerGroup = "TestGroup",
            StartAt = new DateTimeOffset(2026, 4, 29, 8, 0, 0, TimeSpan.Zero),
            RepeatInterval = 5,
            RepeatIntervalUnit = "Minute"
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: true, now);

        Assert.NotNull(trigger);
        Assert.Equal(new DateTimeOffset(2026, 4, 29, 10, 5, 0, TimeSpan.Zero), trigger!.StartTimeUtc);
    }

    [Fact]
    public void BuildForResume_IgnoresMissedDisabledTime_AndStartsInFuture()
    {
        var now = new DateTimeOffset(2026, 4, 29, 10, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "ResumeInterval",
            TriggerGroup = "TestGroup",
            StartAt = now.AddHours(-1),
            RepeatInterval = 1,
            RepeatIntervalUnit = "Minute"
        };

        var trigger = _factory.BuildForResume(_jobKey, triggerDto, misfireActionFireAndProceed: true, now);

        Assert.NotNull(trigger);
        Assert.True(trigger.StartTimeUtc > now);
    }

    [Fact]
    public void BuildForCreate_WeeklyTrigger_PreservesWeeklyIntervalJobData()
    {
        var now = new DateTimeOffset(2026, 4, 29, 10, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "Weekly",
            TriggerGroup = "TestGroup",
            StartAt = now,
            CronExpression = "0 0 10 ? * MON,WED",
            WeeklyInterval = 2
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        Assert.NotNull(trigger);
        Assert.Equal("2", trigger.JobDataMap.GetString("WeeklyInterval"));
    }

    [Fact]
    public void BuildForCreate_CronWithRepeat_UsesDailyTimeIntervalTrigger()
    {
        var now = new DateTimeOffset(2026, 4, 29, 8, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "DailyRepeat",
            TriggerGroup = "TestGroup",
            StartAt = now,
            CronExpression = "0 0 9 * * ?",
            RepeatInterval = 5,
            RepeatIntervalUnit = "Minute",
            RepeatDuration = 1,
            RepeatDurationUnit = "Hour"
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        Assert.IsAssignableFrom<IDailyTimeIntervalTrigger>(trigger);
    }

    [Fact]
    public void R03_IntervalDayUnit_FiresEvery24Hours()
    {
        var now = new DateTimeOffset(2026, 4, 29, 8, 0, 0, TimeSpan.Zero);
        var startAt = new DateTimeOffset(2026, 4, 30, 9, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "IntervalDay",
            TriggerGroup = "TestGroup",
            StartAt = startAt,
            RepeatInterval = 1,
            RepeatIntervalUnit = "Day",
            UiTabType = "Interval"
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(trigger);
        var fireTimes = TriggerUtils.ComputeFireTimes(operable, null, 3);
        Assert.Equal(3, fireTimes.Count);
        Assert.Equal(TimeSpan.FromHours(24), fireTimes[1] - fireTimes[0]);
        Assert.Equal(TimeSpan.FromHours(24), fireTimes[2] - fireTimes[1]);
    }

    [Theory]
    [InlineData("Second", 30, 30)]
    [InlineData("Minute", 5, 300)]
    [InlineData("Hour", 2, 7200)]
    public void R03_IntervalUnits_SecondMinuteHour_WorkCorrectly(string unit, int value, int expectedSeconds)
    {
        var now = new DateTimeOffset(2026, 4, 29, 8, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = $"Interval_{unit}",
            TriggerGroup = "TestGroup",
            StartAt = now.AddMinutes(1),
            RepeatInterval = value,
            RepeatIntervalUnit = unit,
            UiTabType = "Interval"
        };

        var trigger = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now);

        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(trigger);
        var fireTimes = TriggerUtils.ComputeFireTimes(operable, null, 2);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), fireTimes[1] - fireTimes[0]);
    }

    [Fact]
    public void R03_UnknownRepeatIntervalUnit_ThrowsArgumentException()
    {
        var now = new DateTimeOffset(2026, 4, 29, 8, 0, 0, TimeSpan.Zero);
        var triggerDto = new TriggerDto
        {
            TriggerName = "UnknownUnit",
            TriggerGroup = "TestGroup",
            StartAt = now.AddMinutes(1),
            RepeatInterval = 1,
            RepeatIntervalUnit = "Week",
            UiTabType = "Interval"
        };

        Assert.Throws<ArgumentException>(() =>
            _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now));
    }

    [Fact]
    public void R03_TriggerDescriptionHelper_DayUnitDisplaysTian()
    {
        var dto = new TriggerDto
        {
            StartAt = new DateTimeOffset(2026, 4, 30, 9, 0, 0, TimeSpan.FromHours(8)),
            RepeatInterval = 2,
            RepeatIntervalUnit = "Day",
            UiTabType = "Interval"
        };

        Assert.Contains("每 2 天", dto.HumanDescription);
    }

    [Fact]
    public void R10_OneTimeWithoutMisfire_UpdateAfterMisfire_ReturnsNullNextFireTime()
    {
        var futureStart = DateTimeOffset.UtcNow.AddHours(1);
        var triggerDto = new TriggerDto
        {
            TriggerName = "OneTimeNoMisfire",
            TriggerGroup = "TestGroup",
            StartAt = futureStart,
            UiTabType = "OneTime"
        };

        // 模擬當初在過去時間建立好了（假設 now 在未來一小時前），現在模擬錯過 1 小時後觸發 misfire 更新
        var built = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now: futureStart.AddMinutes(-10));
        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(built);
        operable.StartTimeUtc = DateTimeOffset.UtcNow.AddHours(-1);
        operable.SetNextFireTimeUtc(DateTimeOffset.UtcNow.AddHours(-1));

        operable.UpdateAfterMisfire(null);

        Assert.Null(operable.GetNextFireTimeUtc());
    }

    [Fact]
    public void R08_IntervalWithMisfire_UpdateAfterMisfire_FiresOnceNowThenNextInterval()
    {
        var start = DateTimeOffset.UtcNow.AddMinutes(5);
        var triggerDto = new TriggerDto
        {
            TriggerName = "IntervalMisfire",
            TriggerGroup = "TestGroup",
            StartAt = start,
            RepeatInterval = 1,
            RepeatIntervalUnit = "Minute",
            UiTabType = "Interval"
        };

        var built = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: true, now: DateTimeOffset.UtcNow);
        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(built);

        var twoHoursAgo = DateTimeOffset.UtcNow.AddHours(-2);
        operable.StartTimeUtc = twoHoursAgo;
        operable.SetNextFireTimeUtc(twoHoursAgo);

        var beforeUpdate = DateTimeOffset.UtcNow;
        operable.UpdateAfterMisfire(null);
        var afterUpdate = DateTimeOffset.UtcNow;

        var nextFire = operable.GetNextFireTimeUtc();
        Assert.NotNull(nextFire);
        Assert.InRange(nextFire!.Value, beforeUpdate.AddSeconds(-2), afterUpdate.AddSeconds(2));

        var followingFire = operable.GetFireTimeAfter(nextFire);
        Assert.NotNull(followingFire);
        Assert.Equal(TimeSpan.FromMinutes(1), followingFire!.Value - nextFire.Value);
    }

    [Fact]
    public void R09_WeeklyAnchorDate_EditInOffWeekDoesNotFlipActiveWeek()
    {
        // 12/1 (週二，或 2026/12/1 週二) 該週週日為 2026-11-29；12/15 該週週日為 2026-12-13 (相差 2 週 => active)
        var initialStart = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8));
        var editNowInOffWeek = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.FromHours(8));

        var triggerDto = new TriggerDto
        {
            TriggerName = "BiWeekly",
            TriggerGroup = "TestGroup",
            StartAt = initialStart,
            CronExpression = "0 0 9 ? * MON",
            WeeklyInterval = 2,
            UiTabType = "Weekly"
        };

        var rebuiltAfterEdit = _factory.BuildForCreate(_jobKey, triggerDto, misfireActionFireAndProceed: false, now: editNowInOffWeek);
        Assert.NotNull(rebuiltAfterEdit);
        Assert.Equal("2026-11-29", rebuiltAfterEdit!.JobDataMap.GetString("WeeklyAnchorDate"));

        var anchorSunday = Scheduler.Core.Helpers.WeeklyIntervalHelper.ResolveAnchorSunday(rebuiltAfterEdit.JobDataMap, rebuiltAfterEdit.StartTimeUtc);
        Assert.False(Scheduler.Core.Helpers.WeeklyIntervalHelper.IsActiveWeek(anchorSunday, 2, new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8))));
        Assert.True(Scheduler.Core.Helpers.WeeklyIntervalHelper.IsActiveWeek(anchorSunday, 2, new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.FromHours(8))));
    }

    [Fact]
    public void R04_DailyInterval3Days_CrossesMonthBoundaryWithoutReset()
    {
        var now = new DateTimeOffset(2026, 1, 29, 8, 0, 0, TimeSpan.FromHours(8));
        var startAt = new DateTimeOffset(2026, 1, 30, 9, 0, 0, TimeSpan.FromHours(8));
        var dto = new TriggerDto
        {
            TriggerName = "Every3Days",
            TriggerGroup = "TestGroup",
            StartAt = startAt,
            CronExpression = "0 0 9 * * ?",
            DailyInterval = 3,
            UiTabType = "Daily"
        };

        var trigger = _factory.BuildForCreate(_jobKey, dto, misfireActionFireAndProceed: false, now: now);
        var calTrigger = Assert.IsAssignableFrom<ICalendarIntervalTrigger>(trigger);
        Assert.Equal(IntervalUnit.Day, calTrigger.RepeatIntervalUnit);
        Assert.Equal(3, calTrigger.RepeatInterval);

        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(trigger);
        var fireTimes = TriggerUtils.ComputeFireTimes(operable, null, 3);
        Assert.Equal(new DateTime(2026, 1, 30, 9, 0, 0), fireTimes[0].ToLocalTime().DateTime);
        Assert.Equal(new DateTime(2026, 2, 2, 9, 0, 0), fireTimes[1].ToLocalTime().DateTime);
        Assert.Equal(new DateTime(2026, 2, 5, 9, 0, 0), fireTimes[2].ToLocalTime().DateTime);
    }

    [Fact]
    public void R04_Legacy1SlashNCron_ParsedAndDisplayedAsDailyInterval()
    {
        var legacyDto = new TriggerDto
        {
            TriggerName = "Legacy1Slash3",
            TriggerGroup = "TestGroup",
            StartAt = new DateTimeOffset(2026, 1, 30, 9, 0, 0, TimeSpan.FromHours(8)),
            CronExpression = "0 0 9 1/3 * ?"
        };

        Assert.Contains("每隔 3 天", legacyDto.HumanDescription);

        var vm = new Scheduler.Ui.ViewModels.EditTriggerViewModel(legacyDto);
        Assert.True(vm.IsDaily);
        Assert.Equal(3, vm.DailyInterval);

        var upgraded = vm.ToDto();
        Assert.Equal(3, upgraded.DailyInterval);
        Assert.Equal("0 0 9 * * ?", upgraded.CronExpression);
        Assert.DoesNotContain("1/3", upgraded.CronExpression);
    }

    [Fact]
    public void R18_EndAtTrigger_StopsFiringAfterEndAt()
    {
        var now = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.FromHours(8));
        var startAt = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(8));
        var endAt = new DateTimeOffset(2026, 12, 8, 10, 25, 0, TimeSpan.FromHours(8));

        var vm = new Scheduler.Ui.ViewModels.EditTriggerViewModel
        {
            IsOneTime = false,
            IsInterval = true,
            IntervalValue = 10,
            IntervalUnitIndex = 0,
            StartAtDate = startAt.Date,
            StartAtTimeString = startAt.ToString("HH:mm:ss"),
            HasEndDate = true,
            EndAtDate = endAt.Date,
            EndAtTimeString = endAt.ToString("HH:mm:ss")
        };

        Assert.Null(vm.ValidateInput());
        var dto = vm.ToDto();
        var trigger = _factory.BuildForCreate(_jobKey, dto, misfireActionFireAndProceed: false, now: now);
        var operable = Assert.IsAssignableFrom<Quartz.Spi.IOperableTrigger>(trigger);

        var fireTimes = TriggerUtils.ComputeFireTimes(operable, null, 10);
        Assert.Equal(3, fireTimes.Count); // 10:00, 10:10, 10:20（10:30 超過 EndAt 10:25 不再觸發）
        Assert.All(fireTimes, ft => Assert.True(ft <= endAt));
    }

    [Fact]
    public void R09_IsActiveWeek_UsesScheduledFireTimeAcrossMidnightBoundary()
    {
        var anchorSunday = new DateTime(2026, 11, 29); // 11/29(日)~12/5(六) 為執行週
        var scheduledSatNight = new DateTimeOffset(2026, 12, 5, 23, 59, 50, TimeSpan.FromHours(8));

        Assert.True(Scheduler.Core.Helpers.WeeklyIntervalHelper.IsActiveWeek(anchorSunday, 2, scheduledSatNight));
    }

    [Fact]
    public void B3_BuildForCreate_NonOneTimeWithPastStartAndMisfire_MovesToNextFutureWithoutImmediateFire()
    {
        var tz = TimeZoneInfo.Local;
        var baseOffset = tz.GetUtcOffset(new DateTime(2026, 12, 9, 1, 10, 0));
        var editNow = new DateTimeOffset(2026, 12, 9, 1, 10, 0, baseOffset);

        // 1. 每天 01:07（StartAt 為 7 天前）於 01:10 編輯存檔（勾選補跑）-> 應移至明天 01:07
        var daily0107 = _factory.BuildForCreate(_jobKey, new TriggerDto
        {
            TriggerName = "Daily0107",
            TriggerGroup = "B3",
            StartAt = editNow.AddDays(-7).Date.AddHours(1).AddMinutes(7),
            CronExpression = "0 7 1 * * ?",
            UiTabType = "Daily"
        }, misfireActionFireAndProceed: true, now: editNow);
        Assert.NotNull(daily0107);
        Assert.True(daily0107!.StartTimeUtc > editNow);
        Assert.Equal(new DateTime(2026, 12, 10, 1, 7, 0), daily0107.GetFireTimeAfter(editNow)!.Value.ToLocalTime().DateTime);

        // 2. 每天 00:40 於 01:10 存檔 -> 應移至明天 00:40
        var daily0040 = _factory.BuildForCreate(_jobKey, new TriggerDto
        {
            TriggerName = "Daily0040",
            TriggerGroup = "B3",
            StartAt = editNow.AddDays(-7).Date.AddHours(0).AddMinutes(40),
            CronExpression = "0 40 0 * * ?",
            UiTabType = "Daily"
        }, misfireActionFireAndProceed: true, now: editNow);
        Assert.NotNull(daily0040);
        Assert.True(daily0040!.StartTimeUtc > editNow);
        Assert.Equal(new DateTime(2026, 12, 10, 0, 40, 0), daily0040.GetFireTimeAfter(editNow)!.Value.ToLocalTime().DateTime);

        // 3. CalendarInterval 每 3 天（保持自原始起點起算的相位）
        var calStart = new DateTimeOffset(2026, 12, 1, 9, 0, 0, baseOffset); // 12/1, 12/4, 12/7, 12/10...
        var cal = _factory.BuildForCreate(_jobKey, new TriggerDto
        {
            TriggerName = "Cal3Days",
            TriggerGroup = "B3",
            StartAt = calStart,
            CronExpression = "0 0 9 * * ?",
            DailyInterval = 3,
            UiTabType = "Daily"
        }, misfireActionFireAndProceed: true, now: editNow);
        Assert.NotNull(cal);
        Assert.True(cal!.StartTimeUtc > editNow);
        Assert.Equal(new DateTime(2026, 12, 10, 9, 0, 0), cal.GetFireTimeAfter(editNow)!.Value.ToLocalTime().DateTime);
    }

    [Fact]
    public void B3_BuildForCreate_OneTimeWithinGraceWindow_StillAllowsImmediateCatchUp()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var withinGrace = _factory.BuildForCreate(_jobKey, new TriggerDto
        {
            TriggerName = "OneTimeWithinGrace",
            TriggerGroup = "B3",
            StartAt = now.AddMinutes(-3),
            UiTabType = "OneTime"
        }, misfireActionFireAndProceed: true, now: now, misfireGraceMinutes: 10);

        Assert.NotNull(withinGrace);
        Assert.Equal(now.AddMinutes(-3), withinGrace!.StartTimeUtc);

        var beyondGrace = _factory.BuildForCreate(_jobKey, new TriggerDto
        {
            TriggerName = "OneTimeBeyondGrace",
            TriggerGroup = "B3",
            StartAt = now.AddMinutes(-15),
            UiTabType = "OneTime"
        }, misfireActionFireAndProceed: true, now: now, misfireGraceMinutes: 10);

        Assert.Null(beyondGrace);
    }
}
