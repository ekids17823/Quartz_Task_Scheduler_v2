using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Quartz;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace StressSeeder;

public sealed record StressSeederOptions(
    string DbPath,
    int JobCount,
    int Days,
    int RunsPerJobPerDay,
    double OutputRatio,
    int OutputKB,
    bool PausedTriggers);

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // Ignore when host has no attached console handle.
        }

        if (!TryParseArgs(args, out var options, out var error))
        {
            Console.Error.WriteLine($"參數錯誤：{error}");
            PrintUsage();
            return 1;
        }

        string fullDbPath = Path.GetFullPath(options!.DbPath);
        if (IsProductionDbPath(fullDbPath))
        {
            Console.Error.WriteLine($"拒絕操作正式資料庫路徑：{fullDbPath}。請先複製為測試資料庫副本並指定該副本路徑。");
            return 2;
        }

        var parentDir = Path.GetDirectoryName(fullDbPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string tableSqlPath = ResolveTablesSqlitePath();
        if (!File.Exists(tableSqlPath))
        {
            Console.Error.WriteLine($"找不到 Quartz 建表腳本：{tableSqlPath}");
            return 3;
        }

        var sw = Stopwatch.StartNew();
        string connString = $"Data Source={fullDbPath};Cache=Private";

        // 1. 確保資料表與索引存在
        await EnsureSchemaAsync(connString, tableSqlPath);

        // 2. 透過 Quartz PersistentStore 建立真實 Job 與 Trigger（不啟動調度）
        var jobs = await SeedQuartzJobsAsync(connString, options);
        SqliteConnection.ClearAllPools();

        // 3. 灌入模擬事件、輸出分表與摘要表
        var stats = await SeedLogsOutputsAndSummaryAsync(connString, jobs, options);

        // 4. 收斂 WAL 並計算最終資料庫大小
        await using (var conn = new SqliteConnection(connString))
        {
            await conn.OpenAsync();
            await using var ckptCmd = conn.CreateCommand();
            ckptCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await ckptCmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        sw.Stop();
        long fileBytes = new FileInfo(fullDbPath).Length;
        double fileSizeMb = fileBytes / (1024.0 * 1024.0);

        Console.WriteLine("=== 壓力測試資料產生完成 ===");
        Console.WriteLine($"資料庫副本：{fullDbPath}");
        Console.WriteLine("排程器名稱：QuartzScheduler");
        Console.WriteLine($"觸發器預設狀態：{(options.PausedTriggers ? "已暫停 (PAUSED)" : "啟用 (WAITING)")}");
        Console.WriteLine($"建立機制：透過 Quartz PersistentStore 建立真實排程，並以批次交易寫入 JobExecutionLogs / JobExecutionOutputs / JobRunSummary");
        Console.WriteLine($"排程數量：{jobs.Count}");
        Console.WriteLine($"事件總筆數：{stats.TotalLogRows:N0}");
        Console.WriteLine($"輸出總筆數：{stats.TotalOutputRows:N0}");
        Console.WriteLine($"摘要總筆數：{stats.TotalSummaryRows:N0}");
        Console.WriteLine($"資料庫檔案大小：{fileSizeMb:F2} MB ({fileBytes:N0} bytes)");
        Console.WriteLine($"總耗時：{sw.Elapsed.TotalSeconds:F2} 秒");

        return 0;
    }

    private static bool TryParseArgs(string[] args, out StressSeederOptions? options, out string error)
    {
        options = null;
        error = string.Empty;

        string? dbPath = null;
        int jobCount = 100;
        int days = 30;
        int runsPerJobPerDay = 288;
        double outputRatio = 0.1;
        int outputKb = 16;
        bool pausedTriggers = true;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                continue;
            }

            string normalized = arg.TrimStart('-').ToLowerInvariant();
            if (normalized is "h" or "help")
            {
                error = "顯示使用說明";
                return false;
            }

            if (normalized is "pausedtriggers" or "paused-triggers"
                && (i + 1 >= args.Length || args[i + 1].StartsWith('-')))
            {
                pausedTriggers = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"參數 {arg} 缺少對應的值。";
                return false;
            }

            string value = args[++i];
            switch (normalized)
            {
                case "dbpath":
                case "db-path":
                    dbPath = value;
                    break;
                case "jobcount":
                case "job-count":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out jobCount) || jobCount <= 0)
                    {
                        error = "JobCount 必須為正整數。";
                        return false;
                    }
                    break;
                case "days":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out days) || days <= 0)
                    {
                        error = "Days 必須為正整數。";
                        return false;
                    }
                    break;
                case "runsperjobperday":
                case "runs-per-job-per-day":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out runsPerJobPerDay) || runsPerJobPerDay <= 0)
                    {
                        error = "RunsPerJobPerDay 必須為正整數。";
                        return false;
                    }
                    break;
                case "outputratio":
                case "output-ratio":
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out outputRatio) || outputRatio < 0 || outputRatio > 1)
                    {
                        error = "OutputRatio 必須介於 0 至 1 之間。";
                        return false;
                    }
                    break;
                case "outputkb":
                case "output-kb":
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out outputKb) || outputKb < 1 || outputKb > 1024)
                    {
                        error = "OutputKB 必須介於 1 至 1024 之間。";
                        return false;
                    }
                    break;
                case "pausedtriggers":
                case "paused-triggers":
                    var trimmedBool = value.Trim().TrimStart('$');
                    if (!bool.TryParse(trimmedBool, out pausedTriggers))
                    {
                        error = "PausedTriggers 必須為 true 或 false。";
                        return false;
                    }
                    break;
                default:
                    error = $"未知的參數：{arg}";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(dbPath))
        {
            error = "必須明確指定 --db-path（或 -DbPath）資料庫副本路徑，不可省略。";
            return false;
        }

        options = new StressSeederOptions(dbPath.Trim(), jobCount, days, runsPerJobPerDay, outputRatio, outputKb, pausedTriggers);
        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：StressSeeder --db-path <資料庫副本路徑> [--job-count 100] [--days 30] [--runs-per-job-per-day 288] [--output-ratio 0.1] [--output-kb 16] [--paused-triggers true]");
    }

    private static bool IsProductionDbPath(string fullDbPath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var apiDb = Path.GetFullPath(Path.Combine(dir.FullName, "Scheduler.Api", "quartz.db"));
            if (File.Exists(Path.Combine(dir.FullName, "QuartzTaskScheduler.slnx"))
                && string.Equals(fullDbPath, apiDb, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            dir = dir.Parent;
        }

        return false;
    }

    private static string ResolveTablesSqlitePath()
    {
        var nextToExe = Path.Combine(AppContext.BaseDirectory, "tables_sqlite.sql");
        if (File.Exists(nextToExe))
        {
            return nextToExe;
        }

        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "Scheduler.Api", "tables_sqlite.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        return nextToExe;
    }

    private static async Task EnsureSchemaAsync(string connString, string tableSqlPath)
    {
        await using var conn = new SqliteConnection(connString);
        await conn.OpenAsync();

        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY;";
            await pragmaCmd.ExecuteNonQueryAsync();
        }

        bool qrtzExists;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='QRTZ_JOB_DETAILS');";
            qrtzExists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync()) != 0;
        }

        if (!qrtzExists)
        {
            var sql = await File.ReadAllTextAsync(tableSqlPath);
            await using var qrtzCmd = conn.CreateCommand();
            qrtzCmd.CommandText = sql;
            await qrtzCmd.ExecuteNonQueryAsync();
        }

        await using (var logTableCmd = conn.CreateCommand())
        {
            logTableCmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS JobExecutionLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    JobName TEXT NOT NULL,
                    JobGroup TEXT NOT NULL,
                    FireTimeUtc DATETIME NOT NULL,
                    RunTimeMs INTEGER NOT NULL,
                    IsSuccess INTEGER NOT NULL,
                    ExitCode INTEGER,
                    StdOut TEXT,
                    StdErr TEXT,
                    ErrorMessage TEXT,
                    CorrelationId TEXT,
                    EventId INTEGER
                );
                CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_Group_Name_FireTime ON JobExecutionLogs (JobGroup, JobName, FireTimeUtc DESC);
                CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_Event_Group_Name_FireTime ON JobExecutionLogs (EventId, JobGroup, JobName, FireTimeUtc DESC, Id DESC);
                CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_FireTime ON JobExecutionLogs (FireTimeUtc DESC, Id DESC);
                CREATE TABLE IF NOT EXISTS AuditLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EventId INTEGER NOT NULL,
                    EventTimeUtc DATETIME NOT NULL,
                    JobName TEXT NOT NULL,
                    JobGroup TEXT NOT NULL,
                    Description TEXT,
                    AccountName TEXT
                );
                CREATE INDEX IF NOT EXISTS IDX_AuditLogs_EventTime ON AuditLogs (EventTimeUtc DESC, Id DESC);";
            await logTableCmd.ExecuteNonQueryAsync();
        }

        SchedulerSchemaAndBackfill.EnsureTables(conn);
    }

    private static async Task<List<(string Group, string Name)>> SeedQuartzJobsAsync(string connString, StressSeederOptions options)
    {
        var schedulerBuilder = SchedulerBuilder.Create("AUTO", "QuartzScheduler");
        schedulerBuilder.UsePersistentStore(store =>
        {
            store.PerformSchemaValidation = false;
            store.UseProperties = true;
            store.UseMicrosoftSQLite(sqlite => sqlite.ConnectionString = connString);
            store.UseNewtonsoftJsonSerializer();
        });

        var scheduler = await schedulerBuilder.BuildScheduler();
        var triggerFactory = new TriggerFactory();
        var nowUtc = DateTimeOffset.UtcNow;
        var jobs = new List<(string Group, string Name)>(options.JobCount);

        try
        {
            for (int i = 0; i < options.JobCount; i++)
            {
                string group = $"StressGroup_{(i % 5) + 1}";
                string name = $"StressJob_{i + 1:D4}";
                var jobKey = new JobKey(name, group);

                var triggerDto = new TriggerDto
                {
                    TriggerName = $"{name}_Trigger",
                    TriggerGroup = group,
                    StartAt = nowUtc.AddDays(-options.Days),
                    RepeatInterval = 5,
                    RepeatIntervalUnit = "Minute",
                    UiTabType = "Interval"
                };

                var originalTriggersJson = JsonSerializer.Serialize(new[] { triggerDto });
                var detail = JobBuilder.Create<ProcessRunnerJob>()
                    .WithIdentity(jobKey)
                    .WithDescription($"壓力測試排程 #{i + 1}")
                    .UsingJobData("FileName", "cmd.exe")
                    .UsingJobData("Arguments", "/c exit 0")
                    .UsingJobData("WorkingDirectory", "")
                    .UsingJobData("ConcurrencyRule", "DoNotStart")
                    .UsingJobData("IsHidden", "True")
                    .UsingJobData("MaxOutputKB", options.OutputKB.ToString(CultureInfo.InvariantCulture))
                    .UsingJobData("OutputEncoding", "OEM")
                    .UsingJobData("SuccessExitCodes", "0")
                    .UsingJobData("MisfireActionFireAndProceed", "True")
                    .UsingJobData("MisfireGraceMinutes", "10")
                    .UsingJobData("RetryCount", "0")
                    .UsingJobData("RetryDelaySeconds", "60")
                    .UsingJobData("Author", "StressSeeder")
                    .UsingJobData("CreatedAtUtc", nowUtc.AddDays(-options.Days).ToString("O"))
                    .UsingJobData("IsDisabled", options.PausedTriggers ? "True" : "False")
                    .UsingJobData("OriginalTriggers", originalTriggersJson)
                    .StoreDurably()
                    .Build();

                var trigger = triggerFactory.BuildForCreate(jobKey, triggerDto, misfireActionFireAndProceed: true, misfireGraceMinutes: 10);
                var triggers = new HashSet<ITrigger>();
                if (trigger != null)
                {
                    triggers.Add(trigger);
                }

                await scheduler.ScheduleJob(detail, triggers, replace: true);
                if (options.PausedTriggers)
                {
                    await scheduler.PauseJob(jobKey);
                }
                jobs.Add((group, name));
            }
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }

        return jobs;
    }

    private static async Task<(long TotalLogRows, long TotalOutputRows, long TotalSummaryRows)> SeedLogsOutputsAndSummaryAsync(
        string connString,
        List<(string Group, string Name)> jobs,
        StressSeederOptions options)
    {
        var baseStartUtc = DateTime.UtcNow.AddDays(-options.Days);
        double intervalSeconds = 86400.0 / options.RunsPerJobPerDay;
        string sampleStdOut = BuildSampleOutput(options.OutputKB);
        int[] eventSequence =
        {
            SchedulerEventIds.SchedulerTriggered,
            SchedulerEventIds.ActionStarted,
            SchedulerEventIds.WorkStarted,
            SchedulerEventIds.ProcessCreated,
            SchedulerEventIds.ActionCompleted
        };

        long totalLogs = 0;
        long totalOutputs = 0;
        long totalSummaries = 0;
        long runIndex = 0;
        double outputAccumulator = 0.0;

        await using var conn = new SqliteConnection(connString);
        await conn.OpenAsync();
        await using (var pragmaCmd = conn.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY;";
            await pragmaCmd.ExecuteNonQueryAsync();
        }

        var tx = conn.BeginTransaction();
        const int batchEventsThreshold = 50000;
        int currentTxEvents = 0;

        await using var logCmd = conn.CreateCommand();
        logCmd.Transaction = tx;
        logCmd.CommandText = @"
            INSERT INTO JobExecutionLogs (JobName, JobGroup, FireTimeUtc, RunTimeMs, IsSuccess, ExitCode, ErrorMessage, CorrelationId, EventId)
            VALUES (@JobName, @JobGroup, @FireTimeUtc, @RunTimeMs, 1, @ExitCode, NULL, @CorrelationId, @EventId);";
        var pJobName = logCmd.Parameters.Add("@JobName", SqliteType.Text);
        var pJobGroup = logCmd.Parameters.Add("@JobGroup", SqliteType.Text);
        var pFireTime = logCmd.Parameters.Add("@FireTimeUtc", SqliteType.Text);
        var pRunTimeMs = logCmd.Parameters.Add("@RunTimeMs", SqliteType.Integer);
        var pExitCode = logCmd.Parameters.Add("@ExitCode", SqliteType.Integer);
        var pCorr = logCmd.Parameters.Add("@CorrelationId", SqliteType.Text);
        var pEventId = logCmd.Parameters.Add("@EventId", SqliteType.Integer);
        await logCmd.PrepareAsync();

        await using var lastIdCmd = conn.CreateCommand();
        lastIdCmd.Transaction = tx;
        lastIdCmd.CommandText = "SELECT last_insert_rowid();";
        await lastIdCmd.PrepareAsync();

        await using var outCmd = conn.CreateCommand();
        outCmd.Transaction = tx;
        outCmd.CommandText = @"
            INSERT INTO JobExecutionOutputs (LogId, FireTimeUtc, StdOut, StdErr)
            VALUES (@LogId, @FireTimeUtc, @StdOut, NULL);";
        var pOutLogId = outCmd.Parameters.Add("@LogId", SqliteType.Integer);
        var pOutFireTime = outCmd.Parameters.Add("@FireTimeUtc", SqliteType.Text);
        var pOutStdOut = outCmd.Parameters.Add("@StdOut", SqliteType.Text);
        await outCmd.PrepareAsync();

        await using var summaryCmd = conn.CreateCommand();
        summaryCmd.Transaction = tx;
        summaryCmd.CommandText = @"
            INSERT INTO JobRunSummary (JobGroup, JobName, LastRunTimeUtc, LastResultEventId, LastResultTimeUtc, LastIsSuccess, LastExitCode, LastErrorMessage)
            VALUES (@JobGroup, @JobName, @LastRunTimeUtc, @LastResultEventId, @LastResultTimeUtc, 1, 0, NULL)
            ON CONFLICT(JobGroup, JobName) DO UPDATE SET
                LastRunTimeUtc = excluded.LastRunTimeUtc,
                LastResultEventId = excluded.LastResultEventId,
                LastResultTimeUtc = excluded.LastResultTimeUtc,
                LastIsSuccess = excluded.LastIsSuccess,
                LastExitCode = excluded.LastExitCode,
                LastErrorMessage = NULL;";
        var pSumGroup = summaryCmd.Parameters.Add("@JobGroup", SqliteType.Text);
        var pSumName = summaryCmd.Parameters.Add("@JobName", SqliteType.Text);
        var pSumLastRun = summaryCmd.Parameters.Add("@LastRunTimeUtc", SqliteType.Text);
        var pSumEventId = summaryCmd.Parameters.Add("@LastResultEventId", SqliteType.Integer);
        var pSumResultTime = summaryCmd.Parameters.Add("@LastResultTimeUtc", SqliteType.Text);
        await summaryCmd.PrepareAsync();

        int totalRunsPerJob = options.Days * options.RunsPerJobPerDay;

        foreach (var (group, name) in jobs)
        {
            pJobGroup.Value = group;
            pJobName.Value = name;

            DateTime lastRunStartUtc = baseStartUtc;
            DateTime lastResultUtc = baseStartUtc;

            for (int r = 0; r < totalRunsPerJob; r++)
            {
                runIndex++;
                var runTimeUtc = baseStartUtc.AddSeconds(r * intervalSeconds);
                string correlationId = $"stress_{runIndex:X}";
                outputAccumulator += options.OutputRatio;
                bool emitOutput = outputAccumulator >= 1.0;
                if (emitOutput)
                {
                    outputAccumulator -= 1.0;
                }

                for (int eIdx = 0; eIdx < eventSequence.Length; eIdx++)
                {
                    int evId = eventSequence[eIdx];
                    var evTime = runTimeUtc.AddMilliseconds(eIdx * 20);
                    string formattedTime = evTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

                    pFireTime.Value = formattedTime;
                    pRunTimeMs.Value = evId == SchedulerEventIds.ActionCompleted ? 120L : 0L;
                    pExitCode.Value = evId == SchedulerEventIds.ActionCompleted ? 0 : DBNull.Value;
                    pCorr.Value = correlationId;
                    pEventId.Value = evId;
                    await logCmd.ExecuteNonQueryAsync();
                    totalLogs++;
                    currentTxEvents++;

                    if (evId == SchedulerEventIds.WorkStarted)
                    {
                        lastRunStartUtc = evTime;
                    }
                    else if (evId == SchedulerEventIds.ActionCompleted)
                    {
                        lastResultUtc = evTime;
                        if (emitOutput)
                        {
                            long insertedId = Convert.ToInt64(await lastIdCmd.ExecuteScalarAsync());
                            pOutLogId.Value = insertedId;
                            pOutFireTime.Value = formattedTime;
                            pOutStdOut.Value = sampleStdOut;
                            await outCmd.ExecuteNonQueryAsync();
                            totalOutputs++;
                        }
                    }
                }

                if (currentTxEvents >= batchEventsThreshold)
                {
                    await tx.CommitAsync();
                    await tx.DisposeAsync();
                    tx = conn.BeginTransaction();
                    logCmd.Transaction = tx;
                    lastIdCmd.Transaction = tx;
                    outCmd.Transaction = tx;
                    summaryCmd.Transaction = tx;
                    currentTxEvents = 0;
                }
            }

            pSumGroup.Value = group;
            pSumName.Value = name;
            pSumLastRun.Value = lastRunStartUtc.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            pSumEventId.Value = SchedulerEventIds.ActionCompleted;
            pSumResultTime.Value = lastResultUtc.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            await summaryCmd.ExecuteNonQueryAsync();
            totalSummaries++;
        }

        await tx.CommitAsync();
        await tx.DisposeAsync();

        return (totalLogs, totalOutputs, totalSummaries);
    }

    private static string BuildSampleOutput(int outputKb)
    {
        int targetBytes = outputKb * 1024;
        const string line = "[StressSeeder] 模擬排程執行標準輸出紀錄 0123456789ABCDEF 0123456789ABCDEF\n";
        var sb = new StringBuilder(targetBytes + line.Length);
        while (Encoding.UTF8.GetByteCount(sb.ToString()) < targetBytes)
        {
            sb.Append(line);
        }
        return sb.ToString();
    }
}
