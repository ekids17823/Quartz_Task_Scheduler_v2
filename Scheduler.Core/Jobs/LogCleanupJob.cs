using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Services;

namespace Scheduler.Core.Jobs;

[DisallowConcurrentExecution]
public sealed class LogCleanupJob : IJob
{
    private readonly ILogger<LogCleanupJob> _logger;
    private readonly IConfiguration _configuration;
    private readonly ISchedulerDatabase _database;
    private readonly SystemJobStatusStore? _statusStore;

    public LogCleanupJob(
        ILogger<LogCleanupJob> logger,
        IConfiguration configuration,
        ISchedulerDatabase database,
        SystemJobStatusStore? statusStore = null)
    {
        _logger = logger;
        _configuration = configuration;
        _database = database;
        _statusStore = statusStore;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var options = CleanupOptions.FromConfiguration(_configuration);
        var jobTimer = Stopwatch.StartNew();
        using var totalTimeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        totalTimeout.CancelAfter(options.TotalTimeout);

        var jobCutoffDate = DateTime.UtcNow.AddDays(-options.JobLogRetentionDays);
        var auditCutoffDate = DateTime.UtcNow.AddDays(-options.AuditLogRetentionDays);
        _logger.LogInformation(
            "[系統自動清理] 開始維護。JobLogCutoff={JobCutoff:yyyy-MM-dd}, AuditLogCutoff={AuditCutoff:yyyy-MM-dd}, DeleteTimeout={DeleteTimeout}, CheckpointTimeout={CheckpointTimeout}, VacuumTimeout={VacuumTimeout}, TotalTimeout={TotalTimeout}, BatchSize={BatchSize}",
            jobCutoffDate, auditCutoffDate, options.DeleteTimeout, options.CheckpointTimeout,
            options.VacuumTimeout, options.TotalTimeout, options.DeleteBatchSize);

        string finalResult = "成功";
        string finalMessage = string.Empty;
        try
        {
            var executionDelete = await DeleteExpiredRowsAsync(
                "排程任務日誌", "JobExecutionLogs", "FireTimeUtc", jobCutoffDate, options, totalTimeout.Token);
            if (totalTimeout.IsCancellationRequested)
            {
                LogTotalTimeout(context, jobTimer, options);
                finalResult = "失敗";
                finalMessage = "清理逾時中止";
                return;
            }

            var auditDelete = await DeleteExpiredRowsAsync(
                "稽核日誌", "AuditLogs", "EventTimeUtc", auditCutoffDate, options, totalTimeout.Token);
            if (totalTimeout.IsCancellationRequested)
            {
                LogTotalTimeout(context, jobTimer, options);
                finalResult = "失敗";
                finalMessage = "清理逾時中止";
                return;
            }

            var outputDelete = await DeleteExpiredOutputsIfTableExistsAsync(jobCutoffDate, options, totalTimeout.Token);
            if (totalTimeout.IsCancellationRequested)
            {
                LogTotalTimeout(context, jobTimer, options);
                finalResult = "失敗";
                finalMessage = "清理逾時中止";
                return;
            }

            int totalDeleted = executionDelete.DeletedRows + auditDelete.DeletedRows + outputDelete.DeletedRows;
            _logger.LogInformation(
                "[系統自動清理] 刪除階段完成。排程任務日誌={ExecutionCount} 筆，排程輸出日誌={OutputCount} 筆，稽核日誌={AuditCount} 筆，ElapsedMs={ElapsedMs}",
                executionDelete.DeletedRows, outputDelete.DeletedRows, auditDelete.DeletedRows, jobTimer.ElapsedMilliseconds);

            if (!executionDelete.Completed || !auditDelete.Completed || !outputDelete.Completed)
            {
                _logger.LogWarning("[系統自動清理] 至少一個刪除步驟未完整完成，本次跳過 WAL checkpoint 與 VACUUM，留待下次排程續作。");
                finalResult = "略過";
                finalMessage = $"刪除未完整完成（已刪除 {totalDeleted:N0} 筆），耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
                return;
            }

            if (totalDeleted == 0)
            {
                _logger.LogInformation("[系統自動清理] 沒有過期資料，本次不執行 VACUUM。TotalElapsedMs={ElapsedMs}", jobTimer.ElapsedMilliseconds);
                finalResult = "成功";
                finalMessage = $"刪除 0 筆，耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
                return;
            }

            if (!options.VacuumEnabled)
            {
                _logger.LogInformation(
                    "[系統自動清理] 線上 VACUUM 已停用；已刪除的頁面將由 SQLite 重用，不進行可能阻塞 Scheduler 的實體縮檔。TotalElapsedMs={ElapsedMs}",
                    jobTimer.ElapsedMilliseconds);
                finalResult = "成功";
                finalMessage = $"刪除 {totalDeleted:N0} 筆，耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
                return;
            }

            var before = await ReadDatabaseStatsAsync(options, totalTimeout.Token);
            LogDatabaseStats("VACUUM 前", before);
            if (!ShouldVacuum(before, options))
            {
                _logger.LogInformation(
                    "[系統自動清理] 可回收空間未達門檻，本次跳過 VACUUM。RequiredFreeMB={RequiredFreeMB}, RequiredFreePercent={RequiredFreePercent}, TotalElapsedMs={ElapsedMs}",
                    options.VacuumMinimumFreeMegabytes, options.VacuumMinimumFreePercent, jobTimer.ElapsedMilliseconds);
                finalResult = "成功";
                finalMessage = $"刪除 {totalDeleted:N0} 筆，耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
                return;
            }

            if (!await CheckpointWalAsync(options, totalTimeout.Token) || totalTimeout.IsCancellationRequested)
            {
                _logger.LogWarning("[系統自動清理] WAL checkpoint 未完成或資料庫仍忙碌，本次跳過 VACUUM，避免阻塞 Scheduler 寫入。");
                finalResult = "成功";
                finalMessage = $"刪除 {totalDeleted:N0} 筆（略過 VACUUM），耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
                return;
            }

            var vacuumCompleted = await VacuumAsync(options, totalTimeout.Token);
            if (vacuumCompleted && !totalTimeout.IsCancellationRequested)
            {
                var after = await ReadDatabaseStatsAsync(options, totalTimeout.Token);
                LogDatabaseStats("VACUUM 後", after);
            }
            finalResult = "成功";
            finalMessage = $"刪除 {totalDeleted:N0} 筆，耗時 {jobTimer.Elapsed.TotalSeconds:0.#} 秒";
        }
        catch (OperationCanceledException) when (totalTimeout.IsCancellationRequested)
        {
            LogTotalTimeout(context, jobTimer, options);
            finalResult = "失敗";
            finalMessage = "清理逾時中止";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[系統自動清理] 維護工作發生未預期錯誤。TotalElapsedMs={ElapsedMs}", jobTimer.ElapsedMilliseconds);
            finalResult = "失敗";
            finalMessage = ex.Message;
        }
        finally
        {
            await LogFinalDatabaseSummaryAsync(options);
            _logger.LogInformation("[系統自動清理] 維護工作結束。TotalElapsedMs={ElapsedMs}", jobTimer.ElapsedMilliseconds);
            _statusStore?.Record(SystemJobs.LogCleanupJobName, DateTime.UtcNow, finalResult, finalMessage);
        }
    }

    private async Task<DeleteResult> DeleteExpiredOutputsIfTableExistsAsync(
        DateTime cutoff, CleanupOptions options, CancellationToken totalToken)
    {
        await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
        await connection.OpenAsync(totalToken);
        var exists = await TryCountTableExistsAsync(connection, "JobExecutionOutputs", options.BusyTimeoutSeconds, totalToken);
        if (!exists)
        {
            return new DeleteResult(true, 0);
        }

        return await DeleteExpiredRowsAsync("排程輸出日誌", "JobExecutionOutputs", "FireTimeUtc", cutoff, options, totalToken, "LogId");
    }

    private static async Task<bool> TryCountTableExistsAsync(
        SqliteConnection connection, string tableName, int commandTimeoutSeconds, CancellationToken token)
    {
        await using var existsCmd = connection.CreateCommand();
        existsCmd.CommandTimeout = commandTimeoutSeconds;
        existsCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;";
        existsCmd.Parameters.AddWithValue("@TableName", tableName);
        return Convert.ToInt64(await existsCmd.ExecuteScalarAsync(token)) > 0;
    }

    private async Task<DeleteResult> DeleteExpiredRowsAsync(
        string displayName, string tableName, string cutoffColumn, DateTime cutoff,
        CleanupOptions options, CancellationToken totalToken, string idColumn = "Id")
    {
        var timer = Stopwatch.StartNew();
        var deletedRows = 0;
        var batchCount = 0;
        using var stepTimeout = CancellationTokenSource.CreateLinkedTokenSource(totalToken);
        stepTimeout.CancelAfter(options.DeleteTimeout);

        try
        {
            await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
            await connection.OpenAsync(stepTimeout.Token);

            while (true)
            {
                await using var command = connection.CreateCommand();
                command.CommandTimeout = options.BusyTimeoutSeconds;
                command.CommandText = $"""
                    DELETE FROM {tableName}
                    WHERE {idColumn} IN (
                        SELECT {idColumn} FROM {tableName}
                        WHERE {cutoffColumn} < @Cutoff
                        ORDER BY {idColumn}
                        LIMIT @BatchSize
                    );
                    """;
                command.Parameters.AddWithValue("@Cutoff", cutoff);
                command.Parameters.AddWithValue("@BatchSize", options.DeleteBatchSize);

                using var cancellationRegistration = stepTimeout.Token.Register(command.Cancel);
                var batchDeleted = await command.ExecuteNonQueryAsync(stepTimeout.Token);
                deletedRows += batchDeleted;
                batchCount++;

                if (batchDeleted < options.DeleteBatchSize)
                {
                    break;
                }

                if (batchCount % 10 == 0)
                {
                    _logger.LogInformation(
                        "[系統自動清理] {Step} 刪除進行中。DeletedRows={DeletedRows}, Batches={Batches}, ElapsedMs={ElapsedMs}",
                        displayName, deletedRows, batchCount, timer.ElapsedMilliseconds);
                }

                await Task.Delay(options.BatchDelay, stepTimeout.Token);
            }

            _logger.LogInformation(
                "[系統自動清理] {Step} 刪除完成。DeletedRows={DeletedRows}, Batches={Batches}, ElapsedMs={ElapsedMs}",
                displayName, deletedRows, batchCount, timer.ElapsedMilliseconds);
            return new DeleteResult(true, deletedRows);
        }
        catch (OperationCanceledException) when (!totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[系統自動清理] {Step} 刪除超時，已中止本步驟且不立即重試。DeletedRows={DeletedRows}, Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                displayName, deletedRows, options.DeleteTimeout, timer.ElapsedMilliseconds);
            return new DeleteResult(false, deletedRows);
        }
        catch (SqliteException ex) when (stepTimeout.IsCancellationRequested && !totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "[系統自動清理] {Step} 刪除超時，SQLite 已中止命令。DeletedRows={DeletedRows}, Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                displayName, deletedRows, options.DeleteTimeout, timer.ElapsedMilliseconds);
            return new DeleteResult(false, deletedRows);
        }
        catch (SqliteException ex)
        {
            LogSqliteWarning(displayName + "刪除失敗", ex, timer.ElapsedMilliseconds);
            return new DeleteResult(false, deletedRows);
        }
    }

    private async Task<bool> CheckpointWalAsync(CleanupOptions options, CancellationToken totalToken)
    {
        var timer = Stopwatch.StartNew();
        using var stepTimeout = CancellationTokenSource.CreateLinkedTokenSource(totalToken);
        stepTimeout.CancelAfter(options.CheckpointTimeout);

        try
        {
            await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
            await connection.OpenAsync(stepTimeout.Token);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = options.BusyTimeoutSeconds;
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            using var cancellationRegistration = stepTimeout.Token.Register(command.Cancel);
            await using var reader = await command.ExecuteReaderAsync(stepTimeout.Token);
            if (!await reader.ReadAsync(stepTimeout.Token))
            {
                _logger.LogWarning("[系統自動清理] WAL checkpoint 未回傳狀態，本次不執行 VACUUM。");
                return false;
            }

            var busy = reader.GetInt32(0);
            var logFrames = reader.GetInt32(1);
            var checkpointedFrames = reader.GetInt32(2);
            _logger.LogInformation(
                "[系統自動清理] WAL checkpoint 完成。Busy={Busy}, LogFrames={LogFrames}, CheckpointedFrames={CheckpointedFrames}, ElapsedMs={ElapsedMs}",
                busy, logFrames, checkpointedFrames, timer.ElapsedMilliseconds);
            return busy == 0;
        }
        catch (OperationCanceledException) when (!totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[系統自動清理] WAL checkpoint 超時，本次跳過 VACUUM。Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                options.CheckpointTimeout, timer.ElapsedMilliseconds);
            return false;
        }
        catch (SqliteException ex) when (stepTimeout.IsCancellationRequested && !totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "[系統自動清理] WAL checkpoint 超時，SQLite 已中止命令，本次跳過 VACUUM。Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                options.CheckpointTimeout, timer.ElapsedMilliseconds);
            return false;
        }
        catch (SqliteException ex)
        {
            LogSqliteWarning("WAL checkpoint 失敗", ex, timer.ElapsedMilliseconds);
            return false;
        }
    }

    private async Task<bool> VacuumAsync(CleanupOptions options, CancellationToken totalToken)
    {
        var timer = Stopwatch.StartNew();
        using var stepTimeout = CancellationTokenSource.CreateLinkedTokenSource(totalToken);
        stepTimeout.CancelAfter(options.VacuumTimeout);

        try
        {
            _logger.LogInformation(
                "[系統自動清理] 開始 VACUUM。BusyTimeoutSeconds={BusyTimeoutSeconds}, VacuumTimeout={VacuumTimeout}",
                options.BusyTimeoutSeconds, options.VacuumTimeout);

            await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
            await connection.OpenAsync(stepTimeout.Token);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = options.BusyTimeoutSeconds;
            command.CommandText = "VACUUM;";
            using var cancellationRegistration = stepTimeout.Token.Register(command.Cancel);
            await command.ExecuteNonQueryAsync(stepTimeout.Token);
            _logger.LogInformation("[系統自動清理] VACUUM 完成。ElapsedMs={ElapsedMs}", timer.ElapsedMilliseconds);
            return true;
        }
        catch (OperationCanceledException) when (!totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[系統自動清理] VACUUM 超時並已要求 SQLite 中止；不在本次重試，留待下次排程。Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                options.VacuumTimeout, timer.ElapsedMilliseconds);
            return false;
        }
        catch (SqliteException ex) when (stepTimeout.IsCancellationRequested && !totalToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "[系統自動清理] VACUUM 超時，SQLite 已中止命令；本次不重試。Timeout={Timeout}, ElapsedMs={ElapsedMs}",
                options.VacuumTimeout, timer.ElapsedMilliseconds);
            return false;
        }
        catch (SqliteException ex)
        {
            LogSqliteWarning("VACUUM 失敗；本次不重試，留待下次排程", ex, timer.ElapsedMilliseconds);
            return false;
        }
    }

    private async Task LogFinalDatabaseSummaryAsync(CleanupOptions options)
    {
        try
        {
            using var summaryCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(5, options.BusyTimeoutSeconds)));
            var stats = await ReadDatabaseStatsAsync(options, summaryCts.Token);
            await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
            await connection.OpenAsync(summaryCts.Token);

            var executionCount = await TryCountTableRowsAsync(connection, "JobExecutionLogs", options.BusyTimeoutSeconds, summaryCts.Token);
            var outputsCount = await TryCountTableRowsAsync(connection, "JobExecutionOutputs", options.BusyTimeoutSeconds, summaryCts.Token);
            var auditCount = await TryCountTableRowsAsync(connection, "AuditLogs", options.BusyTimeoutSeconds, summaryCts.Token);

            _logger.LogInformation(
                "[系統自動清理] 資料庫統計。DbSizeMB={DbSizeMB:F2}, WalSizeMB={WalSizeMB:F2}, JobExecutionLogs={JobExecutionLogs}, JobExecutionOutputs={JobExecutionOutputs}, AuditLogs={AuditLogs}, FreePages={FreePages}, ReclaimableMB={ReclaimableMB:F2}",
                stats.DatabaseMegabytes,
                stats.WalMegabytes,
                executionCount,
                outputsCount,
                auditCount,
                stats.FreePages,
                stats.FreeMegabytes);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[系統自動清理] 讀取資料庫統計資訊失敗。");
        }
    }

    private static async Task<long> TryCountTableRowsAsync(
        SqliteConnection connection, string tableName, int commandTimeoutSeconds, CancellationToken token)
    {
        await using var existsCmd = connection.CreateCommand();
        existsCmd.CommandTimeout = commandTimeoutSeconds;
        existsCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @TableName;";
        existsCmd.Parameters.AddWithValue("@TableName", tableName);
        var exists = Convert.ToInt64(await existsCmd.ExecuteScalarAsync(token)) > 0;
        if (!exists)
        {
            return 0;
        }

        await using var countCmd = connection.CreateCommand();
        countCmd.CommandTimeout = commandTimeoutSeconds;
        countCmd.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        return Convert.ToInt64(await countCmd.ExecuteScalarAsync(token));
    }

    private async Task<DatabaseStats> ReadDatabaseStatsAsync(CleanupOptions options, CancellationToken token)
    {
        await using var connection = _database.CreateMaintenanceConnection(options.BusyTimeoutSeconds);
        await connection.OpenAsync(token);
        var pageCount = await ReadPragmaInt64Async(connection, "page_count", options.BusyTimeoutSeconds, token);
        var freePages = await ReadPragmaInt64Async(connection, "freelist_count", options.BusyTimeoutSeconds, token);
        var pageSize = await ReadPragmaInt64Async(connection, "page_size", options.BusyTimeoutSeconds, token);
        return new DatabaseStats(pageCount, freePages, pageSize, GetFileLength(_database.DbPath), GetFileLength(_database.DbPath + "-wal"));
    }

    private static async Task<long> ReadPragmaInt64Async(
        SqliteConnection connection, string pragma, int commandTimeoutSeconds, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = commandTimeoutSeconds;
        command.CommandText = $"PRAGMA {pragma};";
        return Convert.ToInt64(await command.ExecuteScalarAsync(token));
    }

    private static bool ShouldVacuum(DatabaseStats stats, CleanupOptions options) =>
        stats.FreeMegabytes >= options.VacuumMinimumFreeMegabytes
        && stats.FreePercent >= options.VacuumMinimumFreePercent;

    private void LogDatabaseStats(string stage, DatabaseStats stats)
    {
        _logger.LogInformation(
            "[系統自動清理] {Stage}資料庫狀態。DbSizeMB={DbSizeMB:F1}, WalSizeMB={WalSizeMB:F1}, PageCount={PageCount}, FreePages={FreePages}, FreeMB={FreeMB:F1}, FreePercent={FreePercent:F1}",
            stage, stats.DatabaseMegabytes, stats.WalMegabytes, stats.PageCount,
            stats.FreePages, stats.FreeMegabytes, stats.FreePercent);
    }

    private void LogSqliteWarning(string operation, SqliteException ex, long elapsedMilliseconds)
    {
        _logger.LogWarning(
            ex,
            "[系統自動清理] {Operation}。SqliteErrorCode={SqliteErrorCode}, ExtendedErrorCode={ExtendedErrorCode}, IsBusyOrLocked={IsBusyOrLocked}, ElapsedMs={ElapsedMs}",
            operation, ex.SqliteErrorCode, ex.SqliteExtendedErrorCode,
            ex.SqliteErrorCode is 5 or 6, elapsedMilliseconds);
    }

    private void LogTotalTimeout(IJobExecutionContext context, Stopwatch timer, CleanupOptions options)
    {
        if (context.CancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("[系統自動清理] Scheduler 要求中止維護工作。TotalElapsedMs={ElapsedMs}", timer.ElapsedMilliseconds);
        }
        else
        {
            _logger.LogWarning(
                "[系統自動清理] 已達整體超時，後續步驟全部跳過。TotalTimeout={TotalTimeout}, TotalElapsedMs={ElapsedMs}",
                options.TotalTimeout, timer.ElapsedMilliseconds);
        }
    }

    private static long GetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private sealed record CleanupOptions(
        int JobLogRetentionDays, int AuditLogRetentionDays, bool VacuumEnabled, int DeleteBatchSize,
        TimeSpan BatchDelay, int BusyTimeoutSeconds, TimeSpan DeleteTimeout,
        TimeSpan CheckpointTimeout, TimeSpan VacuumTimeout, TimeSpan TotalTimeout,
        int VacuumMinimumFreeMegabytes, double VacuumMinimumFreePercent)
    {
        public static CleanupOptions FromConfiguration(IConfiguration configuration)
        {
            return new CleanupOptions(
                ReadPositiveInt(configuration, "JobExecutionLogRetentionDays", 30),
                ReadPositiveInt(configuration, "AuditLogRetentionDays", 365),
                ReadBoolean(configuration, "SystemCleanup:VacuumEnabled", false),
                ReadPositiveInt(configuration, "SystemCleanup:DeleteBatchSize", 5000),
                TimeSpan.FromMilliseconds(ReadNonNegativeInt(configuration, "SystemCleanup:BatchDelayMilliseconds", 25)),
                ReadPositiveInt(configuration, "SystemCleanup:BusyTimeoutSeconds", 5),
                TimeSpan.FromSeconds(ReadPositiveInt(configuration, "SystemCleanup:DeleteStepTimeoutSeconds", 300)),
                TimeSpan.FromSeconds(ReadPositiveInt(configuration, "SystemCleanup:WalCheckpointTimeoutSeconds", 60)),
                TimeSpan.FromSeconds(ReadPositiveInt(configuration, "SystemCleanup:VacuumTimeoutSeconds", 1800)),
                TimeSpan.FromSeconds(ReadPositiveInt(configuration, "SystemCleanup:TotalTimeoutSeconds", 2700)),
                ReadNonNegativeInt(configuration, "SystemCleanup:VacuumMinimumFreeMegabytes", 64),
                Math.Clamp(ReadDouble(configuration, "SystemCleanup:VacuumMinimumFreePercent", 10d), 0d, 100d));
        }

        private static int ReadPositiveInt(IConfiguration configuration, string key, int fallback) =>
            int.TryParse(configuration[key], out var value) && value > 0 ? value : fallback;

        private static int ReadNonNegativeInt(IConfiguration configuration, string key, int fallback) =>
            int.TryParse(configuration[key], out var value) && value >= 0 ? value : fallback;

        private static double ReadDouble(IConfiguration configuration, string key, double fallback) =>
            double.TryParse(configuration[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;

        private static bool ReadBoolean(IConfiguration configuration, string key, bool fallback) =>
            bool.TryParse(configuration[key], out var value) ? value : fallback;
    }

    private sealed record DeleteResult(bool Completed, int DeletedRows);

    private sealed record DatabaseStats(long PageCount, long FreePages, long PageSize, long DatabaseBytes, long WalBytes)
    {
        public double FreeMegabytes => FreePages * PageSize / 1024d / 1024d;
        public double FreePercent => PageCount == 0 ? 0 : FreePages * 100d / PageCount;
        public double DatabaseMegabytes => DatabaseBytes / 1024d / 1024d;
        public double WalMegabytes => WalBytes / 1024d / 1024d;
    }
}
