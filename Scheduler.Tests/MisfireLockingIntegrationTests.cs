using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public class MisfireLockingIntegrationTests
{
    private readonly JobsApiIntegrationFixture _fixture;

    public MisfireLockingIntegrationTests(JobsApiIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose() { }

        private sealed class CapturingLogger : ILogger
        {
            private readonly ConcurrentQueue<string> _messages;
            public CapturingLogger(ConcurrentQueue<string> messages) => _messages = messages;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var line = formatter(state, exception);
                if (exception != null)
                {
                    line += " | EX: " + exception;
                }
                _messages.Enqueue(line);
            }
        }
    }

    [Fact]
    public async Task B1_RealSqliteScheduler_ThreeSimultaneousMisfires_WritesAll330WithoutLocking()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MisfireLockingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string tableSqlPath = ResolveTablesSqlitePath();

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db, tableSqlPath);

            var loggerProvider = new CapturingLoggerProvider();
            var services = new ServiceCollection();
            services.AddLogging(b =>
            {
                b.SetMinimumLevel(LogLevel.Debug);
                b.AddProvider(loggerProvider);
            });
            services.AddSingleton<ISchedulerDatabase>(db);
            services.AddSingleton<IJobExecutionLogService, JobExecutionLogService>();
            services.AddSingleton<JobConcurrencyGate>();
            services.AddSingleton<MisfireRecorderListener>();
            services.AddQuartz(q =>
            {
                q.SchedulerId = $"B1Inst_{Guid.NewGuid():N}";
                q.SchedulerName = $"B1Sched_{Guid.NewGuid():N}";
                q.MisfireThreshold = TimeSpan.FromSeconds(1);
                q.AddTriggerListener<MisfireRecorderListener>();
                q.UseDefaultThreadPool(tp => tp.MaxConcurrency = 5);
                q.UsePersistentStore(s =>
                {
                    s.PerformSchemaValidation = false;
                    s.UseProperties = true;
                    s.UseMicrosoftSQLite(sqlite => sqlite.ConnectionString = db.ConnectionString);
                    s.UseNewtonsoftJsonSerializer();
                });
            });

            await using var provider = services.BuildServiceProvider();
            Quartz.Logging.LogContext.SetCurrentLogProvider(provider.GetRequiredService<ILoggerFactory>());

            var schedulerFactory = provider.GetRequiredService<ISchedulerFactory>();
            var listener = provider.GetRequiredService<MisfireRecorderListener>();
            var scheduler = await schedulerFactory.GetScheduler();

            // 在 Standby 狀態排入 3 個過去時間點（遠超 1 秒 MisfireThreshold）的觸發器
            var missedStart = DateTimeOffset.UtcNow.AddSeconds(-30);
            for (int i = 1; i <= 3; i++)
            {
                var jobKey = new JobKey($"B1MisfireJob_{i}", "B1Group");
                var detail = JobBuilder.Create<ProcessRunnerJob>()
                    .WithIdentity(jobKey)
                    .UsingJobData("FileName", "cmd.exe")
                    .UsingJobData("Arguments", "/c exit 0")
                    .UsingJobData("IsHidden", "True")
                    .StoreDurably()
                    .Build();

                // 使用 NextWithRemainingCount 只觸發 TriggerMisfired + Quartz 內部更新觸發器交易
                var trigger = TriggerBuilder.Create()
                    .WithIdentity($"B1Trigger_{i}", "B1Group")
                    .ForJob(jobKey)
                    .StartAt(missedStart)
                    .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionNextWithRemainingCount())
                    .Build();

                await scheduler.ScheduleJob(detail, new HashSet<ITrigger> { trigger }, replace: true);
            }

            var sw = Stopwatch.StartNew();
            await scheduler.Start();

            int count330 = 0;
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                await listener.FlushAsync();
                count330 = await CountEvent330Async(db);
                if (count330 == 3)
                {
                    break;
                }

                await Task.Delay(50);
            }

            sw.Stop();
            await scheduler.Shutdown(waitForJobsToComplete: false);
            SqliteConnection.ClearAllPools();

            Assert.Equal(3, count330);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"預期 5 秒內完成 3 筆 330 寫入，實際耗時 {sw.Elapsed.TotalSeconds:F2} 秒");

            var allLogs = loggerProvider.Messages.ToList();
            Assert.DoesNotContain(allLogs, m => m.Contains("database is locked", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(allLogs, m => m.Contains("SQLite Error 5", StringComparison.OrdinalIgnoreCase));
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

    private static async Task<int> CountEvent330Async(SchedulerDatabase db)
    {
        await using var conn = db.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM JobExecutionLogs WHERE EventId = @EventId;";
        cmd.Parameters.AddWithValue("@EventId", SchedulerEventIds.ScheduleMissed);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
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
