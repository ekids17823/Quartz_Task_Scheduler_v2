namespace Scheduler.Core.Services;

public interface IAuditContextAccessor
{
    string? GetClientUser();
    string? GetClientMachine();
}

public interface IAuditLogService
{
    Task SaveAsync(int eventId, string jobName, string jobGroup, string description);
}

public class AuditLogService : IAuditLogService
{
    private readonly ISchedulerDatabase _database;
    private readonly IAuditContextAccessor? _auditContextAccessor;

    public AuditLogService(ISchedulerDatabase database, IAuditContextAccessor? auditContextAccessor = null)
    {
        _database = database;
        _auditContextAccessor = auditContextAccessor;
    }

    public async Task SaveAsync(int eventId, string jobName, string jobGroup, string description)
    {
        try
        {
            await using var conn = _database.CreateConnection();
            await conn.OpenAsync();
            await InsertAsync(conn, null, eventId, jobName, jobGroup, description);
        }
        catch
        {
            // Audit logging must not block scheduler operations.
        }
    }

    public async Task InsertAsync(Microsoft.Data.Sqlite.SqliteConnection conn,
        Microsoft.Data.Sqlite.SqliteTransaction? transaction, int eventId, string jobName, string jobGroup, string description)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = @"
            INSERT INTO AuditLogs (EventId, EventTimeUtc, JobName, JobGroup, Description, AccountName)
            VALUES (@EventId, @EventTimeUtc, @JobName, @JobGroup, @Description, @AccountName)";
        cmd.Parameters.AddWithValue("@EventId", eventId);
        cmd.Parameters.AddWithValue("@EventTimeUtc", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("@JobName", jobName);
        cmd.Parameters.AddWithValue("@JobGroup", jobGroup);
        cmd.Parameters.AddWithValue("@Description", description);
        cmd.Parameters.AddWithValue("@AccountName", BuildAccountName());
        await cmd.ExecuteNonQueryAsync();
    }

    private string BuildAccountName()
    {
        string apiAccount = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string? clientUser = _auditContextAccessor?.GetClientUser()?.Trim();
        string? clientMachine = _auditContextAccessor?.GetClientMachine()?.Trim();

        bool hasUser = !string.IsNullOrWhiteSpace(clientUser);
        bool hasMachine = !string.IsNullOrWhiteSpace(clientMachine);
        if (hasUser && hasMachine)
        {
            return $"{clientUser}@{clientMachine}（經由 {apiAccount}）";
        }

        if (hasUser)
        {
            return $"{clientUser}（經由 {apiAccount}）";
        }

        if (hasMachine)
        {
            return $"@{clientMachine}（經由 {apiAccount}）";
        }

        return apiAccount;
    }
}
