using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class DatabaseBackupTests
{
    private sealed class FakeDiskSpaceProvider : IDiskSpaceProvider
    {
        public long FreeBytes { get; set; } = 10L * 1024 * 1024 * 1024;
        public long GetAvailableFreeBytes(string directoryPath) => FreeBytes;
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => new ListLogger<object>(Lines);
        public ILogger<T> CreateTypedLogger<T>() => new ListLogger<T>(Lines);
        public void Dispose() { }

        private sealed class ListLogger<T> : ILogger<T>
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
    public async Task F1_BackupJob_CreatesValidSqliteSnapshotWithSameJobCount()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1BackupTests", Guid.NewGuid().ToString("N"));
        string backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db);

            var config = BuildConfig(backupDir, keepCount: 7);
            var loggerProvider = new ListLoggerProvider();

            var services = new ServiceCollection();
            services.AddLogging(b => b.AddProvider(loggerProvider));
            services.AddSingleton<ISchedulerDatabase>(db);
            services.AddSingleton<IConfiguration>(config);
            services.AddSingleton<IDiskSpaceProvider>(new FakeDiskSpaceProvider());
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<DatabaseBackupService>(sp => new DatabaseBackupService(
                sp.GetRequiredService<ISchedulerDatabase>(),
                sp.GetRequiredService<IConfiguration>(),
                tempDir,
                sp.GetRequiredService<IDiskSpaceProvider>(),
                sp.GetRequiredService<ILogger<DatabaseBackupService>>(),
                sp.GetRequiredService<TimeProvider>()));

            services.AddQuartz(q =>
            {
                q.SchedulerId = $"F1Inst_{Guid.NewGuid():N}";
                q.SchedulerName = $"F1Sched_{Guid.NewGuid():N}";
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
            var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

            // 寫入 2 個業務排程與 1 個系統備份排程
            for (int i = 1; i <= 2; i++)
            {
                var sampleJob = JobBuilder.Create<ProcessRunnerJob>()
                    .WithIdentity($"SampleJob_{i}", "DefaultGroup")
                    .UsingJobData("FileName", "cmd.exe")
                    .StoreDurably()
                    .Build();
                await scheduler.AddJob(sampleJob, replace: true);
            }

            var backupJob = JobBuilder.Create<DatabaseBackupJob>()
                .WithIdentity(SystemJobs.DatabaseBackupJobKey)
                .StoreDurably()
                .Build();
            await scheduler.AddJob(backupJob, replace: true);

            await scheduler.Start();
            await scheduler.TriggerJob(SystemJobs.DatabaseBackupJobKey);

            string? backupFile = null;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (Directory.Exists(backupDir))
                {
                    backupFile = Directory.EnumerateFiles(backupDir, "quartz-*.db").FirstOrDefault();
                    if (backupFile != null && !File.Exists(backupFile + ".tmp"))
                    {
                        break;
                    }
                }
                await Task.Delay(100);
            }

            await scheduler.Shutdown(waitForJobsToComplete: true);

            Assert.NotNull(backupFile);
            long sourceCount = await CountJobsAsync(db.ConnectionString);
            long backupCount = await CountJobsAsync($"Data Source={backupFile};Mode=ReadOnly;Pooling=False");
            Assert.Equal(3, sourceCount);
            Assert.Equal(sourceCount, backupCount);
            Assert.Contains(loggerProvider.Lines, l => l.Contains("備份完成") && l.Contains("SizeMB="));
        }
        finally
        {
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_BackupKeepCount3_Run5Times_KeepsOnlyLatest3AndIgnoresUnrelatedFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1KeepCountTests", Guid.NewGuid().ToString("N"));
        string backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(backupDir);

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db);
            string unrelatedFile = Path.Combine(backupDir, "manual-note.db");
            await File.WriteAllTextAsync(unrelatedFile, "keep-me");

            var localStart = new DateTimeOffset(2026, 12, 11, 3, 30, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 11, 3, 30, 0)));
            var timeProvider = new FakeTimeProvider(localStart.ToUniversalTime());
            var service = new DatabaseBackupService(
                db,
                BuildConfig(backupDir, keepCount: 3),
                tempDir,
                new FakeDiskSpaceProvider(),
                NullLogger<DatabaseBackupService>.Instance,
                timeProvider);

            for (int i = 0; i < 5; i++)
            {
                await service.ExecuteBackupAsync();
                timeProvider.Advance(TimeSpan.FromSeconds(2));
            }

            var backups = Directory.EnumerateFiles(backupDir, "quartz-*.db")
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(3, backups.Count);
            Assert.Equal("quartz-20261211-033004.db", backups[0]);
            Assert.Equal("quartz-20261211-033006.db", backups[1]);
            Assert.Equal("quartz-20261211-033008.db", backups[2]);
            Assert.True(File.Exists(unrelatedFile));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_BackupInsufficientDiskSpace_CreatesNoFileAndLogsReason()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1LowDiskTests", Guid.NewGuid().ToString("N"));
        string backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db);
            long dbSize = new FileInfo(db.DbPath).Length;

            var diskSpace = new FakeDiskSpaceProvider { FreeBytes = Math.Max(1, dbSize) }; // < 1.2 * dbSize
            var loggerProvider = new ListLoggerProvider();
            var service = new DatabaseBackupService(
                db,
                BuildConfig(backupDir, keepCount: 7),
                tempDir,
                diskSpace,
                loggerProvider.CreateTypedLogger<DatabaseBackupService>(),
                TimeProvider.System);

            await service.ExecuteBackupAsync();

            Assert.Empty(Directory.EnumerateFiles(backupDir));
            Assert.Contains(loggerProvider.Lines, l => l.Contains("可用磁碟空間不足") && l.Contains("AvailableMB=") && l.Contains("RequiredMB="));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_BackupCleansStaleTmpOlderThanOneDay_AndPreservesRecentTmp()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1StaleTmpTests", Guid.NewGuid().ToString("N"));
        string backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(backupDir);

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db);

            var now = new DateTimeOffset(2026, 12, 11, 3, 30, 0, TimeSpan.Zero);
            var staleTmp = Path.Combine(backupDir, "quartz-20261209-033000.db.tmp");
            var recentTmp = Path.Combine(backupDir, "quartz-20261211-010000.db.tmp");
            await File.WriteAllTextAsync(staleTmp, "stale");
            await File.WriteAllTextAsync(recentTmp, "recent");
            File.SetLastWriteTimeUtc(staleTmp, now.UtcDateTime.AddHours(-25));
            File.SetLastWriteTimeUtc(recentTmp, now.UtcDateTime.AddHours(-2));

            var service = new DatabaseBackupService(
                db,
                BuildConfig(backupDir, keepCount: 7),
                tempDir,
                new FakeDiskSpaceProvider(),
                NullLogger<DatabaseBackupService>.Instance,
                new FakeTimeProvider(now));

            await service.ExecuteBackupAsync();

            Assert.False(File.Exists(staleTmp));
            Assert.True(File.Exists(recentTmp));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_BackupReadOnlyOrInvalidDirectory_DoesNotThrow()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1ErrorPathTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var db = new SchedulerDatabase(tempDir);
            await InitializeDatabaseAsync(db);

            // 以已存在的檔案作為 Directory，保證 Directory.CreateDirectory 觸發 IOException
            string blockingFile = Path.Combine(tempDir, "occupied-file");
            await File.WriteAllTextAsync(blockingFile, "lock");

            var loggerProvider = new ListLoggerProvider();
            var service = new DatabaseBackupService(
                db,
                BuildConfig(blockingFile, keepCount: 7),
                tempDir,
                new FakeDiskSpaceProvider(),
                loggerProvider.CreateTypedLogger<DatabaseBackupService>(),
                TimeProvider.System);

            var ex = await Record.ExceptionAsync(() => service.ExecuteBackupAsync());
            Assert.Null(ex);
            Assert.Contains(loggerProvider.Lines, l => l.Contains("備份失敗"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task M6_BackupDisabledAfterBeingEnabled_RemovesPersistedBackupJob()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "M6BackupTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        WebApplicationFactory<Program> CreateFactory(bool enabled) => new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.UseSetting("DatabaseBackup:Enabled", enabled ? "true" : "false");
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

        try
        {
            var enabledFactory = CreateFactory(enabled: true);
            try
            {
                _ = enabledFactory.CreateClient();
                var scheduler = await enabledFactory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                Assert.NotEmpty(await scheduler.GetTriggersOfJob(SystemJobs.DatabaseBackupJobKey));
            }
            finally
            {
                await ShutdownFactoryAsync(enabledFactory);
                Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
                SqliteConnection.ClearAllPools();
            }

            var disabledFactory = CreateFactory(enabled: false);
            try
            {
                _ = disabledFactory.CreateClient();
                var scheduler = await disabledFactory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
                Assert.False(await scheduler.CheckExists(SystemJobs.DatabaseBackupJobKey));
                Assert.Empty(await scheduler.GetTriggersOfJob(SystemJobs.DatabaseBackupJobKey));
            }
            finally
            {
                await ShutdownFactoryAsync(disabledFactory);
                Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
                SqliteConnection.ClearAllPools();
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_BackupDisabledInConfig_DoesNotRegisterSystemBackupTrigger()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1DisabledTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.UseSetting("DatabaseBackup:Enabled", "false");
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

        try
        {
            _ = factory.CreateClient();
            var scheduler = await factory.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
            var triggers = await scheduler.GetTriggersOfJob(SystemJobs.DatabaseBackupJobKey);
            Assert.Empty(triggers);
        }
        finally
        {
            await ShutdownFactoryAsync(factory);
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task F1_AdminBackupEndpoint_Returns202AndCreatesBackup_NotShownInJobsList()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "F1EndpointTests", Guid.NewGuid().ToString("N"));
        string backupDir = Path.Combine(tempDir, "backups");
        Directory.CreateDirectory(tempDir);
        File.Copy(ResolveTablesSqlitePath(), Path.Combine(tempDir, "tables_sqlite.sql"));

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseContentRoot(tempDir);
                builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://localhost:0");
                builder.UseSetting("DatabaseBackup:Directory", backupDir);
                builder.UseSetting("DatabaseBackup:KeepCount", "7");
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

        try
        {
            var client = factory.CreateClient();

            var jobs = await client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
            Assert.NotNull(jobs);
            Assert.DoesNotContain(jobs!, j => j.JobName == SystemJobs.DatabaseBackupJobName);

            var resp = await client.PostAsync("/api/admin/backup", null);
            Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
            var body = await resp.Content.ReadAsStringAsync();
            Assert.Contains("已排入備份", body);

            string? backupFile = null;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (Directory.Exists(backupDir))
                {
                    backupFile = Directory.EnumerateFiles(backupDir, "quartz-*.db").FirstOrDefault();
                    if (backupFile != null && !File.Exists(backupFile + ".tmp"))
                    {
                        break;
                    }
                }
                await Task.Delay(100);
            }

            Assert.NotNull(backupFile);
            long count = await CountJobsAsync($"Data Source={backupFile};Mode=ReadOnly;Pooling=False");
            Assert.True(count >= 2); // System_LogCleanup + System_DatabaseBackup
        }
        finally
        {
            await ShutdownFactoryAsync(factory);
            Quartz.Logging.LogContext.SetCurrentLogProvider(NullLoggerFactory.Instance);
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static IConfiguration BuildConfig(string directory, int keepCount)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DatabaseBackup:Enabled"] = "true",
                ["DatabaseBackup:Directory"] = directory,
                ["DatabaseBackup:KeepCount"] = keepCount.ToString(),
                ["DatabaseBackup:TimeoutSeconds"] = "1800"
            })
            .Build();
    }

    private static async Task InitializeDatabaseAsync(ISchedulerDatabase db)
    {
        var tableSql = await File.ReadAllTextAsync(ResolveTablesSqlitePath());
        await using var conn = db.CreateConnection();
        await conn.OpenAsync();
        await using var walCmd = conn.CreateCommand();
        walCmd.CommandText = "PRAGMA journal_mode=WAL;";
        await walCmd.ExecuteNonQueryAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = tableSql;
        await cmd.ExecuteNonQueryAsync();
        SchedulerSchemaAndBackfill.EnsureTables(conn);
    }

    private static async Task<long> CountJobsAsync(string connectionString)
    {
        await using var conn = new SqliteConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM QRTZ_JOB_DETAILS;";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task ShutdownFactoryAsync(WebApplicationFactory<Program> factory)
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
