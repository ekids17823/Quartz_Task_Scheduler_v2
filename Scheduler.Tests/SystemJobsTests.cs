using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Api.Controllers;
using Scheduler.Api.Services;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class SystemJobsTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public SystemJobsTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void F0_IsSystemJob_MatchesSystemGroupCaseInsensitive()
    {
        Assert.True(SystemJobs.IsSystemJob(new JobKey("System_LogCleanup", "System")));
        Assert.True(SystemJobs.IsSystemJob(new JobKey("System_DatabaseBackup", "system")));
        Assert.True(SystemJobs.IsSystemJob(new JobKey("AnyInternalJob", "SYSTEM")));
        Assert.False(SystemJobs.IsSystemJob(new JobKey("System_LogCleanup", "DefaultGroup")));
        Assert.False(SystemJobs.IsSystemJob(null));

        Assert.True(SystemJobs.IsSystemGroup("System"));
        Assert.True(SystemJobs.IsSystemGroup(" system "));
        Assert.False(SystemJobs.IsSystemGroup("System (匯入)"));
        Assert.False(SystemJobs.IsSystemGroup(""));
    }

    [Fact]
    public async Task F0_CreateAndImportJob_WithSystemGroup_Returns400()
    {
        foreach (var groupName in new[] { "System", "system", " SYSTEM " })
        {
            var req = new ScheduleRequest
            {
                JobName = $"Reject_{Guid.NewGuid():N}",
                JobGroup = groupName,
                FileName = "cmd.exe",
                Arguments = "/c exit 0",
                Triggers = new List<TriggerDto>
                {
                    new()
                    {
                        TriggerName = Guid.NewGuid().ToString("N"),
                        TriggerGroup = "DefaultGroup",
                        StartAt = DateTimeOffset.UtcNow.AddMinutes(5),
                        UiTabType = "OneTime"
                    }
                }
            };

            var createResp = await _fixture.Client.PostAsJsonAsync("/api/jobs", req);
            Assert.Equal(HttpStatusCode.BadRequest, createResp.StatusCode);
            var createBody = await createResp.Content.ReadAsStringAsync();
            Assert.Contains("群組名稱 System 為系統保留", createBody);

            var importPkg = new JobExportPackage
            {
                Jobs = new List<JobExportItem>
                {
                    new()
                    {
                        JobName = req.JobName,
                        JobGroup = req.JobGroup,
                        FileName = req.FileName,
                        Arguments = req.Arguments,
                        Triggers = req.Triggers
                    }
                }
            };
            var importResp = await _fixture.Client.PostAsJsonAsync("/api/jobs/import", importPkg);
            importResp.EnsureSuccessStatusCode();
            var importResult = await importResp.Content.ReadFromJsonAsync<JobImportResult>();
            Assert.NotNull(importResult);
            Assert.Equal(1, importResult!.FailedCount);
            Assert.Contains(importResult.Errors, e => e.Contains("群組名稱 System 為系統保留"));
        }
    }

    [Fact]
    public async Task F0_SystemGroupJob_ExcludedFromQueryRebuildMigrationAndMisfireListener()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F0SystemJobsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tableSqlPath = ResolveTablesSqlitePath();
        File.Copy(tableSqlPath, Path.Combine(tempDir, "tables_sqlite.sql"));

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.ConfigureServices(services =>
                {
                    var eventLogDescriptors = services
                        .Where(d => d.ServiceType == typeof(Microsoft.Extensions.Logging.ILoggerProvider)
                            && d.ImplementationType?.FullName?.Contains("EventLogLoggerProvider", StringComparison.Ordinal) == true)
                        .ToList();
                    foreach (var descriptor in eventLogDescriptors)
                    {
                        services.Remove(descriptor);
                    }
                });
            });

        try
        {
            var client = factory.CreateClient();
            var scheduler = await factory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();

            var internalKey = new JobKey("System_CustomInternal", SystemJobs.SystemGroup);
            var trigger = TriggerBuilder.Create()
                .WithIdentity("System_CustomInternal_Trigger", SystemJobs.SystemGroup)
                .ForJob(internalKey)
                .StartAt(DateTimeOffset.UtcNow.AddMinutes(30))
                .WithSimpleSchedule(x => x
                    .WithIntervalInMinutes(5)
                    .RepeatForever()
                    .WithMisfireHandlingInstructionIgnoreMisfires())
                .Build();

            var detail = JobBuilder.Create<ProcessRunnerJob>()
                .WithIdentity(internalKey)
                .UsingJobData("FileName", "cmd.exe")
                .UsingJobData("OriginalTriggers", "[{\"TriggerName\":\"System_CustomInternal_Trigger\",\"TriggerGroup\":\"System\",\"RepeatInterval\":5,\"RepeatIntervalUnit\":\"Minute\"}]")
                .StoreDurably()
                .Build();

            await scheduler.ScheduleJob(detail, new HashSet<ITrigger> { trigger }, replace: true);

            // 1. JobQueryService 排除
            var jobs = await client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
            Assert.NotNull(jobs);
            Assert.DoesNotContain(jobs!, j => SystemJobs.IsSystemGroup(j.JobGroup));

            // 2. AdminController.RebuildTriggers 排除
            var rebuildResp = await client.PostAsync("/api/admin/rebuild-triggers?dryRun=true", null);
            rebuildResp.EnsureSuccessStatusCode();
            var rebuildResult = await rebuildResp.Content.ReadFromJsonAsync<RebuildTriggersResponse>();
            Assert.NotNull(rebuildResult);
            Assert.DoesNotContain(rebuildResult!.Items, item => SystemJobs.IsSystemGroup(item.JobGroup));

            // 3. MisfireRecorderListener 排除（不寫入 330）
            var listener = factory.Services.GetRequiredService<MisfireRecorderListener>();
            await listener.TriggerMisfired(trigger);
            await listener.FlushAsync();

            var logsResp = await client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{SystemJobs.SystemGroup}/{internalKey.Name}/logs");
            Assert.NotNull(logsResp);
            Assert.Empty(logsResp!);

            // 4. StartupLegacyTriggerMigrationService 排除（直接刪除 SchemaMigrations 後再執行 StartAsync，確認未重建該排程的 IgnoreMisfires 觸發器）
            var db = factory.Services.GetRequiredService<ISchedulerDatabase>();
            await using (var conn = db.CreateConnection())
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM SchemaMigrations;";
                await cmd.ExecuteNonQueryAsync();
            }

            var migrationService = new StartupLegacyTriggerMigrationService(
                factory.Services.GetRequiredService<ISchedulerFactory>(),
                factory.Services.GetRequiredService<ITriggerFactory>(),
                db,
                NullLogger<StartupLegacyTriggerMigrationService>.Instance);
            await migrationService.StartAsync(CancellationToken.None);

            var liveTriggers = await scheduler.GetTriggersOfJob(internalKey);
            var keptTrigger = Assert.Single(liveTriggers);
            Assert.Equal(MisfireInstruction.IgnoreMisfirePolicy, keptTrigger.MisfireInstruction);
        }
        finally
        {
            try
            {
                var schedulerFactory = factory.Services.GetService<ISchedulerFactory>();
                if (schedulerFactory != null)
                {
                    var scheduler = await schedulerFactory.GetScheduler();
                    if (!scheduler.IsShutdown)
                    {
                        await scheduler.Shutdown(waitForJobsToComplete: false);
                    }
                }
            }
            catch
            {
            }

            await factory.DisposeAsync();
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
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
