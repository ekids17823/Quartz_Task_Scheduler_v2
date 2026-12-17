using Microsoft.Data.Sqlite;
using Quartz;
using Scheduler.Api.Services;
using Scheduler.Core.Constants;
using Scheduler.Core.Jobs;
using Scheduler.Core.Services;

System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

var isTestHost = string.Equals(
    Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"),
    "Testing",
    StringComparison.OrdinalIgnoreCase)
    || AppDomain.CurrentDomain.GetAssemblies().Any(a =>
        string.Equals(a.GetName().Name, "Microsoft.AspNetCore.Mvc.Testing", StringComparison.OrdinalIgnoreCase));

var builder = isTestHost
    ? WebApplication.CreateBuilder(args)
    : WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });

var earlyDb = new SchedulerDatabase(builder.Environment.ContentRootPath);
var earlyDataDir = Path.GetDirectoryName(earlyDb.DbPath) ?? builder.Environment.ContentRootPath;
if (!isTestHost && !builder.Environment.IsEnvironment("Testing"))
{
    if (args.Contains("--clear-manual-stop", StringComparer.OrdinalIgnoreCase))
    {
        Scheduler.Core.Helpers.ManualStopFlagHelper.ClearFlag(earlyDataDir);
    }
    else if (Scheduler.Core.Helpers.ManualStopFlagHelper.ShouldSkipStartupAndCleanStaleFlag(earlyDataDir))
    {
        Environment.ExitCode = 0;
        return;
    }
}

var configuredLogDir = builder.Configuration["ScheduleExecutionFileLog:Directory"];
var earlyLogDir = Path.GetFullPath(Path.Combine(
    builder.Environment.ContentRootPath,
    string.IsNullOrWhiteSpace(configuredLogDir) ? "logs/schedules" : configuredLogDir));

SingleInstanceGuard? instanceGuard = null;
if (!isTestHost && !builder.Environment.IsEnvironment("Testing"))
{
    instanceGuard = SingleInstanceGuard.TryAcquire(earlyDb.DbPath, earlyLogDir);
    if (instanceGuard == null)
    {
        Environment.ExitCode = 1;
        return;
    }
}

using var guardRegistration = instanceGuard;

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<ShutdownReasonTracker>();
builder.Services.AddSingleton<JobConcurrencyGate>();
builder.Services.AddSingleton<ITriggerFactory, TriggerFactory>();
var schedulerDatabase = earlyDb;
builder.Services.AddSingleton<ISchedulerDatabase>(schedulerDatabase);
builder.Services.AddSingleton<IDiskSpaceProvider, SystemDiskSpaceProvider>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new ApiRuntimeInfo(DateTime.UtcNow));
builder.Services.AddSingleton<SystemJobStatusStore>();
builder.Services.AddSingleton<DatabaseBackupService>(sp => new DatabaseBackupService(
    sp.GetRequiredService<ISchedulerDatabase>(),
    sp.GetRequiredService<IConfiguration>(),
    builder.Environment.ContentRootPath,
    sp.GetRequiredService<IDiskSpaceProvider>(),
    sp.GetRequiredService<ILogger<DatabaseBackupService>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<SystemJobStatusStore>()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IAuditContextAccessor, HttpContextAuditContextAccessor>();
builder.Services.AddSingleton<IJobExecutionLogService, JobExecutionLogService>();
builder.Services.AddSingleton<AuditLogService>();
builder.Services.AddSingleton<IAuditLogService>(sp => sp.GetRequiredService<AuditLogService>());
builder.Services.AddSingleton<InstanceStore>();
builder.Services.AddSingleton<IWindowsTaskSource, ComWindowsTaskSource>();
builder.Services.AddSingleton<IWindowsTaskDisabler, ComWindowsTaskDisabler>();
builder.Services.AddScoped<IJobQueryService, JobQueryService>();
builder.Services.AddScoped<IJobRenameService, JobRenameService>();
builder.Services.AddScoped<IJobLogQueryService, JobLogQueryService>();
builder.Services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
builder.Services.AddScoped<IUpcomingScheduleService, UpcomingScheduleService>();
if (OperatingSystem.IsWindows() && !isTestHost && !builder.Environment.IsEnvironment("Testing"))
{
    // 實測確認 WebApplication.CreateBuilder 預設包含 ConsoleLoggerProvider，
    // 在 AllocConsole() 後會與 TrayConsoleLoggerProvider 寫入同一個主控台造成重複輸出與佇列阻塞。
    builder.Logging.ClearProviders();
    builder.Logging.AddDebug();
    builder.Logging.AddProvider(new TrayConsoleLoggerProvider());
}
if (builder.Configuration.GetValue("ScheduleExecutionFileLog:Enabled", true))
{
    builder.Services.AddSingleton<ILoggerProvider>(sp => new ScheduleExecutionFileLoggerProvider(
        sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHostEnvironment>().ContentRootPath));
}
if (OperatingSystem.IsWindows() && !isTestHost && !builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<TrayApplicationService>();
}

// 1. 初始化資料庫
var dbPath = schedulerDatabase.DbPath;
var connString = schedulerDatabase.ConnectionString;

if (!File.Exists(dbPath))
{
    Console.WriteLine("Quartz database not found, initializing...");
    using var connection = new SqliteConnection(connString);
    connection.Open();
    var scriptPath = Path.Combine(builder.Environment.ContentRootPath, "tables_sqlite.sql");
    if (File.Exists(scriptPath))
    {
        var script = File.ReadAllText(scriptPath);
        using var command = connection.CreateCommand();
        command.CommandText = script;
        command.ExecuteNonQuery();
        Console.WriteLine("Quartz SQLite tables created.");
    }
    else
    {
        Console.WriteLine($"WARNING: {scriptPath} not found!");
    }
}

// 確保我們自訂的 Log 資料表存在 (即使 quartz.db 已經被建立了也要檢查)
using (var connection = new SqliteConnection(connString))
{
    connection.Open();
    
    // 開啟 Write-Ahead Logging 模式，大幅提高多環境併發讀寫能力
    using var walCmd = connection.CreateCommand();
    walCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA temp_store=MEMORY;";
    walCmd.ExecuteNonQuery();

    using var logCommand = connection.CreateCommand();
    logCommand.CommandText = @"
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
        );";
    logCommand.ExecuteNonQuery();

    // 為特定高頻查詢的查詢與排序建立索引，避免巨量 log 時引發硬碟排序寫入而開啟失敗
    using var indexCmd = connection.CreateCommand();
    indexCmd.CommandText = "CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_Group_Name_FireTime ON JobExecutionLogs (JobGroup, JobName, FireTimeUtc DESC);";
    indexCmd.ExecuteNonQuery();

    try
    {
        using var alterCmd1 = connection.CreateCommand();
        alterCmd1.CommandText = "ALTER TABLE JobExecutionLogs ADD COLUMN CorrelationId TEXT;";
        alterCmd1.ExecuteNonQuery();
    }
    catch { /* 已經存在的欄位會引發例外，安全忽略 */ }

    try
    {
        using var alterCmd2 = connection.CreateCommand();
        alterCmd2.CommandText = "ALTER TABLE JobExecutionLogs ADD COLUMN EventId INTEGER;";
        alterCmd2.ExecuteNonQuery();
    }
    catch { /* 已經存在的欄位會引發例外，安全忽略 */ }

    // 建立稽核與管理紀錄專用的 AuditLogs
    using var auditCmd = connection.CreateCommand();
    auditCmd.CommandText = @"
        CREATE TABLE IF NOT EXISTS AuditLogs (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            EventId INTEGER NOT NULL,
            EventTimeUtc DATETIME NOT NULL,
            JobName TEXT NOT NULL,
            JobGroup TEXT NOT NULL,
            Description TEXT,
            AccountName TEXT
        );";
    auditCmd.ExecuteNonQuery();

    using var lateIndexCmd = connection.CreateCommand();
    lateIndexCmd.CommandText = @"
        CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_Event_Group_Name_FireTime ON JobExecutionLogs (EventId, JobGroup, JobName, FireTimeUtc DESC, Id DESC);
        CREATE INDEX IF NOT EXISTS IDX_JobExecutionLogs_FireTime ON JobExecutionLogs (FireTimeUtc DESC, Id DESC);
        CREATE INDEX IF NOT EXISTS IDX_AuditLogs_EventTime ON AuditLogs (EventTimeUtc DESC, Id DESC);";
    lateIndexCmd.ExecuteNonQuery();

    SchedulerSchemaAndBackfill.EnsureTables(connection);
}

    // 2. 註冊 Quartz
    var configuredMaxConcurrency = builder.Configuration.GetValue<int?>("Quartz:ThreadPool:MaxConcurrency") ?? 50;
    var configuredMisfireThresholdSeconds = Math.Max(1, builder.Configuration.GetValue<int?>("Quartz:MisfireThresholdSeconds") ?? 60);
    builder.Services.AddSingleton<MisfireOriginalTimeStore>();
    builder.Services.AddSingleton<MisfireRecorderListener>();
    builder.Services.AddQuartz(q =>
    {
        q.AddTriggerListener<MisfireRecorderListener>();
        q.MisfireThreshold = TimeSpan.FromSeconds(configuredMisfireThresholdSeconds);
    q.UseDefaultThreadPool(threadPool =>
    {
        threadPool.MaxConcurrency = configuredMaxConcurrency;
    });

    // 如果想要確保我們能在 DI 容器中拿到 Job，可以設定 Concurrent / Scoped
    
    // 使用資料庫持久化
    q.UsePersistentStore(s =>
    {
        s.PerformSchemaValidation = false;
        s.UseProperties = true;
        s.UseMicrosoftSQLite(sqlite =>
        {
            sqlite.ConnectionString = connString;
        });
        s.UseNewtonsoftJsonSerializer();
    });

    // 註冊系統內部全自動的資料庫清理維護任務
    q.AddJob<LogCleanupJob>(opts => opts.WithIdentity(SystemJobs.LogCleanupJobKey).WithDescription("系統內部每日維護任務：清除過期的歷程與壓縮釋放空間。").StoreDurably());
    q.AddTrigger(opts => opts
        .ForJob(SystemJobs.LogCleanupJobKey)
        .WithIdentity(SystemJobs.LogCleanupTriggerName, SystemJobs.SystemGroup)
        // 預設為每天凌晨 3:00 自動進行掃描與清除
        .WithCronSchedule("0 0 3 * * ?", schedule => schedule.WithMisfireHandlingInstructionDoNothing())
    );

    if (builder.Configuration.GetValue("DatabaseBackup:Enabled", true))
    {
        q.AddJob<DatabaseBackupJob>(opts => opts.WithIdentity(SystemJobs.DatabaseBackupJobKey).WithDescription("系統內部每日維護任務：建立 SQLite 資料庫快照備份。").StoreDurably());
        q.AddTrigger(opts => opts
            .ForJob(SystemJobs.DatabaseBackupJobKey)
            .WithIdentity(SystemJobs.DatabaseBackupTriggerName, SystemJobs.SystemGroup)
            .WithCronSchedule("0 30 3 * * ?", schedule => schedule.WithMisfireHandlingInstructionDoNothing())
        );
    }
});

// 3. 註冊啟動前一次性舊觸發器遷移（必須在 AddQuartzHostedService 之前，避免舊觸發器在啟動瞬間產生補跑風暴）
builder.Services.AddHostedService<StartupLegacyTriggerMigrationService>();

// 3a. 停用資料庫備份時，於 Quartz 啟動前移除先前保存的備份排程
builder.Services.AddHostedService<DisabledBackupCleanupService>();

// 3b. 註冊 API 啟動時觸發服務（StartAsync 於 Quartz 啟動前清理殘留 SystemStartup 觸發器，ApplicationStarted 時再排入一次性啟動觸發器）
builder.Services.AddSingleton<StartupTriggerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StartupTriggerService>());

// 4. 註冊 Quartz 的託管服務 (背景執行)
builder.Services.AddQuartzHostedService(opt =>
{
    opt.WaitForJobsToComplete = true; // 關閉程式時等 Job 跑完
});

var app = builder.Build();
_ = app.Services.GetRequiredService<InstanceStore>();

var lifecycleLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Scheduler.Api.Lifecycle");
using (var backfillConn = schedulerDatabase.CreateConnection())
{
    backfillConn.Open();
    SchedulerSchemaAndBackfill.BackfillJobRunSummaryIfEmpty(backfillConn, lifecycleLogger);
}
var shutdownTracker = app.Services.GetRequiredService<ShutdownReasonTracker>();
if (OperatingSystem.IsWindows())
{
    Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
}

app.Lifetime.ApplicationStarted.Register(() =>
{
    lifecycleLogger.LogInformation(
        "API 啟動：Time={StartupTime}, PID={ProcessId}, ContentRoot={ContentRoot}, DbPath={DbPath}, MaxConcurrency={MaxConcurrency}, MisfireThresholdSeconds={MisfireThresholdSeconds}",
        DateTimeOffset.Now.ToString("yyyy/MM/dd HH:mm:ss"),
        Environment.ProcessId,
        app.Environment.ContentRootPath,
        dbPath,
        configuredMaxConcurrency,
        configuredMisfireThresholdSeconds);
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        var scheduler = app.Services.GetRequiredService<ISchedulerFactory>().GetScheduler().GetAwaiter().GetResult();
        var running = scheduler.GetCurrentlyExecutingJobs().GetAwaiter().GetResult()
            .Select(x => $"{x.JobDetail.Key.Group}/{x.JobDetail.Key.Name}")
            .Distinct()
            .ToList();
        var runningText = running.Count == 0 ? "無" : string.Join(", ", running);
        lifecycleLogger.LogInformation(
            "API 正常結束：Reason={Reason}, RunningJobs={RunningJobs}",
            shutdownTracker.Reason,
            runningText);
    }
    catch (Exception ex)
    {
        lifecycleLogger.LogWarning(ex, "API 正常結束：Reason={Reason}, RunningJobs=無法讀取", shutdownTracker.Reason);
    }
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthorization();

app.MapControllers();

try
{
    app.Run();
}
catch (IOException ex) when (ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 1;
}
finally
{
    if (OperatingSystem.IsWindows())
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
}

void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs args) =>
    shutdownTracker.SetReason("系統關機");

public sealed record ApiRuntimeInfo(DateTime StartedAtUtc);

public partial class Program { }
