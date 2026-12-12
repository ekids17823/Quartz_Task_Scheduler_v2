using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Scheduler.Core.Constants;

namespace Scheduler.Core.Services;

public interface IJobExecutionLogService
{
    Task SaveAsync(int eventId, string correlation, string name, string group, DateTime fireTime, long runTime, bool isSuccess, int? exitCode, string? stdOut, string? stdErr, string? error);
    Task DeleteSummaryAsync(string group, string name);
}

public class JobExecutionLogService : IJobExecutionLogService
{
    private readonly ILogger<JobExecutionLogService> _logger;
    private readonly ISchedulerDatabase _database;

    public JobExecutionLogService(ILogger<JobExecutionLogService> logger, ISchedulerDatabase database)
    {
        _logger = logger;
        _database = database;
    }

    public async Task SaveAsync(int eventId, string correlation, string name, string group, DateTime fireTime, long runTime, bool isSuccess, int? exitCode, string? stdOut, string? stdErr, string? error)
    {
        try
        {
            await using var conn = _database.CreateConnection();
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();

            long logId;
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO JobExecutionLogs
                    (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, StdOut, StdErr, ErrorMessage, CorrelationId, EventId)
                    VALUES (@Name, @Group, @FireTime, @RunTime, @IsSuccess, @ExitCode, NULL, NULL, @Error, @CorrId, @EventId);
                    SELECT last_insert_rowid();";

                cmd.Parameters.AddWithValue("@Name", name);
                cmd.Parameters.AddWithValue("@Group", group);
                cmd.Parameters.AddWithValue("@FireTime", fireTime);
                cmd.Parameters.AddWithValue("@RunTime", runTime);
                cmd.Parameters.AddWithValue("@IsSuccess", isSuccess ? 1 : 0);
                cmd.Parameters.AddWithValue("@ExitCode", (object?)exitCode ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Error", (object?)error ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@CorrId", correlation);
                cmd.Parameters.AddWithValue("@EventId", eventId);

                logId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }

            if (!string.IsNullOrEmpty(stdOut) || !string.IsNullOrEmpty(stdErr))
            {
                await using var outCmd = conn.CreateCommand();
                outCmd.Transaction = tx;
                outCmd.CommandText = @"
                    INSERT INTO JobExecutionOutputs (LogId, FireTimeUtc, StdOut, StdErr)
                    VALUES (@LogId, @FireTime, @StdOut, @StdErr);";
                outCmd.Parameters.AddWithValue("@LogId", logId);
                outCmd.Parameters.AddWithValue("@FireTime", fireTime);
                outCmd.Parameters.AddWithValue("@StdOut", (object?)stdOut ?? DBNull.Value);
                outCmd.Parameters.AddWithValue("@StdErr", (object?)stdErr ?? DBNull.Value);
                await outCmd.ExecuteNonQueryAsync();
            }

            if (eventId == SchedulerEventIds.WorkStarted)
            {
                await using var sumCmd = conn.CreateCommand();
                sumCmd.Transaction = tx;
                sumCmd.CommandText = @"
                    INSERT INTO JobRunSummary (JobGroup, JobName, LastRunTimeUtc)
                    VALUES (@Group, @Name, @FireTime)
                    ON CONFLICT(JobGroup, JobName) DO UPDATE SET
                        LastRunTimeUtc = excluded.LastRunTimeUtc
                    WHERE JobRunSummary.LastRunTimeUtc IS NULL
                       OR excluded.LastRunTimeUtc >= JobRunSummary.LastRunTimeUtc;";
                sumCmd.Parameters.AddWithValue("@Group", group);
                sumCmd.Parameters.AddWithValue("@Name", name);
                sumCmd.Parameters.AddWithValue("@FireTime", fireTime);
                await sumCmd.ExecuteNonQueryAsync();
            }
            else if (IsResultEvent(eventId))
            {
                string? truncatedError = error != null && error.Length > 500
                    ? error.Substring(0, 500)
                    : error;

                await using var sumCmd = conn.CreateCommand();
                sumCmd.Transaction = tx;
                sumCmd.CommandText = @"
                    INSERT INTO JobRunSummary (JobGroup, JobName, LastResultEventId, LastResultTimeUtc, LastIsSuccess, LastExitCode, LastErrorMessage)
                    VALUES (@Group, @Name, @EventId, @FireTime, @IsSuccess, @ExitCode, @Error)
                    ON CONFLICT(JobGroup, JobName) DO UPDATE SET
                        LastResultEventId = excluded.LastResultEventId,
                        LastResultTimeUtc = excluded.LastResultTimeUtc,
                        LastIsSuccess = excluded.LastIsSuccess,
                        LastExitCode = excluded.LastExitCode,
                        LastErrorMessage = excluded.LastErrorMessage
                    WHERE JobRunSummary.LastResultTimeUtc IS NULL
                       OR excluded.LastResultTimeUtc >= JobRunSummary.LastResultTimeUtc;";
                sumCmd.Parameters.AddWithValue("@Group", group);
                sumCmd.Parameters.AddWithValue("@Name", name);
                sumCmd.Parameters.AddWithValue("@EventId", eventId);
                sumCmd.Parameters.AddWithValue("@FireTime", fireTime);
                sumCmd.Parameters.AddWithValue("@IsSuccess", isSuccess ? 1 : 0);
                sumCmd.Parameters.AddWithValue("@ExitCode", (object?)exitCode ?? DBNull.Value);
                sumCmd.Parameters.AddWithValue("@Error", (object?)truncatedError ?? DBNull.Value);
                await sumCmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            // L-5: 資料庫寫入失敗時，於檔案 log 記錄完整原本要寫的事件內容以利追查
            _logger.LogError(
                ex,
                "無法寫入排程執行日誌，改由檔案紀錄保留原事件內容：Job={JobGroup}/{JobName}, EventId={EventId}, CorrelationId={CorrelationId}, FireTimeUtc={FireTimeUtc:O}, RunTimeMs={RunTimeMs}, IsSuccess={IsSuccess}, ExitCode={ExitCode}, Error={Error}, StdOutLength={StdOutLength}, StdErrLength={StdErrLength}",
                group,
                name,
                eventId,
                correlation,
                fireTime,
                runTime,
                isSuccess,
                exitCode,
                error,
                stdOut?.Length ?? 0,
                stdErr?.Length ?? 0);
        }
    }

    public async Task DeleteSummaryAsync(string group, string name)
    {
        try
        {
            await using var conn = _database.CreateConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM JobRunSummary WHERE JobGroup = @Group AND JobName = @Name;";
            cmd.Parameters.AddWithValue("@Group", group);
            cmd.Parameters.AddWithValue("@Name", name);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "刪除 JobRunSummary 摘要列失敗：{JobGroup}/{JobName}", group, name);
        }
    }

    private static bool IsResultEvent(int eventId) =>
        eventId is SchedulerEventIds.ActionCompleted
            or SchedulerEventIds.ActionFailed
            or SchedulerEventIds.SkippedByConcurrency
            or SchedulerEventIds.SkippedByWeeklyInterval
            or SchedulerEventIds.ActionStopped
            or SchedulerEventIds.ScheduleMissed
            or SchedulerEventIds.SkippedByMisfireGrace
            or SchedulerEventIds.SkippedByDisabled;
}
