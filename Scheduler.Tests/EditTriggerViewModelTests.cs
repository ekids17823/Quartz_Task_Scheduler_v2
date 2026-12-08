using System.Net;
using System.Net.Http.Json;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public class EditTriggerViewModelTests
{
    [Fact]
    public void R18_WeeklyWithoutDays_AndMonthlyLastWithOtherDays_AreRejected()
    {
        var weeklyVm = new EditTriggerViewModel
        {
            IsOneTime = false,
            IsWeekly = true
        };
        Assert.NotNull(weeklyVm.ValidateInput());

        var monthlyVm = new EditTriggerViewModel
        {
            IsOneTime = false,
            IsMonthly = true,
            IsMonthlyModeDays = true
        };
        monthlyVm.MonthDaysList.First(d => d.Value == "1").IsSelected = true;
        monthlyVm.MonthDaysList.First(d => d.Value == "L").IsSelected = true;
        Assert.NotNull(monthlyVm.ValidateInput());

        var monthlyNoMonthsVm = new EditTriggerViewModel
        {
            IsOneTime = false,
            IsMonthly = true,
            IsMonthlyModeDays = true
        };
        foreach (var m in monthlyNoMonthsVm.MonthsList) m.IsSelected = false;
        Assert.NotNull(monthlyNoMonthsVm.ValidateInput());

        var invalidNumbersVm = new EditTriggerViewModel
        {
            IsOneTime = false,
            IsInterval = true,
            IntervalValue = 0
        };
        Assert.NotNull(invalidNumbersVm.ValidateInput());
    }
}
