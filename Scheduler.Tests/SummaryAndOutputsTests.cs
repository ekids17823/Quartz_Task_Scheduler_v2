using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

[Collection("ApiIntegration")]
public sealed class SummaryAndOutputsTests
{
    private readonly HttpClient _client;
    private readonly IServiceProvider _services;

    public SummaryAndOutputsTests(JobsApiIntegrationFixture fixture)
    {
        _client = fixture.Client;
        _services = fixture.Services;
    }

    [Fact]
    public async Task b2a_LateStartWriteCannotRewindLastRun()
    {
        var logs = _services.GetRequiredService<IJobExecutionLogService>();
        var latest = DateTime.UtcNow;
        foreach (var time in new[] { latest, latest.AddSeconds(-10) })
            await logs.SaveAsync(100, "parallel", "LateStart", "B2", time, 0, true, null, null, null, null);

        await using var connection = _services.GetRequiredService<ISchedulerDatabase>().CreateConnection();
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT LastRunTimeUtc FROM JobRunSummary WHERE JobGroup='B2' AND JobName='LateStart'";
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(latest, reader.GetDateTime(0));
    }

    [Fact]
    public async Task N13_SummaryTable_UpdatesTransactionallyOnEventsAndDeletesWithJob()
    {
        var request = new ScheduleRequest
        {
            JobName = "N13SummaryJob",
            JobGroup = "N13Tests",
            FileName = "cmd.exe",
            Arguments = "/c echo hello",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = "N13SumTrigger",
                    TriggerGroup = "N13Tests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var logService = _services.GetRequiredService<IJobExecutionLogService>();
        var t1 = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);
        await logService.SaveAsync(100, "c1", request.JobName, request.JobGroup, t1, 0, true, null, null, null, null);
        await logService.SaveAsync(201, "c1", request.JobName, request.JobGroup, t1.AddSeconds(2), 2000, true, 0, "out1", "err1", null);

        var jobs = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var job = Assert.Single(jobs!, j => j.JobName == request.JobName);
        Assert.Equal("成功執行 (0)", job.LastRunResult);
        Assert.Equal(t1.ToLocalTime(), job.Triggers[0].PreviousFireTime);

        (await _client.DeleteAsync($"/api/jobs/{request.JobGroup}/{request.JobName}")).EnsureSuccessStatusCode();

        var db = _services.GetRequiredService<ISchedulerDatabase>();
        await using var conn = db.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM JobRunSummary WHERE JobGroup = @G AND JobName = @N;";
        cmd.Parameters.AddWithValue("@G", request.JobGroup);
        cmd.Parameters.AddWithValue("@N", request.JobName);
        Assert.Equal(0, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
    }

    [Fact]
    public void N13_SummaryTable_BackfillMatchesLegacyQuery()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new SchedulerDatabase(dir);
            using var conn = db.CreateConnection();
            conn.Open();
            using (var setup = conn.CreateCommand())
            {
                setup.CommandText = """
                    CREATE TABLE JobExecutionLogs (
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
                    );
                    INSERT INTO JobExecutionLogs (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, ErrorMessage, CorrelationId, EventId)
                    VALUES ('LegacyJob', 'G1', '2026-12-01 01:00:00', 0, 1, NULL, NULL, 'c1', 100);
                    INSERT INTO JobExecutionLogs (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, ErrorMessage, CorrelationId, EventId)
                    VALUES ('LegacyJob', 'G1', '2026-12-01 01:00:05', 5000, 0, 2, 'failed', 'c1', 203);
                    """;
                setup.ExecuteNonQuery();
            }

            SchedulerSchemaAndBackfill.EnsureSchemaAndBackfill(conn);

            using var verify = conn.CreateCommand();
            verify.CommandText = "SELECT LastResultEventId, LastExitCode, LastErrorMessage FROM JobRunSummary WHERE JobGroup='G1' AND JobName='LegacyJob';";
            using var reader = verify.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(203, reader.GetInt32(0));
            Assert.Equal(2, reader.GetInt32(1));
            Assert.Equal("failed", reader.GetString(2));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task N13_OutputsSplitTable_ListOmitsBodyAndOutputEndpointServesNewAndLegacy()
    {
        var request = new ScheduleRequest
        {
            JobName = "N13OutputJob",
            JobGroup = "N13Tests",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = "N13OutTrigger",
                    TriggerGroup = "N13Tests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var logService = _services.GetRequiredService<IJobExecutionLogService>();
        await logService.SaveAsync(201, "corr-new", request.JobName, request.JobGroup, DateTime.UtcNow, 100, true, 0, "new-stdout", "new-stderr", null);

        // 模擬舊資料直接存在主表 StdOut/StdErr
        var db = _services.GetRequiredService<ISchedulerDatabase>();
        await using (var conn = db.CreateConnection())
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO JobExecutionLogs (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, StdOut, StdErr, ErrorMessage, CorrelationId, EventId)
                VALUES (@N, @G, @F, 50, 1, 0, 'legacy-stdout', 'legacy-stderr', NULL, 'corr-old', 201);
                """;
            cmd.Parameters.AddWithValue("@N", request.JobName);
            cmd.Parameters.AddWithValue("@G", request.JobGroup);
            cmd.Parameters.AddWithValue("@F", DateTime.UtcNow.AddMinutes(-1));
            await cmd.ExecuteNonQueryAsync();
        }

        var logs = await _client.GetFromJsonAsync<List<JobLogEntry>>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs");
        Assert.NotNull(logs);
        var newEntry = Assert.Single(logs!, l => l.CorrelationId == "corr-new");
        var legacyEntry = Assert.Single(logs!, l => l.CorrelationId == "corr-old");
        Assert.Null(newEntry.StdOut);
        Assert.Null(newEntry.StdErr);
        Assert.True(newEntry.HasOutput);
        Assert.True(legacyEntry.HasOutput);

        var newOut = await _client.GetFromJsonAsync<JobLogOutputDto>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs/{newEntry.Id}/output");
        Assert.Equal("new-stdout", newOut!.StdOut);
        Assert.Equal("new-stderr", newOut.StdErr);

        var legacyOut = await _client.GetFromJsonAsync<JobLogOutputDto>($"/api/jobs/{request.JobGroup}/{request.JobName}/logs/{legacyEntry.Id}/output");
        Assert.Equal("legacy-stdout", legacyOut!.StdOut);
        Assert.Equal("legacy-stderr", legacyOut.StdErr);

        var notFound = await _client.GetAsync($"/api/jobs/{request.JobGroup}/{request.JobName}/logs/99999999/output");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
    }

    [Fact]
    public async Task N13_LogCleanupJob_DeletesExpiredOutputsAndKeepsSummary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var db = new SchedulerDatabase(dir);
            await using (var conn = db.CreateConnection())
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE JobExecutionLogs (Id INTEGER PRIMARY KEY, FireTimeUtc DATETIME NOT NULL);
                    CREATE TABLE AuditLogs (Id INTEGER PRIMARY KEY, EventTimeUtc DATETIME NOT NULL);
                    """;
                await cmd.ExecuteNonQueryAsync();
                SchedulerSchemaAndBackfill.EnsureTables(conn);

                await using var seed = conn.CreateCommand();
                seed.CommandText = """
                    INSERT INTO JobExecutionLogs (Id, FireTimeUtc) VALUES (1, datetime('now', '-60 days'));
                    INSERT INTO JobExecutionLogs (Id, FireTimeUtc) VALUES (2, datetime('now'));
                    INSERT INTO JobExecutionOutputs (LogId, FireTimeUtc, StdOut, StdErr) VALUES (1, datetime('now', '-60 days'), 'old', NULL);
                    INSERT INTO JobExecutionOutputs (LogId, FireTimeUtc, StdOut, StdErr) VALUES (2, datetime('now'), 'new', NULL);
                    INSERT INTO JobRunSummary (JobGroup, JobName, LastResultEventId) VALUES ('G1', 'IdleJob', 201);
                    """;
                await seed.ExecuteNonQueryAsync();
            }

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["JobExecutionLogRetentionDays"] = "30",
                    ["AuditLogRetentionDays"] = "365",
                    ["SystemCleanup:DeleteBatchSize"] = "1",
                    ["SystemCleanup:BatchDelayMilliseconds"] = "0"
                })
                .Build();
            var cleanup = new LogCleanupJob(NullLogger<LogCleanupJob>.Instance, config, db);
            var ctx = System.Reflection.DispatchProxy.Create<IJobExecutionContext, LogCleanupJobTests.DefaultInterfaceProxy>();
            await cleanup.Execute(ctx);

            await using var verifyConn = db.CreateMaintenanceConnection(5);
            await verifyConn.OpenAsync();
            await using var c1 = verifyConn.CreateCommand();
            c1.CommandText = "SELECT COUNT(*) FROM JobExecutionOutputs;";
            Assert.Equal(1, Convert.ToInt64(await c1.ExecuteScalarAsync()));

            await using var c2 = verifyConn.CreateCommand();
            c2.CommandText = "SELECT COUNT(*) FROM JobRunSummary WHERE JobName = 'IdleJob';";
            Assert.Equal(1, Convert.ToInt64(await c2.ExecuteScalarAsync()));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task N13_DatabaseWriteFailure_LogsOriginalEventToFileLogger()
    {
        var dir = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 指向一個不存在於可寫磁碟目錄的 DB 路徑（用目錄當成檔名造成 SqliteException）
            var badDbPath = Path.Combine(dir, "locked_dir");
            Directory.CreateDirectory(badDbPath);
            var brokenDb = new BrokenDatabaseStub(badDbPath);
            var logger = new MemoryLogger<JobExecutionLogService>();
            var service = new JobExecutionLogService(logger, brokenDb);

            await service.SaveAsync(203, "corr-db-fail", "FailJob", "G1", DateTime.UtcNow, 123, false, 9, "out", "err", "Boom");

            Assert.Contains(logger.Entries, e =>
                e.Contains("FailJob")
                && e.Contains("EventId=203")
                && e.Contains("corr-db-fail")
                && e.Contains("Boom"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task M4_SummaryTable_LateWrittenEarlier330DoesNotOverwriteNewer201()
    {
        var request = new ScheduleRequest
        {
            JobName = "M4SummaryOrderJob",
            JobGroup = "M4Tests",
            FileName = "cmd.exe",
            Arguments = "/c echo ok",
            IsHidden = true,
            Triggers = new List<TriggerDto>
            {
                new()
                {
                    TriggerName = "M4SumTrigger",
                    TriggerGroup = "M4Tests",
                    StartAt = DateTimeOffset.UtcNow.AddHours(1),
                    UiTabType = "OneTime"
                }
            }
        };
        (await _client.PostAsJsonAsync("/api/jobs", request)).EnsureSuccessStatusCode();

        var logService = _services.GetRequiredService<IJobExecutionLogService>();
        var t201 = new DateTime(2026, 12, 10, 8, 0, 10, DateTimeKind.Utc);
        await logService.SaveAsync(201, "corr-201", request.JobName, request.JobGroup, t201, 500, true, 0, null, null, null);
        await logService.SaveAsync(330, "corr-330-old", request.JobName, request.JobGroup, t201.AddSeconds(-5), 0, false, null, null, null, "偵測到錯過排程：較早時間");

        var jobsAfterOld330 = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var jobAfterOld330 = Assert.Single(jobsAfterOld330!, j => j.JobName == request.JobName && j.JobGroup == request.JobGroup);
        Assert.Equal("成功執行 (0)", jobAfterOld330.LastRunResult);

        await logService.SaveAsync(330, "corr-330-new", request.JobName, request.JobGroup, t201.AddSeconds(10), 0, false, null, null, null, "偵測到錯過排程：較晚時間");

        var jobsAfterNew330 = await _client.GetFromJsonAsync<List<JobInfo>>("/api/jobs");
        var jobAfterNew330 = Assert.Single(jobsAfterNew330!, j => j.JobName == request.JobName && j.JobGroup == request.JobGroup);
        Assert.NotEqual("成功執行 (0)", jobAfterNew330.LastRunResult);
    }

    private sealed class BrokenDatabaseStub : ISchedulerDatabase
    {
        public BrokenDatabaseStub(string path)
        {
            DbPath = path;
            ConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString();
        }
        public string DbPath { get; }
        public string ConnectionString { get; }
        public SqliteConnection CreateConnection() => new(ConnectionString);
        public SqliteConnection CreateMaintenanceConnection(int busyTimeoutSeconds) => new(ConnectionString);
    }

    private sealed class MemoryLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add(formatter(state, exception));
    }
}
