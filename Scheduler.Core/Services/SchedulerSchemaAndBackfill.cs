using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Scheduler.Core.Services;

/// <summary>
/// 確保 JobRunSummary 與 JobExecutionOutputs 資料表存在，並在初次升級時回填既有歷史摘要。
/// </summary>
public static class SchedulerSchemaAndBackfill
{
    public static void EnsureSchemaAndBackfill(SqliteConnection connection, ILogger? logger = null)
    {
        EnsureTables(connection);
        BackfillJobRunSummaryIfEmpty(connection, logger);
    }

    public static void EnsureTables(SqliteConnection connection)
    {
        using (var summaryCmd = connection.CreateCommand())
        {
            summaryCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS JobRunSummary (
                    JobGroup TEXT NOT NULL,
                    JobName TEXT NOT NULL,
                    LastRunTimeUtc DATETIME,
                    LastResultEventId INTEGER,
                    LastResultTimeUtc DATETIME,
                    LastIsSuccess INTEGER,
                    LastExitCode INTEGER,
                    LastErrorMessage TEXT,
                    PRIMARY KEY (JobGroup, JobName)
                );";
            summaryCmd.ExecuteNonQuery();
        }

        using (var outputsCmd = connection.CreateCommand())
        {
            outputsCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS JobExecutionOutputs (
                    LogId INTEGER PRIMARY KEY,
                    FireTimeUtc DATETIME NOT NULL,
                    StdOut TEXT,
                    StdErr TEXT
                );
                CREATE INDEX IF NOT EXISTS IDX_JobExecutionOutputs_FireTime ON JobExecutionOutputs (FireTimeUtc);";
            outputsCmd.ExecuteNonQuery();
        }

        using (var migrationsCmd = connection.CreateCommand())
        {
            migrationsCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS SchemaMigrations (
                    MigrationId TEXT PRIMARY KEY,
                    AppliedAtUtc DATETIME NOT NULL,
                    Details TEXT
                );";
            migrationsCmd.ExecuteNonQuery();
        }
    }

    public static int BackfillJobRunSummaryIfEmpty(SqliteConnection connection, ILogger? logger = null)
    {
        using var checkSummaryCmd = connection.CreateCommand();
        checkSummaryCmd.CommandText = "SELECT EXISTS(SELECT 1 FROM JobRunSummary);";
        if (Convert.ToInt64(checkSummaryCmd.ExecuteScalar()) != 0)
        {
            return 0;
        }

        using var checkLogsCmd = connection.CreateCommand();
        checkLogsCmd.CommandText = "SELECT EXISTS(SELECT 1 FROM JobExecutionLogs);";
        if (Convert.ToInt64(checkLogsCmd.ExecuteScalar()) == 0)
        {
            return 0;
        }

        var sw = Stopwatch.StartNew();
        using var tx = connection.BeginTransaction();
        int count;

        using (var backfillCmd = connection.CreateCommand())
        {
            backfillCmd.Transaction = tx;
            backfillCmd.CommandText = @"
                WITH LastRun AS (
                    SELECT JobGroup, JobName, FireTimeUtc,
                           ROW_NUMBER() OVER (PARTITION BY JobGroup, JobName ORDER BY FireTimeUtc DESC, Id DESC) AS rn
                    FROM JobExecutionLogs
                    WHERE EventId = 100
                ),
                LastResult AS (
                    SELECT JobGroup, JobName, EventId, FireTimeUtc, IsSuccess, ExitCode, ErrorMessage,
                           ROW_NUMBER() OVER (PARTITION BY JobGroup, JobName ORDER BY FireTimeUtc DESC, Id DESC) AS rn
                    FROM JobExecutionLogs
                    WHERE EventId IN (201, 203, 322, 323, 328, 330, 331, 332)
                       OR EventId IS NULL
                       OR EventId = 0
                ),
                AllJobs AS (
                    SELECT JobGroup, JobName FROM LastRun WHERE rn = 1
                    UNION
                    SELECT JobGroup, JobName FROM LastResult WHERE rn = 1
                )
                INSERT INTO JobRunSummary (
                    JobGroup, JobName, LastRunTimeUtc, LastResultEventId, LastResultTimeUtc, LastIsSuccess, LastExitCode, LastErrorMessage
                )
                SELECT
                    a.JobGroup,
                    a.JobName,
                    lr.FireTimeUtc,
                    COALESCE(lres.EventId, 0),
                    lres.FireTimeUtc,
                    lres.IsSuccess,
                    lres.ExitCode,
                    CASE
                        WHEN lres.ErrorMessage IS NOT NULL AND LENGTH(lres.ErrorMessage) > 500
                        THEN SUBSTR(lres.ErrorMessage, 1, 500)
                        ELSE lres.ErrorMessage
                    END
                FROM AllJobs a
                LEFT JOIN LastRun lr ON lr.JobGroup = a.JobGroup AND lr.JobName = a.JobName AND lr.rn = 1
                LEFT JOIN LastResult lres ON lres.JobGroup = a.JobGroup AND lres.JobName = a.JobName AND lres.rn = 1;";
            count = backfillCmd.ExecuteNonQuery();
        }

        tx.Commit();
        sw.Stop();
        logger?.LogInformation("初次啟動已回填 JobRunSummary 摘要表：Count={Count}, ElapsedMs={ElapsedMs}", count, sw.ElapsedMilliseconds);
        return count;
    }
}
