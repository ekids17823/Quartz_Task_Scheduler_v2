using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class UpcomingScheduleTests
{
    [Fact]
    public async Task A14_UpcomingApi_ValidatesHours_CoversTriggerTypes_WeeklyInterval_AndExcludesDisabledAndStartup()
    {
        using var isolated = new JobsApiIntegrationFixture();
        var client = isolated.Client;

        // 1. hours 範圍驗證
        var zeroResp = await client.GetAsync("/api/schedule/upcoming?hours=0");
        Assert.Equal(HttpStatusCode.BadRequest, zeroResp.StatusCode);

        var overResp = await client.GetAsync("/api/schedule/upcoming?hours=169");
        Assert.Equal(HttpStatusCode.BadRequest, overResp.StatusCode);

        string tag = Guid.NewGuid().ToString("N")[..8];
        string group = $"A14_{tag}";

        // 2. 建立：每天 08:00 (Daily)、每 2 週 (WeeklyInterval=2)、每月第 2 個星期一、每月最後一天、已停用、OnStartup
        var anchorLocal = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(8)); // 週一 (Week 0)

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"Daily_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_Daily",
                    TriggerGroup = group,
                    UiTabType = "Daily",
                    DailyInterval = 1,
                    CronExpression = "0 0 8 * * ?"
                }
            }
        });

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"BiWeekly_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_BiWeekly",
                    TriggerGroup = group,
                    UiTabType = "Weekly",
                    WeeklyInterval = 2,
                    StartAt = anchorLocal,
                    CronExpression = "0 0 9 ? * MON"
                }
            }
        });

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"SecondMon_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_SecondMon",
                    TriggerGroup = group,
                    UiTabType = "Monthly",
                    CronExpression = "0 15 10 ? * MON#2"
                }
            }
        });

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"LastDay_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_LastDay",
                    TriggerGroup = group,
                    UiTabType = "Monthly",
                    CronExpression = "0 30 22 L * ?"
                }
            }
        });

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"Disabled_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_Dis",
                    TriggerGroup = group,
                    UiTabType = "Daily",
                    CronExpression = "0 * * * * ?"
                }
            }
        });
        (await client.PostAsync($"/api/jobs/{group}/Disabled_{tag}/pause", null)).EnsureSuccessStatusCode();

        await PostJobAsync(client, new ScheduleRequest
        {
            JobGroup = group,
            JobName = $"OnStartup_{tag}",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers =
            {
                new TriggerDto
                {
                    TriggerName = "T_Startup",
                    TriggerGroup = group,
                    UiTabType = "OnStartup",
                    StartupDelaySeconds = 10
                }
            }
        });

        // 3. 驗證 HTTP 端點排序、排除系統/停用/OnStartup
        var apiResp = await client.GetFromJsonAsync<UpcomingScheduleResponse>("/api/schedule/upcoming?hours=24");
        Assert.NotNull(apiResp);
        Assert.DoesNotContain(apiResp!.Items, i => i.JobName == $"Disabled_{tag}");
        Assert.DoesNotContain(apiResp.Items, i => i.JobName == $"OnStartup_{tag}");
        Assert.DoesNotContain(apiResp.Items, i => string.Equals(i.JobGroup, "System", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(apiResp.Items, i => i.JobName == $"Daily_{tag}");
        for (int i = 1; i < apiResp.Items.Count; i++)
        {
            Assert.True(apiResp.Items[i - 1].FireTimeUtc <= apiResp.Items[i].FireTimeUtc);
        }

        // 4. 以指定 nowOverride 驗證 WeeklyInterval (323)、每月第 2 個星期一、每月最後一天與各 Trigger.GetFireTimeAfter 一致
        var upcomingService = isolated.Services.GetRequiredService<IUpcomingScheduleService>();

        // 檢驗雙週間隔：於 Week 1 (2026-12-20 20:00+08) 查 7 天 -> 2026-12-21 為 off-week 應無 BiWeekly
        var offWeekResp = await upcomingService.GetUpcomingAsync(168, new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.FromHours(8)));
        Assert.DoesNotContain(offWeekResp.Items, i => i.JobName == $"BiWeekly_{tag}");

        // 於 Week 2 (2026-12-27 20:00+08) 查 7 天 -> 2026-12-28 為 active week 必含 BiWeekly，且 LastDay 2026-12-31 22:30 必出現
        var activeWeekResp = await upcomingService.GetUpcomingAsync(168, new DateTimeOffset(2026, 12, 27, 20, 0, 0, TimeSpan.FromHours(8)));
        var biWeeklyPoint = Assert.Single(activeWeekResp.Items, i => i.JobName == $"BiWeekly_{tag}");
        Assert.Equal(new DateTime(2026, 12, 28, 9, 0, 0), biWeeklyPoint.FireTimeUtc.ToLocalTime());
        var lastDayPoint = Assert.Single(activeWeekResp.Items, i => i.JobName == $"LastDay_{tag}");
        Assert.Equal(new DateTime(2026, 12, 31, 22, 30, 0), lastDayPoint.FireTimeUtc.ToLocalTime());

        // 檢驗每月第 2 個星期一：2027/01 月第 2 個週一為 2027-01-11 10:15
        var secondMonResp = await upcomingService.GetUpcomingAsync(48, new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.FromHours(8)));
        var secondMonPoint = Assert.Single(secondMonResp.Items, i => i.JobName == $"SecondMon_{tag}");
        Assert.Equal(new DateTime(2027, 1, 11, 10, 15, 0), secondMonPoint.FireTimeUtc.ToLocalTime());
    }

    [Fact]
    public async Task A14_UpcomingService_EnforcesPerTrigger500AndTotal5000CapsWithTruncatedFlag()
    {
        using var isolated = new JobsApiIntegrationFixture();
        var schedulerFactory = isolated.Services.GetRequiredService<ISchedulerFactory>();
        var scheduler = await schedulerFactory.GetScheduler();
        var upcomingService = isolated.Services.GetRequiredService<IUpcomingScheduleService>();

        // 1. 單一觸發器每 10 秒一次，24h 原本 8640 次 -> 截斷為 500 且 truncated=true
        var j1 = JobBuilder.Create<DummyJob>().WithIdentity("Per10s", "CapTest").StoreDurably().Build();
        var t1 = TriggerBuilder.Create()
            .WithIdentity("T_Per10s", "CapTest")
            .ForJob(j1.Key)
            .StartAt(DateTimeOffset.UtcNow.AddSeconds(-30))
            .WithSimpleSchedule(s => s.WithIntervalInSeconds(10).RepeatForever())
            .Build();
        await scheduler.ScheduleJob(j1, t1);

        var singleResp = await upcomingService.GetUpcomingAsync(24);
        Assert.True(singleResp.Truncated);
        Assert.Equal(UpcomingScheduleService.MaxPerTrigger, singleResp.Items.Count(x => x.JobName == "Per10s"));

        // 2. 再補 11 個每分鐘一次的排程 (每個上限 500 點 -> 共 12*500 = 6000) -> 總數上限 5000 且 truncated=true
        for (int i = 1; i <= 11; i++)
        {
            var j = JobBuilder.Create<DummyJob>().WithIdentity($"PerMin_{i}", "CapTest").StoreDurably().Build();
            var t = TriggerBuilder.Create()
                .WithIdentity($"T_PerMin_{i}", "CapTest")
                .ForJob(j.Key)
                .StartAt(DateTimeOffset.UtcNow.AddSeconds(-30))
                .WithSimpleSchedule(s => s.WithIntervalInMinutes(1).RepeatForever())
                .Build();
            await scheduler.ScheduleJob(j, t);
        }

        var totalResp = await upcomingService.GetUpcomingAsync(24);
        Assert.True(totalResp.Truncated);
        Assert.Equal(UpcomingScheduleService.MaxTotalItems, totalResp.Items.Count);
    }

    [Fact]
    public async Task A14_UpcomingApi_500EnabledJobs_RespondsWithinOneSecond()
    {
        using var isolated = new JobsApiIntegrationFixture();
        var scheduler = await isolated.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();

        for (int i = 0; i < 500; i++)
        {
            var job = JobBuilder.Create<DummyJob>()
                .WithIdentity($"PerfJob_{i:D3}", $"PerfGroup_{i % 10}")
                .StoreDurably()
                .Build();
            var trigger = TriggerBuilder.Create()
                .WithIdentity($"PerfTrig_{i:D3}", $"PerfGroup_{i % 10}")
                .ForJob(job.Key)
                .WithCronSchedule($"0 {i % 60} {(i / 60) % 24} * * ?")
                .Build();
            await scheduler.ScheduleJob(job, trigger);
        }

        // 先暖身 1 次消除首次 MVC/JSON 反射冷啟動誤差，再正式量測 HTTP 回應時間
        var warmup = await isolated.Client.GetFromJsonAsync<UpcomingScheduleResponse>("/api/schedule/upcoming?hours=24");
        Assert.NotNull(warmup);

        var sw = Stopwatch.StartNew();
        var resp = await isolated.Client.GetFromJsonAsync<UpcomingScheduleResponse>("/api/schedule/upcoming?hours=24");
        sw.Stop();

        Assert.NotNull(resp);
        Assert.Equal(500, resp!.Items.Select(x => (x.JobGroup, x.JobName)).Distinct().Count());
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected < 1000 ms for 500 jobs, actual: {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A14_TimelineViewModel_VisualMergeUnder4Px_Buckets15m_AndToolTips()
    {
        var startLocal = new DateTime(2026, 12, 13, 0, 0, 0);
        var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
        var endUtc = startUtc.AddHours(24);

        var items = new List<UpcomingOccurrenceDto>
        {
            new() { JobGroup = "Ops\\Sub", JobName = "每日營運報表", TriggerName = "T1", TriggerDescription = "每天 08:00", FireTimeUtc = DateTime.SpecifyKind(new DateTime(2026, 12, 13, 8, 0, 0), DateTimeKind.Local).ToUniversalTime() },
            new() { JobGroup = "Ops\\Sub", JobName = "每日營運報表", TriggerName = "T2", TriggerDescription = "每天 08:01", FireTimeUtc = DateTime.SpecifyKind(new DateTime(2026, 12, 13, 8, 1, 0), DateTimeKind.Local).ToUniversalTime() },
            new() { JobGroup = "Ops\\Sub", JobName = "每日營運報表", TriggerName = "T3", TriggerDescription = "每天 18:00", FireTimeUtc = DateTime.SpecifyKind(new DateTime(2026, 12, 13, 18, 0, 0), DateTimeKind.Local).ToUniversalTime() }
        };

        // trackWidth = 960px (24h => 40px/h, 1 分鐘 ~ 0.67px < 4px => 08:00 與 08:01 會合併，18:00 獨立)
        var segments = TimelineViewModel.BuildVisualSegments(items, startUtc, endUtc, 960.0, 4.0);
        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].IsMerged);
        Assert.Equal(2, segments[0].Count);
        Assert.Equal("每日營運報表 共 2 次（12/13 08:00:00 ～ 12/13 08:01:00）", segments[0].ToolTipText);

        Assert.False(segments[1].IsMerged);
        Assert.Equal(1, segments[1].Count);
        Assert.Equal("每日營運報表 12/13 18:00:00（每天 18:00）", segments[1].ToolTipText);

        var vm = new TimelineViewModel(null, new[] { "Ops", "Ops\\Sub", "Finance" });
        vm.ApplyResponse(new UpcomingScheduleResponse { FromUtc = startUtc, ToUtc = endUtc, Truncated = false, Items = items });

        Assert.Single(vm.Rows);
        var denseBucket = Assert.Single(vm.HistogramBuckets, b => b.Count == 2);
        Assert.Contains("每日營運報表", denseBucket.ToolTipText);

        vm.SelectedGroup = "Finance";
        Assert.Empty(vm.Rows);

        vm.SelectedGroup = "Ops";
        Assert.Single(vm.Rows);
    }

    private static async Task PostJobAsync(HttpClient client, ScheduleRequest req)
    {
        var resp = await client.PostAsJsonAsync("/api/jobs?mode=create", req);
        resp.EnsureSuccessStatusCode();
    }

    private sealed class DummyJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
