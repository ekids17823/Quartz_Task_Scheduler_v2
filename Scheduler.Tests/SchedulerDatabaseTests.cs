using Microsoft.Data.Sqlite;
using Scheduler.Core.Services;
using Xunit;

namespace Scheduler.Tests;

public sealed class SchedulerDatabaseTests
{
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
}
