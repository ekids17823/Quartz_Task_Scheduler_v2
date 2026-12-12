using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Quartz.Impl.Matchers;
using Scheduler.Api.Controllers;
using Scheduler.Api.Services;
using Scheduler.Core.Constants;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Scheduler.Ui;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class StartupTriggerTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public StartupTriggerTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task b2c_StartupIdentityCollisionDoesNotSkipOtherJobs()
    {
        var root = Directory.CreateTempSubdirectory("B2Startup");
        try
        {
            File.Copy(ResolveTablesSqlitePath(), Path.Combine(root.FullName, "tables_sqlite.sql"));
            await using (var first = CreateTempFactory(root.FullName))
            {
                using var client = first.CreateClient();
                using var firstLog = first.Services.GetServices<ILoggerProvider>().OfType<ScheduleExecutionFileLoggerProvider>().SingleOrDefault();
                foreach (var (group, name) in new[] { ("A_B", "C"), ("A", "B_C"), ("Z", "Last") })
                {
                    var req = CreateOnStartupRequest(name, 1);
                    req.JobName = name;
                    req.JobGroup = group;
                    req.Triggers[0].TriggerName = "Boot";
                    req.Triggers[0].TriggerGroup = group;
                    (await client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
                }
                await ShutdownSchedulerAsync(first.Services);
            }
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            await using var second = CreateTempFactory(root.FullName);
            using var restarted = second.CreateClient();
            using var secondLog = second.Services.GetServices<ILoggerProvider>().OfType<ScheduleExecutionFileLoggerProvider>().SingleOrDefault();
            await second.Services.GetRequiredService<StartupTriggerService>().SchedulingCompletedTask.WaitAsync(TimeSpan.FromSeconds(10));
            foreach (var path in new[] { "A/B_C", "A_B/C", "Z/Last" })
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                List<JobLogEntry>? logs;
                do
                {
                    await Task.Delay(100);
                    logs = await restarted.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{path}/logs");
                } while (sw.Elapsed < TimeSpan.FromSeconds(6) && !logs!.Any(l => l.EventId == 201));
                Assert.Single(logs!, l => l.EventId == 201);
            }
            await ShutdownSchedulerAsync(second.Services);
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task F5_OnStartupTrigger_FiresOnceAfterApiStart_WithEvent107Message()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F5StartupFireTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        try
        {
            var req = CreateOnStartupRequest("F5StartupJob", delaySeconds: 1);

            // 第 1 次啟動：建立排程，存檔當下不可觸發
            await using (var factory1 = CreateTempFactory(tempDir))
            {
                var client1 = factory1.CreateClient();
                var createResp = await client1.PostAsJsonAsync("/api/jobs", req);
                createResp.EnsureSuccessStatusCode();

                await Task.Delay(1800);
                var logsBeforeRestart = await client1.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                Assert.NotNull(logsBeforeRestart);
                Assert.Empty(logsBeforeRestart!);

                await ShutdownSchedulerAsync(factory1.Services);
            }
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();

            // 第 2 次啟動：模擬 API 重新啟動，應於延遲 1 秒後執行一次
            await using (var factory2 = CreateTempFactory(tempDir))
            {
                var client2 = factory2.CreateClient();
                var startupSvc = factory2.Services.GetRequiredService<StartupTriggerService>();
                await startupSvc.SchedulingCompletedTask.WaitAsync(TimeSpan.FromSeconds(10));

                var jobs = await client2.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
                var job = Assert.Single(jobs!, j => j.JobName == req.JobName);
                Assert.Single(job.Triggers);
                Assert.Null(job.Triggers[0].NextFireTime);
                Assert.Equal("API 啟動時", job.Triggers[0].TriggerType);
                Assert.Equal("API 啟動時（延遲 1 秒）", job.Triggers[0].HumanDescription);

                List<JobLogEntry>? logs = null;
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    logs = await client2.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                    if (logs != null && logs.Any(l => l.EventId == SchedulerEventIds.ActionCompleted))
                    {
                        break;
                    }
                    await Task.Delay(150);
                }

                Assert.NotNull(logs);
                var triggerLog = Assert.Single(logs!, l => l.EventId == SchedulerEventIds.SchedulerTriggered);
                Assert.Equal("API 啟動時觸發（延遲 1 秒）", triggerLog.ErrorMessage);
                Assert.Single(logs!, l => l.EventId == SchedulerEventIds.ActionCompleted);

                // 確認只執行一次
                await Task.Delay(1500);
                var finalLogs = await client2.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                Assert.Equal(1, finalLogs!.Count(l => l.EventId == SchedulerEventIds.ActionCompleted));

                await ShutdownSchedulerAsync(factory2.Services);
            }
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F5_OnStartupTrigger_SaveDoesNotFire_AndDisabledJobDoesNotFireOnRestart()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F5DisabledTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        try
        {
            var req = CreateOnStartupRequest("F5DisabledJob", delaySeconds: 0);

            await using (var factory1 = CreateTempFactory(tempDir))
            {
                var client1 = factory1.CreateClient();
                (await client1.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
                (await client1.PostAsync($"/api/jobs/{req.JobGroup}/{req.JobName}/pause", null)).EnsureSuccessStatusCode();
                await ShutdownSchedulerAsync(factory1.Services);
            }
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();

            await using (var factory2 = CreateTempFactory(tempDir))
            {
                var client2 = factory2.CreateClient();
                var startupSvc = factory2.Services.GetRequiredService<StartupTriggerService>();
                await startupSvc.SchedulingCompletedTask.WaitAsync(TimeSpan.FromSeconds(10));

                await Task.Delay(1200);
                var logs = await client2.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                Assert.NotNull(logs);
                Assert.Empty(logs!);

                var jobs = await client2.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
                var job = Assert.Single(jobs!, j => j.JobName == req.JobName);
                Assert.Equal("已停用", job.State);
                Assert.Equal("已停用", job.Triggers[0].State);

                await ShutdownSchedulerAsync(factory2.Services);
            }
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F5_ResidualSystemStartupTrigger_ClearedBeforeStart_NoDuplicateExecution()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F5ResidualTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        try
        {
            var req = CreateOnStartupRequest("F5ResidualJob", delaySeconds: 1);

            await using (var factory1 = CreateTempFactory(tempDir))
            {
                var client1 = factory1.CreateClient();
                (await client1.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

                // 模擬前一次異常結束時殘留在資料庫的過期 SystemStartup 觸發器
                var scheduler = await factory1.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                var staleTrigger = TriggerBuilder.Create()
                    .WithIdentity("StaleLeftoverTrigger", SystemJobs.SystemStartupTriggerGroup)
                    .ForJob(req.JobName, req.JobGroup)
                    .StartAt(DateTimeOffset.UtcNow.AddMinutes(-10))
                    .UsingJobData("TriggerReason", "Startup")
                    .UsingJobData("StartupDelaySeconds", "1")
                    .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
                    .Build();
                await scheduler.ScheduleJob(staleTrigger);

                await ShutdownSchedulerAsync(factory1.Services);
            }
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();

            await using (var factory2 = CreateTempFactory(tempDir))
            {
                var client2 = factory2.CreateClient();
                var startupSvc = factory2.Services.GetRequiredService<StartupTriggerService>();
                await startupSvc.SchedulingCompletedTask.WaitAsync(TimeSpan.FromSeconds(10));

                var scheduler2 = await factory2.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                Assert.Null(await scheduler2.GetTrigger(new TriggerKey("StaleLeftoverTrigger", SystemJobs.SystemStartupTriggerGroup)));

                var deadline = DateTime.UtcNow.AddSeconds(10);
                List<JobLogEntry>? logs = null;
                while (DateTime.UtcNow < deadline)
                {
                    logs = await client2.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                    if (logs != null && logs.Any(l => l.EventId == SchedulerEventIds.ActionCompleted))
                    {
                        break;
                    }
                    await Task.Delay(150);
                }

                await Task.Delay(1000);
                logs = await client2.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{req.JobGroup}/{req.JobName}/logs");
                Assert.NotNull(logs);
                Assert.Equal(1, logs!.Count(l => l.EventId == SchedulerEventIds.ActionCompleted));

                await ShutdownSchedulerAsync(factory2.Services);
            }
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F5_PauseJob_RemovesPendingSystemStartupTrigger()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F5PauseTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        try
        {
            var req = CreateOnStartupRequest("F5PauseJob", delaySeconds: 600);

            await using (var factory1 = CreateTempFactory(tempDir))
            {
                var client1 = factory1.CreateClient();
                (await client1.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();
                await ShutdownSchedulerAsync(factory1.Services);
            }
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();

            await using (var factory2 = CreateTempFactory(tempDir))
            {
                var client2 = factory2.CreateClient();
                var startupSvc = factory2.Services.GetRequiredService<StartupTriggerService>();
                await startupSvc.SchedulingCompletedTask.WaitAsync(TimeSpan.FromSeconds(10));

                var scheduler2 = await factory2.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                var beforeKeys = await scheduler2.GetTriggerKeys(GroupMatcher<TriggerKey>.GroupEquals(SystemJobs.SystemStartupTriggerGroup));
                Assert.NotEmpty(beforeKeys);

                (await client2.PostAsync($"/api/jobs/{req.JobGroup}/{req.JobName}/pause", null)).EnsureSuccessStatusCode();

                var triggersOfJob = await scheduler2.GetTriggersOfJob(new JobKey(req.JobName, req.JobGroup));
                Assert.DoesNotContain(triggersOfJob, t => t.Key.Group == SystemJobs.SystemStartupTriggerGroup);

                await ShutdownSchedulerAsync(factory2.Services);
            }
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F5_MigrationRebuildPreviewAndExportImport_HandleOnStartupCorrectly()
    {
        var req = CreateOnStartupRequest("F5ComboJob", delaySeconds: 45);
        (await _fixture.Client.PostAsJsonAsync("/api/jobs", req)).EnsureSuccessStatusCode();

        // 1. Preview API 回傳 200 且空清單
        var previewResp = await _fixture.Client.PostAsJsonAsync("/api/triggers/preview", new TriggerPreviewRequest
        {
            Trigger = req.Triggers[0],
            Count = 10
        });
        previewResp.EnsureSuccessStatusCode();
        var preview = await previewResp.Content.ReadFromJsonAsync<TriggerPreviewResponse>();
        Assert.NotNull(preview);
        Assert.Empty(preview!.NextFireTimesLocal);
        Assert.Empty(preview.NextFireTimesUtc);

        // 2. RebuildTriggers 不會異動或納管僅有 OnStartup 的排程
        var rebuildResp = await _fixture.Client.PostAsync("/api/admin/rebuild-triggers?dryRun=false", null);
        rebuildResp.EnsureSuccessStatusCode();
        var rebuild = await rebuildResp.Content.ReadFromJsonAsync<RebuildTriggersResponse>();
        Assert.NotNull(rebuild);
        Assert.DoesNotContain(rebuild!.Items, x => x.JobName == req.JobName);

        // 3. Export -> Delete -> Import 完整保留 OnStartup 與 StartupDelaySeconds
        var pkg = await _fixture.Client.GetFromJsonAsync<JobExportPackage>($"/api/jobs/{req.JobGroup}/{req.JobName}/export");
        Assert.NotNull(pkg);
        var exportedJob = Assert.Single(pkg!.Jobs);
        var exportedTrigger = Assert.Single(exportedJob.Triggers);
        Assert.Equal("OnStartup", exportedTrigger.UiTabType);
        Assert.Equal(45, exportedTrigger.StartupDelaySeconds);

        (await _fixture.Client.DeleteAsync($"/api/jobs/{req.JobGroup}/{req.JobName}")).EnsureSuccessStatusCode();
        var importResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import", pkg);
        importResp.EnsureSuccessStatusCode();

        var jobs = await _fixture.Client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var reimported = Assert.Single(jobs!, j => j.JobName == req.JobName);
        var reimportedTrigger = Assert.Single(reimported.Triggers);
        Assert.Equal("OnStartup", reimportedTrigger.UiTabType);
        Assert.Equal(45, reimportedTrigger.StartupDelaySeconds);

        // 4. Migration 服務略過 OnStartup
        var scheduler = await _fixture.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var db = _fixture.Services.GetRequiredService<ISchedulerDatabase>();
        await using (var conn = db.CreateConnection())
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM SchemaMigrations;";
            await cmd.ExecuteNonQueryAsync();
        }
        var migration = new StartupLegacyTriggerMigrationService(
            _fixture.Services.GetRequiredService<ISchedulerFactory>(),
            _fixture.Services.GetRequiredService<ITriggerFactory>(),
            db,
            NullLogger<StartupLegacyTriggerMigrationService>.Instance);
        await migration.StartAsync(CancellationToken.None);

        var liveAfterMig = await scheduler.GetTriggersOfJob(new JobKey(req.JobName, req.JobGroup));
        Assert.Empty(liveAfterMig);
    }

    [Fact]
    public async Task F5_Validation_RejectsOutOfRangeDelayAndIncompatibleFields()
    {
        var invalidCases = new Action<TriggerDto>[]
        {
            t => t.StartupDelaySeconds = -1,
            t => t.StartupDelaySeconds = 3601,
            t => t.CronExpression = "0 0 12 * * ?",
            t => { t.RepeatInterval = 5; t.RepeatIntervalUnit = "Minute"; },
            t => t.EndAt = DateTimeOffset.UtcNow.AddDays(1),
            t => t.DailyInterval = 2,
            t => t.WeeklyInterval = 2
        };

        foreach (var mutate in invalidCases)
        {
            var req = CreateOnStartupRequest("F5Invalid", delaySeconds: 30);
            mutate(req.Triggers[0]);
            var resp = await _fixture.Client.PostAsJsonAsync("/api/jobs", req);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }
    }

    [Fact]
    public void F5_EditTriggerViewModel_RoundTripAndWindowConstructionOnSta()
    {
        var vm = new EditTriggerViewModel();
        Assert.False(vm.IsOnStartup);
        Assert.Equal(30, vm.StartupDelaySeconds);

        vm.IsOnStartup = true;
        vm.IsOneTime = false;
        vm.StartupDelaySeconds = 120;
        Assert.False(vm.CanUseAdvancedSettingsPanel);
        Assert.False(vm.IsNotOnStartup);
        Assert.Null(vm.ValidateInput());

        var dto = vm.ToDto();
        Assert.Equal("OnStartup", dto.UiTabType);
        Assert.Equal(120, dto.StartupDelaySeconds);
        Assert.Null(dto.CronExpression);
        Assert.Null(dto.EndAt);
        Assert.Equal("API 啟動時", dto.TriggerType);
        Assert.Equal("API 啟動時（延遲 120 秒）", dto.HumanDescription);

        var reloaded = new EditTriggerViewModel(dto);
        Assert.True(reloaded.IsOnStartup);
        Assert.Equal(120, reloaded.StartupDelaySeconds);
        Assert.Equal(dto.UiTabType, reloaded.ToDto().UiTabType);
        Assert.Equal(dto.StartupDelaySeconds, reloaded.ToDto().StartupDelaySeconds);

        reloaded.StartupDelaySeconds = 3601;
        Assert.NotNull(reloaded.ValidateInput());
    }

    private static ScheduleRequest CreateOnStartupRequest(string prefix, int delaySeconds)
    {
        return new ScheduleRequest
        {
            JobName = $"{prefix}_{Guid.NewGuid():N}",
            JobGroup = "F5Group",
            FileName = "cmd.exe",
            Arguments = "/c echo startup-ok",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = Guid.NewGuid().ToString("N"),
                    TriggerGroup = "DefaultGroup",
                    UiTabType = "OnStartup",
                    StartupDelaySeconds = delaySeconds
                }
            }
        };
    }

    private static WebApplicationFactory<Program> CreateTempFactory(string tempDir)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.ConfigureServices(services =>
                {
                    var eventLogDescriptors = services
                        .Where(d => d.ServiceType == typeof(ILoggerProvider)
                            && d.ImplementationType?.FullName?.Contains("EventLogLoggerProvider", StringComparison.Ordinal) == true)
                        .ToList();
                    foreach (var descriptor in eventLogDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                });
            });
    }

    private static async Task ShutdownSchedulerAsync(IServiceProvider services)
    {
        var schedulerFactory = services.GetService<ISchedulerFactory>();
        if (schedulerFactory != null)
        {
            var scheduler = await schedulerFactory.GetScheduler();
            if (!scheduler.IsShutdown)
            {
                await scheduler.Shutdown(waitForJobsToComplete: false);
            }
        }
    }

    private static string ResolveTablesSqlitePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Scheduler.Api", "tables_sqlite.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("找不到 Scheduler.Api/tables_sqlite.sql");
    }
}
