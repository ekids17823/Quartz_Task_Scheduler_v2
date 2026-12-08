using System.Net;
using System.Net.Http.Json;
using Scheduler.Core.Models;
using Scheduler.Ui.Services;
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

    [Fact]
    public void R13_JobItemViewModel_NextFireTimePicksEarliestAcrossMultipleTriggers()
    {
        var t1 = new DateTime(2026, 12, 10, 12, 0, 0);
        var t2 = new DateTime(2026, 12, 9, 8, 0, 0);
        var vm = new JobItemViewModel();
        vm.UpdateFromInfo(new JobInfo
        {
            JobName = "MultiTriggerJob",
            JobGroup = "G1",
            State = "就緒",
            Triggers = new List<TriggerDto>
            {
                new() { TriggerName = "T1", TriggerGroup = "G1", NextFireTime = null },
                new() { TriggerName = "T2", TriggerGroup = "G1", NextFireTime = t1 },
                new() { TriggerName = "T3", TriggerGroup = "G1", NextFireTime = t2 }
            }
        });

        Assert.Equal(t2, vm.NextFireTime);
    }

    [Fact]
    public void R14_SharedApiService_ReusedAcrossViewModels()
    {
        using var sharedApiService = new SchedulerApiService();
        var mainVm = new MainViewModel(sharedApiService);
        var addVm = new AddJobViewModel(null, sharedApiService);
        var editVm = new EditTriggerViewModel(null, sharedApiService);

        Assert.Same(sharedApiService, mainVm.ApiService);
        Assert.Same(sharedApiService, addVm.ApiService);
        Assert.Same(sharedApiService, editVm.ApiService);
    }
}
