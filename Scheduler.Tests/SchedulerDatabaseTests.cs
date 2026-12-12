using System.Text.Json;
using Microsoft.Data.Sqlite;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class SchedulerDatabaseTests
{
    [Fact]
    public void b2b_BackfillIncludesDisabledResult()
    {
        using var conn = new SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE JobExecutionLogs (Id INTEGER PRIMARY KEY, JobGroup, JobName, FireTimeUtc, EventId, IsSuccess, ExitCode, ErrorMessage);
            INSERT INTO JobExecutionLogs VALUES (1,'B2','Disabled','2026-01-01',201,1,0,NULL),
                                               (2,'B2','Disabled','2026-01-02',332,0,NULL,'disabled');
            """;
        cmd.ExecuteNonQuery();
        SchedulerSchemaAndBackfill.EnsureSchemaAndBackfill(conn);
        cmd.CommandText = "SELECT LastResultEventId FROM JobRunSummary";
        Assert.Equal(332L, cmd.ExecuteScalar());
    }

    [Fact]
    public void CreateMaintenanceConnection_IsPrivateNonPooledAndUsesShortBusyTimeout()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        var database = new SchedulerDatabase(contentRoot);

        using var connection = database.CreateMaintenanceConnection(5);
        var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);

        Assert.Equal(SqliteOpenMode.ReadWrite, builder.Mode);
        Assert.Equal(SqliteCacheMode.Private, builder.Cache);
        Assert.False(builder.Pooling);
        Assert.Equal(5, builder.DefaultTimeout);
    }

    [Fact]
    public void CreateMaintenanceConnection_ClampsInvalidBusyTimeout()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        var database = new SchedulerDatabase(contentRoot);

        using var connection = database.CreateMaintenanceConnection(0);
        var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);

        Assert.Equal(1, builder.DefaultTimeout);
    }

    [Fact]
    public void R05_DefaultConnection_UsesPrivateCacheNotShared()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "QuartzTaskSchedulerTests", Guid.NewGuid().ToString("N"));
        var database = new SchedulerDatabase(contentRoot);

        using var connection = database.CreateConnection();
        var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);

        Assert.Equal(SqliteCacheMode.Private, builder.Cache);
        Assert.DoesNotContain("synchronous=NORMAL", connection.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void R05_QuartzMisfireThreshold_ConfiguredInSettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var json = File.ReadAllText(Path.Combine(dir!.FullName, "Scheduler.Api", "appsettings.json"));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(60, doc.RootElement.GetProperty("Quartz").GetProperty("MisfireThresholdSeconds").GetInt32());
    }
}
