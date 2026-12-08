using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class LogCleanupJobTests
{
    [Fact]
    public async Task Execute_DeletesOnlyExpiredExecutionAndAuditRows()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(contentRoot);

        try
        {
            var database = new SchedulerDatabase(contentRoot);
            await CreateSchemaAndSeedAsync(database);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["JobExecutionLogRetentionDays"] = "30",
                    ["AuditLogRetentionDays"] = "365",
                    ["SystemCleanup:DeleteBatchSize"] = "1",
                    ["SystemCleanup:BatchDelayMilliseconds"] = "0",
                    ["SystemCleanup:VacuumMinimumFreeMegabytes"] = "999999",
                    ["SystemCleanup:DeleteStepTimeoutSeconds"] = "30",
                    ["SystemCleanup:TotalTimeoutSeconds"] = "60"
                })
                .Build();
            var job = new LogCleanupJob(NullLogger<LogCleanupJob>.Instance, configuration, database);
            var context = DispatchProxy.Create<IJobExecutionContext, DefaultInterfaceProxy>();

            await job.Execute(context);

            Assert.Equal(1, await CountRowsAsync(database, "JobExecutionLogs"));
            Assert.Equal(1, await CountRowsAsync(database, "AuditLogs"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    [Fact]
    public async Task N14_LogCleanupJob_LogsDatabaseStatsOnCompletion()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(contentRoot);

        try
        {
            var database = new SchedulerDatabase(contentRoot);
            await CreateSchemaAndSeedAsync(database);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["JobExecutionLogRetentionDays"] = "30",
                    ["AuditLogRetentionDays"] = "365",
                    ["SystemCleanup:DeleteBatchSize"] = "10",
                    ["SystemCleanup:BatchDelayMilliseconds"] = "0"
                })
                .Build();
            var logger = new CapturingLogger<LogCleanupJob>();
            var job = new LogCleanupJob(logger, configuration, database);
            var context = DispatchProxy.Create<IJobExecutionContext, DefaultInterfaceProxy>();

            await job.Execute(context);

            Assert.Contains(logger.Messages, m =>
                m.Contains("資料庫統計")
                && m.Contains("DbSizeMB=")
                && m.Contains("WalSizeMB=")
                && m.Contains("JobExecutionLogs=")
                && m.Contains("JobExecutionOutputs=")
                && m.Contains("AuditLogs=")
                && m.Contains("FreePages=")
                && m.Contains("ReclaimableMB="));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private static async Task CreateSchemaAndSeedAsync(ISchedulerDatabase database)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE JobExecutionLogs (Id INTEGER PRIMARY KEY, FireTimeUtc DATETIME NOT NULL);
            CREATE INDEX IDX_TestJobLogs_FireTime ON JobExecutionLogs (FireTimeUtc);
            CREATE TABLE AuditLogs (Id INTEGER PRIMARY KEY, EventTimeUtc DATETIME NOT NULL);
            CREATE INDEX IDX_TestAuditLogs_EventTime ON AuditLogs (EventTimeUtc);
            INSERT INTO JobExecutionLogs (Id, FireTimeUtc) VALUES (1, datetime('now', '-60 days'));
            INSERT INTO JobExecutionLogs (Id, FireTimeUtc) VALUES (2, datetime('now'));
            INSERT INTO AuditLogs (Id, EventTimeUtc) VALUES (1, datetime('now', '-400 days'));
            INSERT INTO AuditLogs (Id, EventTimeUtc) VALUES (2, datetime('now'));
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountRowsAsync(ISchedulerDatabase database, string tableName)
    {
        await using var connection = database.CreateMaintenanceConnection(5);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    public class DefaultInterfaceProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var returnType = targetMethod?.ReturnType;
            return returnType == null || !returnType.IsValueType
                ? null
                : Activator.CreateInstance(returnType);
        }
    }
}
