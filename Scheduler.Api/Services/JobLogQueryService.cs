using Microsoft.Data.Sqlite;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Services;

public interface IJobLogQueryService
{
    Task<JobRunSummary> GetRunSummaryAsync(CancellationToken cancellationToken = default);
    Task<List<JobLogEntry>> GetJobLogsAsync(string group, string name);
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
            await AddLastRunResultsAsync(conn, summary, cancellationToken);
            await AddLastRunTimesAsync(conn, summary, cancellationToken);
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

    private static async Task AddLastRunResultsAsync(SqliteConnection conn, JobRunSummary summary, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            WITH RankedResults AS (
                SELECT JobGroup, JobName, ExitCode, IsSuccess, ErrorMessage, EventId,
                       ROW_NUMBER() OVER (
                           PARTITION BY JobGroup, JobName
                           ORDER BY FireTimeUtc DESC, Id DESC
                       ) AS RowNumber
                FROM JobExecutionLogs
                WHERE EventId IN (201, 203, 322, 323, 328, 330, 331)
                   OR EventId IS NULL
                   OR EventId = 0
            )
            SELECT JobGroup, JobName, ExitCode, IsSuccess, ErrorMessage, EventId
            FROM RankedResults
            WHERE RowNumber = 1";

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string key = $"{reader.GetString(0)}::{reader.GetString(1)}";
            int? exitCode = reader.IsDBNull(2) ? null : reader.GetInt32(2);
            bool isSuccess = reader.GetInt32(3) == 1;
            string? errMsg = reader.IsDBNull(4) ? null : reader.GetString(4);
            int eventId = reader.IsDBNull(5) ? 0 : reader.GetInt32(5);

            var result = JobLogDisplayMapper.ToLastRunResult(eventId, isSuccess, exitCode, errMsg);
            if (result != null)
            {
                summary.LastRunResults[key] = result;
            }
        }
    }

    private static async Task AddLastRunTimesAsync(SqliteConnection conn, JobRunSummary summary, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            WITH RankedTriggers AS (
                SELECT JobGroup, JobName, FireTimeUtc,
                       ROW_NUMBER() OVER (
                           PARTITION BY JobGroup, JobName
                           ORDER BY FireTimeUtc DESC, Id DESC
                       ) AS RowNumber
                FROM JobExecutionLogs
                WHERE EventId IN (107, 110)
            )
            SELECT JobGroup, JobName, FireTimeUtc
            FROM RankedTriggers
            WHERE RowNumber = 1";

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string key = $"{reader.GetString(0)}::{reader.GetString(1)}";
            summary.LastRunTimes[key] = reader.GetDateTime(2);
        }
    }

    public async Task<List<JobLogEntry>> GetJobLogsAsync(string group, string name)
    {
        await using var conn = _database.CreateConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM JobExecutionLogs WHERE JobName = @JobName AND JobGroup = @JobGroup AND FireTimeUtc >= datetime('now', '-7 days') ORDER BY FireTimeUtc DESC, Id DESC LIMIT 2000";
        cmd.Parameters.AddWithValue("@JobName", name);
        cmd.Parameters.AddWithValue("@JobGroup", group);

        var logs = new List<JobLogEntry>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            bool isSuccess = reader.GetInt32(5) == 1;
            string? errMsg = reader.IsDBNull(9) ? null : reader.GetString(9);
            int eventId = reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetInt32(11) : 0;
            eventId = JobLogDisplayMapper.NormalizeLegacyEventId(eventId, isSuccess, errMsg);

            logs.Add(new JobLogEntry
            {
                Id = reader.GetInt32(0),
                JobName = reader.GetString(1),
                JobGroup = reader.GetString(2),
                FireTimeUtc = reader.GetDateTime(3),
                RunTimeMs = reader.GetInt64(4),
                IsSuccess = isSuccess,
                ExitCode = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                StdOut = reader.IsDBNull(7) ? null : reader.GetString(7),
                StdErr = reader.IsDBNull(8) ? null : reader.GetString(8),
                ErrorMessage = errMsg,
                CorrelationId = reader.FieldCount > 10 && !reader.IsDBNull(10) ? reader.GetString(10) : string.Empty,
                EventId = eventId
            });
        }

        return logs;
    }
}
