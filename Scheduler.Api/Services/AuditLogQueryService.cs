using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public interface IAuditLogQueryService
{
    Task<List<AuditLogEntry>> GetAuditLogsAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int? limit = null,
        int? offset = null,
        int? eventId = null);
}

public class AuditLogQueryService : IAuditLogQueryService
{
    private readonly ISchedulerDatabase _database;

    public AuditLogQueryService(ISchedulerDatabase database)
    {
        _database = database;
    }

    public async Task<List<AuditLogEntry>> GetAuditLogsAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int? limit = null,
        int? offset = null,
        int? eventId = null)
    {
        int effectiveLimit = Math.Clamp(limit ?? 1000, 1, 5000);
        int effectiveOffset = Math.Max(offset ?? 0, 0);

        await using var conn = _database.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();

        var whereClauses = new List<string>();
        if (fromUtc.HasValue)
        {
            whereClauses.Add("EventTimeUtc >= @FromUtc");
            cmd.Parameters.AddWithValue("@FromUtc", fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            whereClauses.Add("EventTimeUtc <= @ToUtc");
            cmd.Parameters.AddWithValue("@ToUtc", toUtc.Value);
        }

        if (eventId.HasValue)
        {
            whereClauses.Add("EventId = @EventId");
            cmd.Parameters.AddWithValue("@EventId", eventId.Value);
        }

        var whereSql = whereClauses.Count > 0 ? $"WHERE {string.Join(" AND ", whereClauses)} " : string.Empty;
        cmd.CommandText = $"SELECT Id, EventId, EventTimeUtc, JobName, JobGroup, Description, AccountName FROM AuditLogs {whereSql}ORDER BY EventTimeUtc DESC, Id DESC LIMIT @Limit OFFSET @Offset";
        cmd.Parameters.AddWithValue("@Limit", effectiveLimit);
        cmd.Parameters.AddWithValue("@Offset", effectiveOffset);

        var logs = new List<AuditLogEntry>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            logs.Add(new AuditLogEntry
            {
                Id = reader.GetInt32(0),
                EventId = reader.GetInt32(1),
                EventTimeUtc = reader.GetDateTime(2),
                JobName = reader.GetString(3),
                JobGroup = reader.GetString(4),
                Description = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                AccountName = reader.IsDBNull(6) ? string.Empty : reader.GetString(6)
            });
        }

        return logs;
    }
}
