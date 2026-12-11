using Microsoft.Data.Sqlite;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public interface IJobLogQueryService
{
    Task<JobRunSummary> GetRunSummaryAsync(CancellationToken cancellationToken = default);
    Task<List<JobLogEntry>> GetJobLogsAsync(
        string group,
        string name,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int? limit = null,
        int? offset = null,
        int? eventId = null);
    Task<List<JobLogEntry>> QueryLogsAsync(
        DateTime fromUtc,
        DateTime toUtc,
        IReadOnlyCollection<int>? eventIds = null,
        string? group = null,
        string? name = null,
        bool onlyResults = true,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default);
    Task<JobLogOutputDto?> GetJobLogOutputAsync(string group, string name, long logId);
}

public sealed class JobRunSummary
{
    public Dictionary<string, string> LastRunResults { get; } = new();
    public Dictionary<string, DateTime> LastRunTimes { get; } = new();
}

public class JobLogQueryService : IJobLogQueryService
{
    private readonly ISchedulerDatabase _database;

    public JobLogQueryService(ISchedulerDatabase database)
    {
        _database = database;
    }

    public async Task<JobRunSummary> GetRunSummaryAsync(CancellationToken cancellationToken = default)
    {
        var summary = new JobRunSummary();

        try
        {
            await using var conn = _database.CreateConnection();
            await conn.OpenAsync(cancellationToken);
            await LoadSummaryTableAsync(conn, summary, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // The scheduler list should still load even when optional log summary lookup fails.
        }

        return summary;
    }

    private static async Task LoadSummaryTableAsync(SqliteConnection conn, JobRunSummary summary, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT JobGroup, JobName, LastRunTimeUtc, LastResultEventId, LastIsSuccess, LastExitCode, LastErrorMessage
            FROM JobRunSummary;";

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string key = $"{reader.GetString(0)}::{reader.GetString(1)}";
            if (!reader.IsDBNull(2))
            {
                summary.LastRunTimes[key] = reader.GetDateTime(2);
            }

            if (!reader.IsDBNull(3) || !reader.IsDBNull(4))
            {
                int eventId = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
                bool isSuccess = !reader.IsDBNull(4) && reader.GetInt32(4) == 1;
                int? exitCode = reader.IsDBNull(5) ? null : reader.GetInt32(5);
                string? errMsg = reader.IsDBNull(6) ? null : reader.GetString(6);

                var result = JobLogDisplayMapper.ToLastRunResult(eventId, isSuccess, exitCode, errMsg);
                if (result != null)
                {
                    summary.LastRunResults[key] = result;
                }
            }
        }
    }

    public async Task<List<JobLogEntry>> GetJobLogsAsync(
        string group,
        string name,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int? limit = null,
        int? offset = null,
        int? eventId = null)
    {
        int effectiveLimit = Math.Clamp(limit ?? 2000, 1, 5000);
        int effectiveOffset = Math.Max(offset ?? 0, 0);

        await using var conn = _database.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();

        var whereClauses = new List<string>
        {
            "l.JobName = @JobName",
            "l.JobGroup = @JobGroup",
            fromUtc.HasValue ? "l.FireTimeUtc >= @FromUtc" : "l.FireTimeUtc >= datetime('now', '-7 days')"
        };

        if (fromUtc.HasValue)
        {
            cmd.Parameters.AddWithValue("@FromUtc", fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            whereClauses.Add("l.FireTimeUtc <= @ToUtc");
            cmd.Parameters.AddWithValue("@ToUtc", toUtc.Value);
        }

        if (eventId.HasValue)
        {
            whereClauses.Add("l.EventId = @EventId");
            cmd.Parameters.AddWithValue("@EventId", eventId.Value);
        }

        cmd.CommandText = $@"
            SELECT l.Id, l.JobName, l.JobGroup, l.FireTimeUtc, l.RunTimeMs, l.IsSuccess, l.ExitCode,
                   l.ErrorMessage, l.CorrelationId, l.EventId,
                   CASE
                       WHEN EXISTS (SELECT 1 FROM JobExecutionOutputs o WHERE o.LogId = l.Id)
                         OR l.StdOut IS NOT NULL
                         OR l.StdErr IS NOT NULL
                       THEN 1
                       ELSE 0
                   END AS HasOutput
            FROM JobExecutionLogs l
            WHERE {string.Join(" AND ", whereClauses)}
            ORDER BY l.FireTimeUtc DESC, l.Id DESC
            LIMIT @Limit OFFSET @Offset;";
        cmd.Parameters.AddWithValue("@JobName", name);
        cmd.Parameters.AddWithValue("@JobGroup", group);
        cmd.Parameters.AddWithValue("@Limit", effectiveLimit);
        cmd.Parameters.AddWithValue("@Offset", effectiveOffset);

        var logs = new List<JobLogEntry>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            bool isSuccess = reader.GetInt32(5) == 1;
            string? errMsg = reader.IsDBNull(7) ? null : reader.GetString(7);
            int rowEventId = reader.IsDBNull(9) ? 0 : reader.GetInt32(9);
            rowEventId = JobLogDisplayMapper.NormalizeLegacyEventId(rowEventId, isSuccess, errMsg);

            logs.Add(new JobLogEntry
            {
                Id = reader.GetInt32(0),
                JobName = reader.GetString(1),
                JobGroup = reader.GetString(2),
                FireTimeUtc = reader.GetDateTime(3),
                RunTimeMs = reader.GetInt64(4),
                IsSuccess = isSuccess,
                ExitCode = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                StdOut = null,
                StdErr = null,
                ErrorMessage = errMsg,
                CorrelationId = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                EventId = rowEventId,
                HasOutput = reader.GetInt32(10) == 1
            });
        }

        return logs;
    }

    public async Task<List<JobLogEntry>> QueryLogsAsync(
        DateTime fromUtc,
        DateTime toUtc,
        IReadOnlyCollection<int>? eventIds = null,
        string? group = null,
        string? name = null,
        bool onlyResults = true,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        int effectiveLimit = Math.Clamp(limit, 1, 1000);
        int effectiveOffset = Math.Max(offset, 0);

        List<int>? effectiveEventIds = null;
        if (eventIds != null && eventIds.Count > 0)
        {
            effectiveEventIds = onlyResults
                ? eventIds.Where(SchedulerEventIds.IsResultEvent).Distinct().ToList()
                : eventIds.Distinct().ToList();

            if (effectiveEventIds.Count == 0)
            {
                return new List<JobLogEntry>();
            }
        }

        await using var conn = _database.CreateConnection();
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();

        // 必須維持對 l.FireTimeUtc 的純粹範圍比對，才能在 3 GB 資料庫上穩定走 IDX_JobExecutionLogs_FireTime
        var whereClauses = new List<string>
        {
            "l.FireTimeUtc >= @FromUtc",
            "l.FireTimeUtc <= @ToUtc",
            "l.JobGroup COLLATE NOCASE <> 'System'",
            "l.JobGroup COLLATE NOCASE <> 'SystemRetry'",
            "l.JobGroup COLLATE NOCASE <> 'SystemStartup'",
            "LOWER(SUBSTR(l.JobGroup, 1, 7)) <> 'system\\'"
        };
        cmd.Parameters.AddWithValue("@FromUtc", fromUtc);
        cmd.Parameters.AddWithValue("@ToUtc", toUtc);

        if (effectiveEventIds != null)
        {
            var paramNames = new List<string>(effectiveEventIds.Count);
            for (int i = 0; i < effectiveEventIds.Count; i++)
            {
                string paramName = $"@Ev{i}";
                paramNames.Add(paramName);
                cmd.Parameters.AddWithValue(paramName, effectiveEventIds[i]);
            }
            whereClauses.Add($"l.EventId IN ({string.Join(", ", paramNames)})");
        }
        else if (onlyResults)
        {
            var resultIds = string.Join(", ", SchedulerEventIds.ResultEventIds);
            whereClauses.Add($"(l.EventId IN ({resultIds}) OR l.EventId IS NULL OR l.EventId = 0)");
        }

        if (!string.IsNullOrWhiteSpace(group))
        {
            var normalizedGroup = NormalizeGroupPath(group);
            if (!string.IsNullOrEmpty(normalizedGroup))
            {
                var groupPrefix = normalizedGroup + "\\";
                whereClauses.Add("(LOWER(l.JobGroup) = LOWER(@GroupExact) OR (LENGTH(l.JobGroup) > @GroupPrefixLen AND LOWER(SUBSTR(l.JobGroup, 1, @GroupPrefixLen)) = LOWER(@GroupPrefix)))");
                cmd.Parameters.AddWithValue("@GroupExact", normalizedGroup);
                cmd.Parameters.AddWithValue("@GroupPrefix", groupPrefix);
                cmd.Parameters.AddWithValue("@GroupPrefixLen", groupPrefix.Length);
            }
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            whereClauses.Add("INSTR(LOWER(l.JobName), LOWER(@NameSub)) > 0");
            cmd.Parameters.AddWithValue("@NameSub", name.Trim());
        }

        cmd.CommandText = $@"
            SELECT l.Id, l.JobName, l.JobGroup, l.FireTimeUtc, l.RunTimeMs, l.IsSuccess, l.ExitCode,
                   l.ErrorMessage, l.CorrelationId, l.EventId,
                   CASE
                       WHEN EXISTS (SELECT 1 FROM JobExecutionOutputs o WHERE o.LogId = l.Id)
                         OR l.StdOut IS NOT NULL
                         OR l.StdErr IS NOT NULL
                       THEN 1
                       ELSE 0
                   END AS HasOutput
            FROM JobExecutionLogs l
            WHERE {string.Join(" AND ", whereClauses)}
            ORDER BY l.FireTimeUtc DESC, l.Id DESC
            LIMIT @Limit OFFSET @Offset;";
        cmd.Parameters.AddWithValue("@Limit", effectiveLimit);
        cmd.Parameters.AddWithValue("@Offset", effectiveOffset);

        var logs = new List<JobLogEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            bool isSuccess = reader.GetInt32(5) == 1;
            string? errMsg = reader.IsDBNull(7) ? null : reader.GetString(7);
            int rowEventId = reader.IsDBNull(9) ? 0 : reader.GetInt32(9);
            rowEventId = JobLogDisplayMapper.NormalizeLegacyEventId(rowEventId, isSuccess, errMsg);

            logs.Add(new JobLogEntry
            {
                Id = reader.GetInt32(0),
                JobName = reader.GetString(1),
                JobGroup = reader.GetString(2),
                FireTimeUtc = reader.GetDateTime(3),
                RunTimeMs = reader.GetInt64(4),
                IsSuccess = isSuccess,
                ExitCode = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                StdOut = null,
                StdErr = null,
                ErrorMessage = errMsg,
                CorrelationId = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                EventId = rowEventId,
                HasOutput = reader.GetInt32(10) == 1
            });
        }

        return logs;
    }

    private static string NormalizeGroupPath(string group)
    {
        var segments = group.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("\\", segments);
    }

    public async Task<JobLogOutputDto?> GetJobLogOutputAsync(string group, string name, long logId)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT COALESCE(o.StdOut, l.StdOut) AS StdOut,
                   COALESCE(o.StdErr, l.StdErr) AS StdErr,
                   CASE WHEN o.LogId IS NOT NULL OR l.StdOut IS NOT NULL OR l.StdErr IS NOT NULL THEN 1 ELSE 0 END AS FoundOutput
            FROM JobExecutionLogs l
            LEFT JOIN JobExecutionOutputs o ON o.LogId = l.Id
            WHERE l.Id = @Id AND l.JobGroup = @JobGroup AND l.JobName = @JobName;";
        cmd.Parameters.AddWithValue("@Id", logId);
        cmd.Parameters.AddWithValue("@JobGroup", group);
        cmd.Parameters.AddWithValue("@JobName", name);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        if (reader.GetInt32(2) == 0)
        {
            return null;
        }

        return new JobLogOutputDto
        {
            StdOut = reader.IsDBNull(0) ? null : reader.GetString(0),
            StdErr = reader.IsDBNull(1) ? null : reader.GetString(1)
        };
    }
}
