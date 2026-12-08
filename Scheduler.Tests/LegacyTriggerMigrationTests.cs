using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public class LegacyTriggerMigrationTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public LegacyTriggerMigrationTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new ListLogger(Lines);
        public void Dispose() { }

        private sealed class ListLogger : ILogger
        {
            private readonly ConcurrentQueue<string> _lines;
            public ListLogger(ConcurrentQueue<string> lines) => _lines = lines;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => _lines.Enqueue(formatter(state, exception));
        }
    }

    [Fact]
    public async Task B4_LegacyIgnoreMisfiresTrigger_Missed50Intervals_MigratedBeforeStartAndNoStorm()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LegacyMigrationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tableSqlPath = ResolveTablesSqlitePath();
        string schedName = $"B4Sched_{Guid.NewGuid():N}";

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db, tableSqlPath);

            // 階段 1：在舊版資料庫植入 IgnoreMisfires 的每 5 秒排程，且起點設在 5 分鐘前（已錯過 60 個間隔）
            var seedServices = new ServiceCollection();
            seedServices.AddLogging();
            seedServices.AddQuartz(q =>
            {
                q.SchedulerId = $"B4SeedInst_{Guid.NewGuid():N}";
                q.SchedulerName = schedName;
                q.UsePersistentStore(s =>
                {
                    s.PerformSchemaValidation = false;
                    s.UseProperties = true;
                    s.UseMicrosoftSQLite(sqlite => sqlite.ConnectionString = db.ConnectionString);
                    s.UseNewtonsoftJsonSerializer();
                });
            });

            await using (var seedProvider = seedServices.BuildServiceProvider())
            {
                Quartz.Logging.LogContext.SetCurrentLogProvider(seedProvider.GetRequiredService<ILoggerFactory>());
                var seedScheduler = await seedProvider.GetRequiredService<ISchedulerFactory>().GetScheduler();

                var legacyKey = new JobKey("LegacyStormJob", "LegacyGroup");
                var detail = JobBuilder.Create<ProcessRunnerJob>()
                    .WithIdentity(legacyKey)
                    .UsingJobData("FileName", "cmd.exe")
                    .UsingJobData("Arguments", "/c exit 0")
                    .UsingJobData("IsHidden", "True")
                    .StoreDurably()
                    .Build();

                var legacyTrigger = TriggerBuilder.Create()
                    .WithIdentity("LegacyStormTrigger", "LegacyGroup")
                    .ForJob(legacyKey)
                    .StartAt(DateTimeOffset.UtcNow.AddMinutes(-5))
                    .WithSimpleSchedule(x => x
                        .WithIntervalInSeconds(5)
                        .RepeatForever()
                        .WithMisfireHandlingInstructionIgnoreMisfires())
                    .Build();

                await seedScheduler.ScheduleJob(detail, new HashSet<ITrigger> { legacyTrigger }, replace: true);
                await seedScheduler.Shutdown(waitForJobsToComplete: false);
            }
            SqliteConnection.ClearAllPools();

            // 階段 2：建立完整 Hosted 應用，將 StartupLegacyTriggerMigrationService 註冊在 AddQuartzHostedService 之前
            var logProvider = new ListLoggerProvider();
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(logProvider);
            builder.Services.AddSingleton<ISchedulerDatabase>(db);
            builder.Services.AddSingleton<ITriggerFactory, TriggerFactory>();
            builder.Services.AddSingleton<IJobExecutionLogService, JobExecutionLogService>();
            builder.Services.AddSingleton<JobConcurrencyGate>();
            builder.Services.AddSingleton<MisfireRecorderListener>();
            builder.Services.AddQuartz(q =>
            {
                q.SchedulerId = $"B4HostInst_{Guid.NewGuid():N}";
                q.SchedulerName = schedName;
                q.MisfireThreshold = TimeSpan.FromSeconds(1);
                q.AddTriggerListener<MisfireRecorderListener>();
                q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 10);
                q.UsePersistentStore(s =>
                {
                    s.PerformSchemaValidation = false;
                    s.UseProperties = true;
                    s.UseMicrosoftSQLite(sqlite => sqlite.ConnectionString = db.ConnectionString);
                    s.UseNewtonsoftJsonSerializer();
                });
            });
            builder.Services.AddHostedService<StartupLegacyTriggerMigrationService>();
            builder.Services.AddQuartzHostedService(opt => opt.WaitForJobsToComplete = true);

            using var host = builder.Build();
            Quartz.Logging.LogContext.SetCurrentLogProvider(host.Services.GetRequiredService<ILoggerFactory>());

            await host.StartAsync();
            await Task.Delay(2500);
            await host.StopAsync();
            SqliteConnection.ClearAllPools();

            // 驗證：啟動後最多執行 1 次（絕無 50+ 次補跑風暴）
            await using var verifyConn = db.CreateConnection();
            await verifyConn.OpenAsync();

            await using (var startCountCmd = verifyConn.CreateCommand())
            {
                startCountCmd.CommandText = "SELECT COUNT(1) FROM JobExecutionLogs WHERE JobName = 'LegacyStormJob' AND EventId = @EventId;";
                startCountCmd.Parameters.AddWithValue("@EventId", SchedulerEventIds.WorkStarted);
                long startedCount = Convert.ToInt64(await startCountCmd.ExecuteScalarAsync());
                Assert.True(startedCount <= 1, $"遷移後竟啟動了 {startedCount} 次，發生補跑風暴！");
            }

            await using (var instrCmd = verifyConn.CreateCommand())
            {
                instrCmd.CommandText = "SELECT MISFIRE_INSTR FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = 'LegacyStormTrigger';";
                long misfireInstr = Convert.ToInt64(await instrCmd.ExecuteScalarAsync());
                Assert.NotEqual(-1L, misfireInstr);
            }

            await using (var migCmd = verifyConn.CreateCommand())
            {
                migCmd.CommandText = "SELECT COUNT(1) FROM SchemaMigrations WHERE MigrationId = @Id;";
                migCmd.Parameters.AddWithValue("@Id", StartupLegacyTriggerMigrationService.MigrationId);
                Assert.Equal(1L, Convert.ToInt64(await migCmd.ExecuteScalarAsync()));
            }

            Assert.Contains(logProvider.Lines, l => l.Contains("LegacyGroup/LegacyStormJob") && l.Contains("遷移前下次執行時間"));
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(_fixture.Services.GetRequiredService<ILoggerFactory>());
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static async Task InitializeDatabaseAsync(SchedulerDatabase db, string tableSqlPath)
    {
        await using var conn = db.CreateConnection();
        await conn.OpenAsync();

        await using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA temp_store=MEMORY;";
            await pragma.ExecuteNonQueryAsync();
        }

        await using (var qrtz = conn.CreateCommand())
        {
            qrtz.CommandText = await File.ReadAllTextAsync(tableSqlPath);
            await qrtz.ExecuteNonQueryAsync();
        }

        await using (var logs = conn.CreateCommand())
        {
            logs.CommandText = @"
                CREATE TABLE IF NOT EXISTS JobExecutionLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    JobName TEXT NOT NULL,
                    JobGroup TEXT NOT NULL,
                    FireTimeUtc DATETIME NOT NULL,
                    RunTimeMs INTEGER NOT NULL,
                    IsSuccess INTEGER NOT NULL,
                    ExitCode INTEGER,
                    StdOut TEXT,
                    StdErr TEXT,
                    ErrorMessage TEXT,
                    CorrelationId TEXT,
                    EventId INTEGER
                );";
            await logs.ExecuteNonQueryAsync();
        }

        SchedulerSchemaAndBackfill.EnsureTables(conn);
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
