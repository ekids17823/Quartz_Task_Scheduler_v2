namespace Scheduler.Core.Services;

public interface IAuditLogService
{
    Task SaveAsync(int eventId, string jobName, string jobGroup, string description);
}

public class AuditLogService : IAuditLogService
{
    private readonly ISchedulerDatabase _database;

    public AuditLogService(ISchedulerDatabase database)
    {
        _database = database;
    }

    public async Task SaveAsync(int eventId, string jobName, string jobGroup, string description)
    {
        try
        {
            await using var conn = _database.CreateConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO AuditLogs (EventId, EventTimeUtc, JobName, JobGroup, Description, AccountName)
                VALUES (@EventId, @EventTimeUtc, @JobName, @JobGroup, @Description, @AccountName)";
            cmd.Parameters.AddWithValue("@EventId", eventId);
            cmd.Parameters.AddWithValue("@EventTimeUtc", DateTime.UtcNow);
            cmd.Parameters.AddWithValue("@JobName", jobName);
            cmd.Parameters.AddWithValue("@JobGroup", jobGroup);
            cmd.Parameters.AddWithValue("@Description", description);
            cmd.Parameters.AddWithValue("@AccountName", Environment.UserDomainName + "\\" + Environment.UserName);
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            // Audit logging must not block scheduler operations.
        }
    }
}
