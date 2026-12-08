using Microsoft.Data.Sqlite;

namespace Scheduler.Core.Services;

public interface ISchedulerDatabase
{
    string DbPath { get; }
    string ConnectionString { get; }
    SqliteConnection CreateConnection();
    SqliteConnection CreateMaintenanceConnection(int busyTimeoutSeconds);
}

public sealed class SchedulerDatabase : ISchedulerDatabase
{
    public SchedulerDatabase(string contentRootPath)
    {
        DbPath = Path.Combine(contentRootPath, "quartz.db");

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = 30
        };

        ConnectionString = builder.ToString();
    }

    public string DbPath { get; }
    public string ConnectionString { get; }

    public SqliteConnection CreateConnection()
    {
        return new SqliteConnection(ConnectionString);
    }

    public SqliteConnection CreateMaintenanceConnection(int busyTimeoutSeconds)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = Math.Max(1, busyTimeoutSeconds)
        };

        return new SqliteConnection(builder.ToString());
    }
}
