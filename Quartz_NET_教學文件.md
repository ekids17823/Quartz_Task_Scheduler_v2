# Quartz.NET 完整使用教學
> 基於 `Quartz_Task_Scheduler_v2` 專案實作，從概念到實戰的逐步說明  
> 文件版本：2026-12-12（同步 05～08 改版後的程式碼；通用的 Quartz.NET 概念章節未變）

---

## 目錄

1. [什麼是 Quartz.NET？](#1-什麼是-quartznet)
2. [專案架構總覽](#2-專案架構總覽)
3. [安裝與初始化](#3-安裝與初始化)
4. [核心概念：Job（工作）](#4-核心概念jobjob工作)
5. [核心概念：Trigger（觸發程序）](#5-核心概念triggertrigger觸發程序)
6. [核心概念：Scheduler（排程器）](#6-核心概念schedulerscheduler排程器)
7. [Cron 表達式完整說明](#7-cron-表達式完整說明)
8. [排程建立與更新：建立 Job + Trigger](#8-排程建立與更新建立-job--trigger)
9. [Trigger 類型詳解](#9-trigger-類型詳解)
10. [Misfire 機制：錯過觸發時該怎麼辦](#10-misfire-機制錯過觸發時該怎麼辦)
11. [並發規則（Concurrency Rule）](#11-並發規則concurrency-rule)
12. [手動觸發與中斷](#12-手動觸發與中斷)
13. [暫停與恢復工作](#13-暫停與恢復工作)
14. [與外部程序整合：ProcessRunnerJob 實作](#14-與外部程序整合processrunnerjob-實作)
15. [超時機制：MaxRunTimeSeconds](#15-超時機制maxruntimeseconds)
16. [執行紀錄（Job Log）與 EventId 設計](#16-執行紀錄job-log與-eventid-設計)
17. [持久化儲存：使用 SQLite](#17-持久化儲存使用-sqlite)
18. [OriginalTriggers：解決讀回 Trigger 設定的難題](#18-originaltriggers解決讀回-trigger-設定的難題)
19. [觸發時機模擬工具（Simulator）](#19-觸發時機模擬工具simulator)
20. [WeeklyInterval：每隔 N 週執行](#20-weeklyinterval每隔-n-週執行)
21. [TriggerDescriptionHelper：人性化排程描述](#21-triggerdescriptionhelper人性化排程描述)
22. [常見錯誤與除錯技巧](#22-常見錯誤與除錯技巧)
23. [2026 穩定性強化：排程隔離、資料庫路徑與關閉流程](#23-2026-穩定性強化排程隔離資料庫路徑與關閉流程)
24. [2026-12 改版新增機制：重試、補跑時間窗、啟動觸發、備份與 Windows 匯入](#24-2026-12-改版新增機制重試補跑時間窗啟動觸發備份與-windows-匯入)

---

## 1. 什麼是 Quartz.NET？

Quartz.NET 是一個功能強大的 .NET 開源排程框架，用來取代 Windows 工作排程器。它的三個核心元素是：

| 元素 | 說明 |
|------|------|
| **Job** | 要執行的工作邏輯（實作 `IJob` 介面） |
| **Trigger** | 觸發工作的時間規則（何時、多久觸發一次） |
| **Scheduler** | 排程引擎，管理所有 Job 和 Trigger 的運作 |

**本專案採用 ASP.NET Core Web API + WPF UI** 的架構，以 Quartz.NET 作為核心引擎，實現：
- 新增、編輯、複製、刪除排程任務
- 多種觸發模式（僅一次、定期循環、每天／每隔 N 天、每週／每隔 N 週、每月、API 啟動時）
- 跨重開機持久化（SQLite 資料庫，WAL 模式）
- 手動觸發、中斷、暫停（停用）、恢復（啟用）
- 錯過排程紀錄與補跑時間窗、失敗自動重試、可設定的成功結束代碼
- 每日日誌清理與資料庫備份、從 Windows 工作排程器匯入

---

## 2. 專案架構總覽

```
Quartz_Task_Scheduler_v2/
├── Scheduler.Api/                        # ASP.NET Core Web API（Quartz 引擎宿主＋通知區域圖示）
│   ├── Program.cs                        # 單一執行個體鎖、資料庫初始化、Quartz 與 Hosted Service 註冊
│   ├── Controllers/
│   │   ├── JobsController.cs             # 排程 CRUD、執行／中斷／停用／啟用、日誌、匯出入
│   │   ├── TriggersController.cs         # POST /api/triggers/preview：預覽未來觸發時間
│   │   ├── AdminController.cs            # 觸發器重建、手動備份
│   │   ├── WindowsTasksController.cs     # Windows 工作排程器讀取與轉換（唯讀）
│   │   └── HealthController.cs
│   └── Services/                         # 查詢服務、啟動遷移、啟動觸發、單一執行個體、檔案日誌…
│
├── Scheduler.Core/                       # 共用函式庫
│   ├── Jobs/
│   │   ├── ProcessRunnerJob.cs           # IJob：執行外部程序
│   │   ├── LogCleanupJob.cs              # 每日 03:00 清理過期紀錄
│   │   └── DatabaseBackupJob.cs          # 每日 03:30 資料庫備份
│   ├── Services/
│   │   ├── TriggerFactory.cs             # TriggerDto → Quartz Trigger 的唯一入口
│   │   ├── JobConcurrencyGate.cs         # 並發規則（DoNotStart / StopExisting）
│   │   ├── MisfireRecorderListener.cs    # 錯過排程紀錄（背景寫入 330）
│   │   ├── JobExecutionLogService.cs     # 執行紀錄、輸出分表、摘要表寫入
│   │   └── WindowsTaskXmlConverter.cs    # Windows 工作 XML → ScheduleRequest
│   ├── Helpers/                          # JobDataMapExtensions、WeeklyIntervalHelper、ExitCodeMatcher…
│   ├── Constants/                        # SchedulerEventIds、SystemJobs
│   └── Models/                           # ScheduleRequest、TriggerDto、JobInfo…
│
├── Scheduler.Ui/                         # WPF 桌面介面
├── Scheduler.Simulator/                  # 舊版觸發時機模擬工具（已由預覽 API 取代，見第 19 章）
├── Scheduler.Tests/                      # xUnit 測試
└── tools/、scripts/                      # 壓測資料工具、圖示產生工具、常駐工作註冊腳本
```

## 3. 安裝與初始化

### 安裝 NuGet 套件

本專案實際引用的套件（版本見各 `.csproj`）：

```bash
dotnet add package Quartz.AspNetCore           # 含 Quartz 與 Hosted Service 整合
dotnet add package Quartz.Serialization.Json   # 持久化序列化
dotnet add package Microsoft.Data.Sqlite
```

### 在 `Program.cs` 初始化 Quartz

以下為 `Scheduler.Api/Program.cs` 的精簡版，保留與 Quartz 相關的重點：

```csharp
// 1. 連線字串集中由 SchedulerDatabase 產生（Cache=Private、Pooling、Default Timeout=30）
var schedulerDatabase = new SchedulerDatabase(builder.Environment.ContentRootPath);
var connString = schedulerDatabase.ConnectionString;

// 2. 資料庫初始化：不存在時執行 tables_sqlite.sql，並啟用 WAL、建立自訂資料表
//    （JobExecutionLogs、AuditLogs 由 Program.cs 建立；
//      JobRunSummary、JobExecutionOutputs、SchemaMigrations 由 SchedulerSchemaAndBackfill.EnsureTables 建立）

// 3. 註冊 Quartz
builder.Services.AddQuartz(q =>
{
    q.AddTriggerListener<MisfireRecorderListener>();                 // 錯過排程紀錄
    q.MisfireThreshold = TimeSpan.FromSeconds(misfireThresholdSeconds); // Quartz:MisfireThresholdSeconds，預設 60
    q.UseDefaultThreadPool(tp => tp.MaxConcurrency = maxConcurrency);   // Quartz:ThreadPool:MaxConcurrency，預設 50

    q.UsePersistentStore(s =>
    {
        s.PerformSchemaValidation = false;
        s.UseProperties = true;              // JobDataMap 只能存字串
        s.UseMicrosoftSQLite(sqlite => sqlite.ConnectionString = connString);
        s.UseNewtonsoftJsonSerializer();
    });

    // 系統內部排程（群組 System，主畫面不顯示）
    q.AddJob<LogCleanupJob>(...);       // 每天 03:00
    q.AddJob<DatabaseBackupJob>(...);   // 每天 03:30（DatabaseBackup:Enabled=true 時）
});

// 4. 必須在 Quartz 開始觸發「之前」完成的 Hosted Service（註冊順序就是啟動順序）
builder.Services.AddHostedService<StartupLegacyTriggerMigrationService>(); // 舊觸發器一次性遷移
builder.Services.AddHostedService<DisabledBackupCleanupService>();        // 關閉備份時移除備份排程
builder.Services.AddHostedService(sp => sp.GetRequiredService<StartupTriggerService>()); // 清除殘留啟動觸發器

// 5. Quartz 本身
builder.Services.AddQuartzHostedService(opt => opt.WaitForJobsToComplete = true);
```

> **重點說明**
> - `UseProperties = true` 代表 JobDataMap 的值都以字串存入資料庫，放入 `int`、`bool` 會在持久化時失敗；讀取時請使用 `JobDataMapExtensions`（見 4 章）。
> - 需要在 Quartz 觸發前處理資料的服務，一定要註冊在 `AddQuartzHostedService` 之前；否則舊資料可能在啟動瞬間就觸發（這是升級時「補跑風暴」的成因）。
> - `Program.cs` 最前面另有 `SingleInstanceGuard`（具名 Mutex），同一個資料庫只允許一個 API 執行，第二個會寫一行 log 後以結束碼 1 離開。

## 4. 核心概念：Job（工作）

### 實作 `IJob` 介面

```csharp
using Quartz;

public class ProcessRunnerJob : IJob
{
    private readonly ILogger<ProcessRunnerJob> _logger;

    // 透過 DI (依賴注入) 取得 Logger
    public ProcessRunnerJob(ILogger<ProcessRunnerJob> logger)
    {
        _logger = logger;
    }

    // 每次排程觸發時，Quartz 會呼叫這個方法
    public async Task Execute(IJobExecutionContext context)
    {
        // context 包含所有執行時期資訊
        var dataMap = context.MergedJobDataMap; // Job + Trigger 的合併資料
        var jobKey = context.JobDetail.Key;      // 工作的唯一識別鍵 (Name + Group)
        
        // 從 JobDataMap 讀取參數
        var fileName = dataMap.GetString("FileName");
        var arguments = dataMap.GetString("Arguments");
        
        // ... 執行業務邏輯
    }
}
```

### `IJobExecutionContext` 常用屬性

| 屬性 | 說明 |
|------|------|
| `context.JobDetail` | 工作的詳細資訊（包含 JobDataMap） |
| `context.Trigger` | 觸發這次執行的 Trigger |
| `context.MergedJobDataMap` | Job + Trigger 的 JobDataMap 合併（Trigger 優先） |
| `context.FireTimeUtc` | 此次觸發的預定時間（UTC） |
| `context.FireInstanceId` | 此次執行的唯一 ID |
| `context.Scheduler` | 排程器本身（可呼叫其他排程操作） |
| `context.CancellationToken` | 中斷信號（被 Interrupt 時會觸發） |

### JobDataMap：傳遞參數給 Job

JobDataMap 是一個鍵值對字典，用來傳遞設定給 Job。本專案 Job 層級使用的參數（全部以字串儲存）：

| 參數鍵 | 說明 | 範例值／預設 |
|--------|------|--------|
| `FileName` | 執行檔路徑 | `python.exe` |
| `Arguments` | 執行參數 | `script.py --arg1` |
| `WorkingDirectory` | 工作目錄 | `C:\Scripts` |
| `MaxRunTimeSeconds` | 最長執行秒數（未設定＝不限） | `300` |
| `ConcurrencyRule` | 並發規則 | `Parallel` / `DoNotStart` / `StopExisting` |
| `IsHidden` | 是否隱藏視窗並擷取輸出 | `True` |
| `IsDisabled` | 是否已停用 | `False` |
| `MisfireActionFireAndProceed` | 錯過盡快執行 | `True`（新建預設） |
| `MisfireGraceMinutes` | 補跑時間窗（分鐘，0＝不限） | `10` |
| `SuccessExitCodes` | 視為成功的結束代碼 | `0`、`0-7`、`0,1,3010` |
| `RetryCount` / `RetryDelaySeconds` | 失敗重試次數／間隔 | `0` / `60` |
| `MaxOutputKB` | 保存輸出上限 | 未設定時用 `ProcessOutput:DefaultMaxCapturedKB`（16） |
| `OutputEncoding` | 隱藏模式輸出編碼 | `OEM` / `UTF8` / `Big5` |
| `OriginalTriggers` | 使用者原始觸發設定（JSON，見 18 章） | — |
| `CreatedAtUtc` / `UpdatedAtUtc` | 建立／修改時間（ISO 8601） | — |
| `Author` | 建立者 | `DOMAIN\user` |

Trigger 層級的 JobDataMap 另有 `RepeatInterval`、`RepeatIntervalUnit`、`WeeklyInterval`、`WeeklyAnchorDate`、`DailyInterval`，以及手動／重試／啟動觸發時的 `TriggerReason`（`Manual`、`Retry`、`Startup`）。

**讀取一律使用 `JobDataMapExtensions`**（`GetStringOrDefault`、`GetIntOrDefault`、`GetBoolOrDefault` 等）。舊版建立的排程沒有新增的鍵，直接 `GetString("OutputEncoding")` 會丟 `KeyNotFoundException`，導致舊排程升級後全部執行失敗（07 B-2）。

```csharp
int grace = dataMap.GetIntOrDefault("MisfireGraceMinutes", 10);
bool hidden = dataMap.GetBoolOrDefault("IsHidden", false);
```

## 5. 核心概念：Trigger（觸發程序）

Trigger 決定「什麼時候」及「多久執行一次」工作。

### Trigger 的唯一識別鍵

```csharp
var triggerKey = new TriggerKey("觸發程序名稱", "群組名稱");
```

### 三種主要 Trigger 類型

| 類型 | 適用情境 |
|------|---------|
| `SimpleTrigger` | 固定間隔重複（每 N 秒/分/小時），或執行一次 |
| `CronTrigger` | 複雜時間規則（每週五下午三點…） |
| `DailyTimeIntervalTrigger` | 每天在指定時間區間內，每隔 N 分鐘觸發 |

### TriggerDto 資料模型

本專案用 `TriggerDto` 來傳遞觸發設定（`Scheduler.Core/Models/TriggerDto.cs`，以下省略部分顯示用欄位）：

```csharp
public class TriggerDto
{
    public string TriggerName { get; set; } = Guid.NewGuid().ToString();
    public string TriggerGroup { get; set; } = "DefaultGroup";
    public string? CronExpression { get; set; }      // 每天／每週／每月模式使用

    public DateTimeOffset? StartAt { get; set; }
    public DateTimeOffset? EndAt { get; set; }        // 到期時間

    public int? RepeatInterval { get; set; }          // 定期循環或「重複工作每隔」
    public string? RepeatIntervalUnit { get; set; }   // "Second" / "Minute" / "Hour" / "Day"（UI 提供分鐘、小時、天）
    public int? RepeatDuration { get; set; }          // 持續時間
    public string? RepeatDurationUnit { get; set; }   // "Minute" / "Hour" / "Day"
    public int? WeeklyInterval { get; set; }          // 每隔 N 週
    public int? DailyInterval { get; set; }           // 每隔 N 天（>1 時使用 CalendarInterval）
    public int? StartupDelaySeconds { get; set; }     // 「API 啟動時」延遲秒數
    public string? UiTabType { get; set; }            // "OneTime" / "Interval" / "OnStartup" …，供 UI 還原畫面

    // 顯示用（由 API 填回）
    public string State { get; set; } = string.Empty;
    public DateTime? NextFireTime { get; set; }
    public DateTime? PreviousFireTime { get; set; }
}
```

## 6. 核心概念：Scheduler（排程器）

Scheduler 是 Quartz 的核心引擎，負責管理所有 Job 和 Trigger。

### 在 Controller 中取得 Scheduler

```csharp
public class JobsController : ControllerBase
{
    private readonly ISchedulerFactory _schedulerFactory;

    // 透過 DI 注入 ISchedulerFactory
    public JobsController(ISchedulerFactory schedulerFactory)
    {
        _schedulerFactory = schedulerFactory;
    }

    public async Task<IActionResult> SomeAction()
    {
        // 每次從工廠取得 Scheduler 實例
        var scheduler = await _schedulerFactory.GetScheduler();
        
        // ... 使用 scheduler 進行操作
    }
}
```

### 常用 Scheduler API

```csharp
// 查詢
var jobKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup());
var jobDetail = await scheduler.GetJobDetail(jobKey);
var triggers = await scheduler.GetTriggersOfJob(jobKey);
bool exists = await scheduler.CheckExists(jobKey);
var state = await scheduler.GetTriggerState(triggerKey);
var executingJobs = await scheduler.GetCurrentlyExecutingJobs();

// 排程操作
await scheduler.ScheduleJob(job, triggers, replace: true);  // 建立/更新
await scheduler.AddJob(job, replace: true);                  // 不含 Trigger 僅儲存
await scheduler.DeleteJob(jobKey);                           // 刪除
await scheduler.TriggerJob(jobKey, dataMap);                 // 手動立即觸發
await scheduler.Interrupt(jobKey);                           // 中斷執行中的 Job
await scheduler.PauseJob(jobKey);                            // 暫停 (停止觸發)
await scheduler.ResumeJob(jobKey);                           // 恢復觸發
```

---

## 7. Cron 表達式完整說明

Quartz.NET 的 Cron 格式為 **7 個欄位**（比 Linux Cron 多一個秒欄位）：

```
秒 分 時 日 月 星期 [年]
```

| 欄位 | 允許值 | 特殊字元 |
|------|--------|---------|
| 秒 | 0-59 | `, - * /` |
| 分 | 0-59 | `, - * /` |
| 時 | 0-23 | `, - * /` |
| 日 | 1-31 | `, - * ? / L W` |
| 月 | 1-12 或 JAN-DEC | `, - * /` |
| 星期 | 1-7 或 SUN-SAT | `, - * ? / L #` |
| 年（可選） | 空 或 1970-2099 | `, - * /` |

### 特殊字元說明

| 字元 | 意義 | 範例 |
|------|------|------|
| `*` | 任意值 | `*` 在分欄 = 每分鐘 |
| `?` | 不指定（日或星期其中一個必須為 `?`） | `0 0 10 * * ?` |
| `/` | 遞增間隔 | `0/5` 在秒欄 = 從0秒起每5秒 |
| `L` | 最後 | `L` 在日欄 = 每月最後一天 |
| `#` | 第幾個星期幾 | `FRI#3` = 每月第三個星期五 |

### 常用範例

```
# 每天早上 10:00 執行
0 0 10 * * ?

# 每週一到五下午 14:30 執行
0 30 14 ? * MON,TUE,WED,THU,FRI

# 每月1日凌晨 00:00 執行
0 0 0 1 * ?

# 每隔 5 分鐘執行一次（整點起算）
0 0/5 * * * ?

# 每週五下午 3:00
0 0 15 ? * FRI

# 每月最後一天
0 0 10 L * ?

# 每月第三個星期五
0 0 10 ? * FRI#3
```

---

## 8. 排程建立與更新：建立 Job + Trigger

### 完整建立流程

`JobsController.SaveJobAsync` 的精簡流程：

```csharp
[HttpPost]
public async Task<IActionResult> CreateOrUpdateJob([FromBody] ScheduleRequest request, [FromQuery] string? mode = null)
{
    // mode=create：排程已存在時回 409，不覆蓋（UI 新建排程一律帶此參數）
    await SaveJobAsync(request, disabledOverride: null, requireNotExists: mode == "create");
    return Ok(new { Message = "排程建立或更新成功" });
}

private async Task SaveJobAsync(ScheduleRequest request, bool? disabledOverride, bool requireNotExists = false, ...)
{
    ValidateScheduleRequest(request);                       // 欄位、觸發器、群組 System 保留字 → 400
    await EnsureTriggerKeysCanBeUsedAsync(scheduler, jobKey, request.Triggers);

    var job = JobBuilder.Create<ProcessRunnerJob>()
        .WithIdentity(jobKey)
        .UsingJobData("FileName", request.FileName)
        // …其餘 JobDataMap 鍵見第 4 章（全部 ToString()）
        .UsingJobData("OriginalTriggers", JsonSerializer.Serialize(request.Triggers))
        .StoreDurably()
        .Build();

    foreach (var t in request.Triggers)
    {
        var trigger = _triggerFactory.BuildForCreate(jobKey, t, request.MisfireActionFireAndProceed,
                                                     misfireGraceMinutes: request.MisfireGraceMinutes ?? 10);
        if (trigger != null) triggersToSchedule.Add(trigger);   // 回傳 null 代表不建立（例如 API 啟動時類型）
    }

    if (disabled)                      await scheduler.AddJob(job, true, true); // 停用：只存 Job，清掉觸發器
    else if (triggersToSchedule.Count == 0) await scheduler.AddJob(job, true, true);
    else                               await scheduler.ScheduleJob(job, triggersToSchedule, replace: true);
}
```

> **`StoreDurably()` 說明**
> 若不加這個，當所有 Trigger 都失效（過期）後，Job 本身也會被 Quartz 自動刪除。
> 使用 `StoreDurably()` 讓 Job 即使沒有 Trigger 也能被保留。

### 更新安全性補充

本專案先完成這些檢查，再碰目標 Job：

1. `ScheduleRequestValidator`／`TriggerValidationHelper`：名稱、群組、執行檔必填；群組 `System` 保留給系統；重複間隔、每週間隔、持續時間必須 ≥ 1；`EndAt` 必須晚於 `StartAt`；Cron 須為有效格式；成功結束代碼、補跑時間窗、重試、保存輸出上限的範圍；不支援的組合（見 9.4）。任何一項不合法都回 400，不會動到既有排程。
2. 同一個 request 內不可放入重複 TriggerKey；不同 Job 不可共用同一組 `TriggerName + TriggerGroup`。
3. 更新成功後，才會移除該 Job 已不再使用的舊 Trigger；其他 Job 的 Trigger 不會被修改。
4. 建立時間 `CreatedAtUtc` 沿用舊值，另寫入 `UpdatedAtUtc`。

### JobKey 與 TriggerKey：唯一識別鍵

```csharp
// Job 使用 Name + Group 做唯一識別
var jobKey = new JobKey("每日備份", "系統維護");

// Trigger 同樣使用 Name + Group
var triggerKey = new TriggerKey("每日備份觸發", "系統維護");
```

---

## 9. Trigger 類型詳解

### 9.1 CronTrigger：Cron 表達式觸發

適用於複雜的時間規則（每天特定時間、每週幾等）。

```csharp
var trigger = TriggerBuilder.Create()
    .WithIdentity(new TriggerKey("t1", "default"))
    .StartAt(startAt)            // 開始時間（可省略，預設立即）
    .EndAt(endAt)                // 結束時間（可省略）
    .WithCronSchedule("0 30 10 * * ?", x =>
    {
        // Misfire 處理（見第 10 章）
        x.WithMisfireHandlingInstructionFireAndProceed();
    })
    .Build();
```

### 9.2 SimpleTrigger：固定間隔重複

適用於「每 N 分鐘重複執行」的需求。

```csharp
var trigger = TriggerBuilder.Create()
    .WithIdentity(new TriggerKey("t2", "default"))
    .StartAt(startAt)
    .WithSimpleSchedule(x =>
    {
        x.WithIntervalInMinutes(5)  // 每 5 分鐘
         .RepeatForever();          // 無限重複（或用 .WithRepeatCount(N) 指定次數）
        
        x.WithMisfireHandlingInstructionFireNow();
    })
    .Build();

// 執行一次 (或定期循環 無縫 24/7 跨日執行)
// UI 上的「定期循環(I)」即是呼叫 .RepeatForever() 而不帶結束時間，達成真正的全天候掛機
var onceOnly = TriggerBuilder.Create()
    .WithSimpleSchedule(x => x.WithRepeatCount(0))
    .Build();
```

### 9.3 DailyTimeIntervalTrigger：每日時間區間觸發

適用於「每天 10:00 到 12:00 之間，每 5 分鐘觸發一次」的需求。

```csharp
var trigger = TriggerBuilder.Create()
    .WithIdentity(new TriggerKey("t3", "default"))
    .WithDailyTimeIntervalSchedule(x =>
    {
        x.WithIntervalInMinutes(5)
         .StartingDailyAt(new TimeOfDay(10, 0, 0))  // 每天 10:00 開始
         .EndingDailyAt(new TimeOfDay(12, 0, 0))    // 到 12:00 結束
         .OnDaysOfTheWeek(DayOfWeek.Monday, DayOfWeek.Friday) // 僅週一、週五
         .WithMisfireHandlingInstructionFireAndProceed();
    })
    .Build();
```

### 9.4 本專案的智慧轉譯邏輯

所有 TriggerDto → Quartz Trigger 的轉換都集中在 `Scheduler.Core/Services/TriggerFactory.cs`。判斷順序：

| 情境 | 條件 | 產生的 Quartz 排程 |
|---|---|---|
| API 啟動時 | `UiTabType = "OnStartup"` | 不建立持久化觸發器（回傳 `null`），由 `StartupTriggerService` 於每次啟動時排入（見 24 章） |
| 每隔 N 天 | `DailyInterval > 1`（或舊資料的 `1/N` Cron）且沒有重複間隔 | `CalendarIntervalSchedule`（`WithIntervalInDays(N)`），跨月不會重新起算 |
| 每天／每週 + 重複間隔 | 有 Cron 且 `RepeatInterval > 0` | `DailyTimeIntervalSchedule`（起始時間、間隔、星期幾、持續時間） |
| 每天／每週／每月 | 只有 Cron | `CronSchedule` |
| 定期循環 | 沒有 Cron，`RepeatInterval > 0` | `SimpleSchedule.RepeatForever()`；單位 `Day` 轉為 `Hours × 24` |
| 僅一次 | 其他 | `SimpleSchedule.WithRepeatCount(0)` |

不支援、會在驗證時直接回 400 的組合：

- 「每月」或「每隔 N 天（N > 1）」搭配「重複工作每隔」——`DailyTimeIntervalSchedule` 只能表達「每天＋星期幾」，會遺失日期與月份條件。
- 重複持續時間跨越午夜（例如 22:00 起持續 4 小時）——`DailyTimeIntervalSchedule` 的每日區間不能跨日。
- 未知的間隔單位字串（以前會被默默當成分鐘）。

**建立／編輯時的起點對齊**：`BuildForCreate` 會把非一次性觸發器的起點移到「現在之後的下一個觸發時間」，所以編輯舊排程並存檔時不會立刻補跑，也不會產生假的錯過紀錄（07 B-3）。一次性觸發器的開始時間若已過、但仍在補跑時間窗內，存檔後會立即執行一次；超過時間窗或未勾選補跑則不建立。

**啟用與重建**：`BuildForResume` 用於「啟用」、`POST /api/admin/rebuild-triggers` 與升級遷移，一律從現在之後的下一個時間點開始，不補跑停用期間的觸發。

## 10. Misfire 機制：錯過觸發時該怎麼辦

**Misfire（錯過觸發）** 發生在：排程器停擺（程式重啟、當機、電腦休眠）或忙不過來，某個觸發點延遲超過 `MisfireThreshold`（本專案 `Quartz:MisfireThresholdSeconds`，預設 60 秒）仍未執行。

### Quartz 提供的處理指令

| 觸發器類型 | 補跑一次 | 不補跑 |
|---|---|---|
| Cron／CalendarInterval／DailyTimeInterval | `WithMisfireHandlingInstructionFireAndProceed()` | `WithMisfireHandlingInstructionDoNothing()` |
| SimpleTrigger 重複型 | `WithMisfireHandlingInstructionNowWithExistingCount()` | `WithMisfireHandlingInstructionNextWithExistingCount()` |
| SimpleTrigger 一次性 | `WithMisfireHandlingInstructionFireNow()` | `WithMisfireHandlingInstructionNextWithRemainingCount()` |

> 常見陷阱：
> - 重複型 SimpleTrigger 用 `IgnoreMisfires()` 時，停機 5 小時、每 1 分鐘的排程恢復後會**連續觸發約 300 次**（舊版的問題，06 R-08）。
> - 一次性 SimpleTrigger 若不設定指令，`SmartPolicy` 等同 `FireNow`，即使使用者選擇「不補跑」也會補跑（06 R-10）。
> - `NextWithRemainingCount` 對重複型觸發器是「不補跑」，不能拿來做「最多補跑一次」。

### 本專案的設計：錯過盡快執行 ＋ 補跑時間窗

使用者在「設定」分頁有兩個設定：「錯過盡快執行」（`MisfireActionFireAndProceed`，新建預設勾選）與「補跑時間窗」（`MisfireGraceMinutes`，預設 10 分鐘，0＝不限）。

1. `TriggerFactory` 依勾選與否套用上表的指令。
2. `MisfireRecorderListener`（全域 TriggerListener）在 Quartz 偵測到錯過時：
   - 把原排定時間記到 `MisfireOriginalTimeStore`（記憶體）；
   - 把「偵測到錯過排程」事件放入**背景佇列**，由背景工作寫入 EventId **330**。
3. `ProcessRunnerJob` 開頭：只有這次執行**是錯過後的補跑**（`MisfireOriginalTimeStore` 有紀錄）才檢查時間窗；`現在 − 原排定時間 > 時間窗` 時寫入 **331**（超過補跑時間窗，未執行）並返回。準時觸發、手動執行、重試、重複型 SimpleTrigger 都不檢查。

```csharp
// MisfireRecorderListener：絕對不能在這裡同步寫資料庫
public override Task TriggerMisfired(ITrigger trigger, CancellationToken ct = default)
{
    _originalTimeStore?.Record(trigger.Key, trigger.GetNextFireTimeUtc()!.Value);
    _channel.Writer.TryWrite(new MisfireQueueEntry(...));   // 背景工作寫入 330
    return Task.CompletedTask;
}
```

> **為什麼一定要背景寫入？**
> Quartz 在處理 misfire 時持有資料庫寫入交易，`TriggerMisfired` 是在這個交易裡被呼叫的。若在這裡另開連線寫 SQLite，會等鎖等到逾時（30 秒）——每個錯過的觸發器都讓整個排程器停擺 30 秒，並連鎖造成更多錯過（07 B-1）。
> **為什麼不用 `GetFireTimeAfter` 判斷時間窗？**
> 一次性 SimpleTrigger 在執行當下 `TimesTriggered` 已經是 1，`GetFireTimeAfter` 會回傳 null，結果每一次都被誤判為超過時間窗（07 B-8）。

## 11. 並發規則（Concurrency Rule）

**並發問題**：若上一個工作還在跑，下一個觸發時間點又到了，會發生什麼事？

本專案以 `Scheduler.Core/Services/JobConcurrencyGate.cs`（DI singleton）處理，`ProcessRunnerJob` 在寫入 107／110 之後進入閘門：

```csharp
var enter = await _concurrencyGate.EnterAsync(jobKey, fireInstanceId, correlationId, concurrencyRule,
                                              id => context.Scheduler.Interrupt(id));
if (!enter.Allowed)
{
    // DoNotStart：寫入 322，訊息附上正在執行中實例的 CorrelationId
    return;
}
try { /* 啟動外部程序 */ }
finally { _concurrencyGate.Exit(jobKey, fireInstanceId); }   // 一定要離開閘門
```

閘門對每個 JobKey 用一把鎖保護「檢查＋登記」這一小段：

- `DoNotStart`：已有實例在執行 → 拒絕本次。
- `StopExisting`：登記自己後，對舊實例逐一 `Interrupt`，並**等待舊實例真的結束（最多 15 秒）**才啟動新程序；逾時仍會啟動，並在紀錄中註明「等待舊實例結束逾時 15 秒」。
- `Parallel`：直接登記。

> 舊版用 `GetCurrentlyExecutingJobs()` 先查再決定，兩個觸發同時進來時會互相看到對方——`DoNotStart` 兩個都放棄、`StopExisting` 互相中斷（06 R-11）。

### 三種規則比較

| 規則 | 值 | 行為 | 適用情境 |
|------|-----|------|---------|
| 平行多開 | `Parallel` | 新舊實例同時執行，互不干擾 | 工作彼此獨立，執行時間短 |
| 不要啟動 | `DoNotStart` | 若有實例在跑就跳過本次（記 322） | 工作不可重複執行（如資料同步）|
| 停止現有 | `StopExisting` | 中斷舊實例、等它結束後啟動新的 | 需要保持「最新版本」執行 |

> Quartz 本身提供 `[DisallowConcurrentExecution]`，但它是「排隊等待」而不是「略過」或「停止舊的」，所以本專案自行實作。

## 12. 手動觸發與中斷

### 手動立即觸發

```csharp
[HttpPost("{group}/{name}/trigger")]
public async Task<IActionResult> TriggerJob(string group, string name)
{
    var scheduler = await _schedulerFactory.GetScheduler();
    var jobKey = new JobKey(name, group);
    
    if (!await scheduler.CheckExists(jobKey)) return NotFound();
    
    // 手動觸發：傳入額外的 JobDataMap，讓 Job 知道這是手動觸發
    await scheduler.TriggerJob(jobKey, new JobDataMap
    {
        { "TriggerReason", "Manual" }
    });
    
    return Ok(new { Message = "已觸發。" });
}
```

在 `ProcessRunnerJob` 中辨別手動觸發：

```csharp
// MergedJobDataMap 會將 TriggerJob 傳入的 DataMap 合併進來
bool isManual = context.MergedJobDataMap.ContainsKey("TriggerReason") 
    && context.MergedJobDataMap.GetString("TriggerReason") == "Manual";

// 可據此記錄不同的 EventId 來區分觸發來源
int triggerEventId = isManual ? 110 : 107;
```

`TriggerReason` 另有 `Retry`（失敗重試）與 `Startup`（API 啟動時）。手動、重試與啟動觸發都不套用補跑時間窗；每週間隔規則只看觸發器本身的設定，手動觸發器沒有 `WeeklyInterval`，所以不會被擋。停用中的排程呼叫手動執行會回 409。

### 中斷執行中的 Job

```csharp
[HttpPost("{group}/{name}/interrupt")]
public async Task<IActionResult> InterruptJob(string group, string name)
{
    var scheduler = await _schedulerFactory.GetScheduler();
    var jobKey = new JobKey(name, group);
    
    // 先標記中斷來源，讓紀錄能寫出「使用者手動結束」
    _concurrencyGate.MarkManualInterrupt(jobKey);
    // Interrupt 會設定 context.CancellationToken 的取消信號
    bool interrupted = await scheduler.Interrupt(jobKey);
    
    return Ok(new { Message = interrupted ? "已傳送結束訊號。" : "工作可能並未執行。" });
}
```

在 `ProcessRunnerJob` 中處理中斷信號：

```csharp
// 將 Quartz 的 CancellationToken 與自訂的超時 Token 連結
using var cts = new CancellationTokenSource();
using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
    context.CancellationToken, cts.Token);

try
{
    await process.WaitForExitAsync(linkedCts.Token);
}
catch (OperationCanceledException)
{
    // 中斷信號觸發：結束整個程序樹，並最多等待 5 秒確認退出
    var terminationError = await TerminateProcessTreeAsync(process);
    finalEventIdOverride = SchedulerEventIds.ActionStopped;   // 328
}
```

---

## 13. 暫停與恢復工作

### 暫停 Job（停止所有觸發）

```csharp
[HttpPost("{group}/{name}/pause")]
public async Task<IActionResult> PauseJob(string group, string name)
{
    var scheduler = await _schedulerFactory.GetScheduler();
    var jobKey = new JobKey(name, group);

    // 在 JobDataMap 記錄「已停用」狀態（便於 UI 讀取）
    var detail = await scheduler.GetJobDetail(jobKey);
    if (detail != null)
    {
        detail.JobDataMap.Put("IsDisabled", "True");
        await scheduler.AddJob(detail, true, true); // 更新 JobDetail
    }

    // 暫停 Job 的所有 Trigger
    await scheduler.PauseJob(jobKey);
    // 另外移除尚未執行的重試觸發器（SystemRetry）與啟動觸發器（SystemStartup），
    // 因為 PauseJob 不會暫停之後才加入的觸發器
    return Ok(new { Message = "排程已暫停" });
}
```

### 恢復 Job

啟用時**不是**直接 `ResumeJob`，而是從 `OriginalTriggers` 以 `TriggerFactory.BuildForResume` 重建觸發器，起點一律是現在之後的下一個時間點，不會補跑停用期間錯過的輪次：

```csharp
[HttpPost("{group}/{name}/resume")]
public async Task<IActionResult> ResumeJob(string group, string name)
{
    detail.JobDataMap.Put("IsDisabled", "False");
    await scheduler.AddJob(detail, true, true);
    await RebuildTriggersForResumeAsync(scheduler, jobKey, detail);   // 依 OriginalTriggers 重建
    return Ok(new { Message = "排程已恢復" });
}
```

### Trigger 狀態說明

| TriggerState | 本專案顯示文字 | 說明 |
|------|------|------|
| `Normal` | 準備就緒 | 正常等待觸發 |
| `Paused` | 已停用 | 被暫停，不會觸發 |
| `Blocked` | 執行中 | Job 正在執行 |
| `Complete` | 完成 | Trigger 已完成所有觸發 |
| `Error` | 發生錯誤 | 發生錯誤 |
| `None` | 準備就緒 | 不存在或正常 |

---

## 14. 與外部程序整合：ProcessRunnerJob 實作

本專案的 Job 核心功能是執行外部程序（.exe、.py、.bat 等）。

### 兩種執行模式

#### 隱藏模式（`IsHidden = true`）

```csharp
var processStartInfo = new ProcessStartInfo
{
    FileName = fileName,
    Arguments = arguments,
    WorkingDirectory = workingDirectory,
    UseShellExecute = false,
    CreateNoWindow = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
    StandardOutputEncoding = ResolveOutputEncoding(outputEncoding), // OEM（預設）/ UTF8 / Big5
    StandardErrorEncoding  = ResolveOutputEncoding(outputEncoding)
};

// 輸出只保留最後 N KB（MaxOutputKB，預設 16），避免大量輸出撐爆記憶體與資料庫
var stdOutBuffer = new TailOutputBuffer(maxOutputKb);
process.OutputDataReceived += (sender, e) =>
{
    if (!string.IsNullOrEmpty(e.Data))
    {
        stdOutBuffer.AppendLine(e.Data);
        _logger.LogDebug("[{JobKey}] STDOUT: {Data}", jobKey, e.Data);   // 逐行只記 Debug
    }
};
process.Start();
process.BeginOutputReadLine();
process.BeginErrorReadLine();
```

超過上限時，保存的內容開頭會加上 `[...已截斷，僅保留最後 N KB...]`。輸出本文存入 `JobExecutionOutputs` 分表（見 17 章）。

#### 可見模式（`IsHidden = false`）

```csharp
var processStartInfo = new ProcessStartInfo
{
    FileName = fileName,
    Arguments = arguments,
    WorkingDirectory = workingDirectory,
    UseShellExecute = true,    // 使用 Shell 開啟（可彈出終端視窗）
    CreateNoWindow = false     // 顯示視窗
    // 不能 Redirect 輸出（UseShellExecute = true 不支援）
};
```

### 工作目錄與路徑解析

```csharp
// 若 FileName 只是檔名（不含路徑分隔符），
// 且設定了 WorkingDirectory，則自動組合絕對路徑
if (!string.IsNullOrWhiteSpace(workingDirectory)
    && !fileName.Contains('\\')
    && !fileName.Contains('/'))
{
    string combinedPath = Path.Combine(workingDirectory, fileName);
    if (File.Exists(combinedPath))
    {
        fileName = combinedPath; // 改為絕對路徑
    }
}
```

### 成功與失敗的判斷

程序正常結束後，以 `ExitCodeMatcher.IsSuccess(exitCode, SuccessExitCodes)` 判斷（預設只有 `0` 算成功；可設 `0-7`、`0,1,3010` 等，例如 robocopy 的 0～7 都代表成功）：

- 符合 → **201**（成功）
- 不符合 → **203**，訊息「執行程序結束，傳回結束代碼：X（不在允許的成功代碼 … 內）」
- 無法啟動（例如找不到執行檔）→ **203**，訊息含實際的 `FileName` 與 `WorkingDirectory`

### 失敗自動重試

`RetryCount > 0` 且本次結果為 203 時，**不在 Job 內等待**（會佔住 worker 執行緒），而是排入一個一次性觸發器：

```csharp
var retryTrigger = TriggerBuilder.Create()
    .WithIdentity($"Retry_{jobKey.Group}_{jobKey.Name}_{Guid.NewGuid():N}", "SystemRetry")
    .ForJob(jobKey)
    .StartAt(now.AddSeconds(retryDelaySeconds))
    .UsingJobData("TriggerReason", "Retry")
    .UsingJobData("RetryAttempt", nextAttempt.ToString())
    .UsingJobData("OriginalCorrelationId", correlationId)   // 歷程可串起同一次執行的所有重試
    .WithSimpleSchedule(x => x.WithRepeatCount(0).WithMisfireHandlingInstructionFireNow())
    .Build();
```

逾時中斷（328）、手動結束、並發略過（322）不會重試；重試執行前若排程已停用，寫入 **332** 並取消。

## 15. 超時機制：MaxRunTimeSeconds

當程序執行時間過長時，可設定自動強制中止（UI 可選秒、分鐘、小時、天）。

```csharp
int? maxRunTimeSeconds = dataMap.GetNullableInt("MaxRunTimeSeconds");

// 兩個 CancellationToken 的聯合：
// 1. context.CancellationToken：外部 Interrupt 信號（手動結束或 StopExisting）
// 2. cts.Token：超時自動取消信號
using var cts = new CancellationTokenSource();
using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, cts.Token);
if (maxRunTimeSeconds is > 0) cts.CancelAfter(TimeSpan.FromSeconds(maxRunTimeSeconds.Value));

try
{
    await process.WaitForExitAsync(linkedCts.Token);
}
catch (OperationCanceledException)
{
    errorMessage = cts.IsCancellationRequested
        ? $"執行時間超過上限 {maxRunTimeSeconds} 秒！觸發強制中斷。"
        : $"已被強制中斷：中斷來源={來源}";      // 來源由 JobConcurrencyGate 記錄
    // process.Kill(entireProcessTree: true)，最多等 5 秒確認退出
    var terminationError = await TerminateProcessTreeAsync(process);
}
```

## 16. 執行紀錄（Job Log）與 EventId 設計

本專案使用 **EventId 事件識別碼** 來精確描述執行過程中的每個階段。

### EventId 對照表

| EventId | 常數 | 說明 |
|---------|------|------|
| `107` | `SchedulerTriggered` | 排程觸發（自動、重試、API 啟動時） |
| `110` | `UserTriggered` | 手動觸發 |
| `129` | `ProcessCreated` | 已建立工作處理程序 |
| `100` | `WorkStarted` | 工作已開始（程序實際啟動；「上次執行時間」以此為準） |
| `200` | `ActionStarted` | 動作已啟動 |
| `201` | `ActionCompleted` | ✅ 成功完成（結束代碼符合成功清單） |
| `203` | `ActionFailed` | ❌ 執行失敗（結束代碼不符、無法啟動、重試用盡） |
| `322` | `SkippedByConcurrency` | ⚠️ 因並發規則略過 |
| `323` | `SkippedByWeeklyInterval` | ⚠️ 因每隔 N 週規則略過（非執行週） |
| `328` | `ActionStopped` | ⚠️ 被強制中斷（逾時、手動結束、StopExisting） |
| `330` | `ScheduleMissed` | ⚠️ 偵測到錯過排程（含原排定時間與處置方式） |
| `331` | `SkippedByMisfireGrace` | ⚠️ 錯過排程超過補跑時間窗，未執行 |
| `332` | `SkippedByDisabled` | ⚠️ 排程已停用，取消重試 |

管理稽核事件（`AuditLogs`）：`106` 建立、`140` 更新、`141` 刪除、`142` 停用、`143` 啟用、`144` 重建觸發器。

### SQLite 寫入紀錄

所有執行事件都經由 `JobExecutionLogService.SaveAsync`，**在同一個交易中**完成三件事：

1. `INSERT INTO JobExecutionLogs`（事件本身；`StdOut`／`StdErr` 欄位寫 NULL）。
2. 有輸出時 `INSERT INTO JobExecutionOutputs (LogId, FireTimeUtc, StdOut, StdErr)`。
3. 更新摘要表 `JobRunSummary`：事件 100 更新 `LastRunTimeUtc`；結果事件（201、203、322、323、328、330、331）更新 `LastResult*`，而且**只有事件時間不早於目前結果時間才覆蓋**（避免晚寫入的 330 蓋掉較新的 201，07 m-4）。

寫入失敗時不丟例外，改把完整事件內容寫進檔案 log，確保仍可追查。

### 查詢執行結果與效能優化

- **主畫面**（每 2.5 秒刷新）只讀 `JobRunSummary`，每個排程一列，查詢時間不會隨紀錄量增加。舊版每次都對整張 `JobExecutionLogs` 做 `ROW_NUMBER()`，資料量大時越來越慢（06 N-13）；壓力測試 430 萬筆事件下主畫面查詢約 0.04 秒。
- **歷程清單** `GET /api/jobs/{group}/{name}/logs`：預設最近 7 天、最多 2000 筆，可用 `from`、`to`、`limit`（上限 5000）、`offset`、`eventId` 查詢；清單**不回傳輸出本文**，只回傳 `HasOutput`。
- **輸出本文** `GET /api/jobs/{group}/{name}/logs/{id}/output`：使用者點選某一筆時才載入。

## 17. 持久化儲存：使用 SQLite

Quartz 的 `UsePersistentStore` 設定會自動將排程資料（Job、Trigger）存入資料庫，重新啟動後自動恢復。

### 固定資料庫路徑

目前專案以 `SchedulerDatabase` 服務集中管理 SQLite 連線字串：

```csharp
var schedulerDatabase = new SchedulerDatabase(builder.Environment.ContentRootPath);
builder.Services.AddSingleton<ISchedulerDatabase>(schedulerDatabase);

var dbPath = schedulerDatabase.DbPath;
var connString = schedulerDatabase.ConnectionString;
```

Quartz 持久化、Job 日誌、稽核日誌與清理排程都應走這個服務，避免 `Directory.GetCurrentDirectory()` 因啟動方式不同而寫到不同 `quartz.db`。

一般業務連線使用 `Cache=Private`（已移除 Shared Cache；官方不建議 Shared Cache 與 WAL 混用）、pooling 與 `Default Timeout=30`（資料庫忙碌時自動重試 30 秒）。清理與備份另用 `CreateMaintenanceConnection()`，停用 pooling 並使用較短的逾時。`synchronous` 維持 SQLite 預設值，未調整。

### 資料庫初始化

```csharp
// tables_sqlite.sql 是 Quartz 官方提供的 SQLite 建表腳本
// 包含 QRTZ_JOB_DETAILS, QRTZ_TRIGGERS 等多個資料表
var script = File.ReadAllText("tables_sqlite.sql");
using var command = connection.CreateCommand();
command.CommandText = script;
command.ExecuteNonQuery();
```

### 自訂 Log 資料表（額外建立）

| 資料表 | 建立位置 | 用途 |
|---|---|---|
| `JobExecutionLogs` | `Program.cs` | 每次執行的各階段事件（見附錄） |
| `AuditLogs` | `Program.cs` | 管理稽核（建立、修改、刪除、停用、啟用、重建） |
| `JobRunSummary` | `SchedulerSchemaAndBackfill.EnsureTables` | 每個排程最後一次執行時間與結果（主畫面用） |
| `JobExecutionOutputs` | `SchedulerSchemaAndBackfill.EnsureTables` | 輸出本文分表（`LogId` 對應 `JobExecutionLogs.Id`） |
| `SchemaMigrations` | `SchedulerSchemaAndBackfill.EnsureTables` | 一次性遷移的套用紀錄 |

首次以新版啟動時，若 `JobRunSummary` 是空的，會從既有 `JobExecutionLogs` 回填一次。

### 安全的欄位新增（相容舊資料）

```csharp
// 若新版本新增了欄位，舊資料庫可能沒有
// 用 try/catch 安全地 ALTER TABLE
try
{
    using var alterCmd = connection.CreateCommand();
    alterCmd.CommandText = "ALTER TABLE JobExecutionLogs ADD COLUMN CorrelationId TEXT;";
    alterCmd.ExecuteNonQuery();
}
catch { /* 欄位已存在，安全忽略 */ }
```

### 線上清理與 VACUUM

`LogCleanupJob` 每天 03:00 分批刪除過期的 `JobExecutionLogs`、`JobExecutionOutputs`（`JobExecutionLogRetentionDays`，預設 30 天）與 `AuditLogs`（`AuditLogRetentionDays`，預設 365 天），結束時在檔案 log 記錄資料庫大小、WAL 大小、各表筆數與可回收空間。完整 `VACUUM` 預設關閉：WAL 只能改善一般讀寫併發，不能消除 VACUUM 重寫整個資料庫時的寫入鎖。刪除後的空間會被 SQLite 重複使用，資料庫大小會穩定在「保留期間的資料量」左右。

需要實體縮小資料庫時，優先停 API 後離線整理。若在明確維護時段設定 `SystemCleanup:VacuumEnabled=true`，程式會先檢查 free pages 與 WAL checkpoint，再以逾時保護執行。

`DatabaseBackupJob` 每天 03:30 以 `VACUUM INTO` 產生一致的快照到 `DatabaseBackup:Directory`（預設 `backups`），保留最新 `KeepCount` 份（預設 7）；這是讀取交易，WAL 模式下不會阻擋其他寫入。

`ScheduleExecutionFileLog:Enabled` 只控制檔案日誌；`AuditLogService` 與 `JobExecutionLogService` 直接寫 SQLite，不受此開關影響。檔案日誌另有單檔上限 `MaxFileSizeMB`（100）與資料夾總量上限 `MaxTotalSizeMB`（2048），並以背景佇列寫入，logger 永遠不會把例外丟回呼叫端。

## 18. OriginalTriggers：解決讀回 Trigger 設定的難題

### 問題背景

Quartz 在持久化 Trigger 時，會轉換成自己的格式（Cron 或 DailyTimeInterval）。  
讀回時，複合的設定參數（如 `RepeatInterval`、`WeeklyInterval`）難以完整還原。

### 解決方案：序列化 TriggerDto 到 JobDataMap

```csharp
// 建立 Job 時，將完整的 Trigger 設定序列化存入 JobDataMap
var job = JobBuilder.Create<ProcessRunnerJob>()
    .UsingJobData("OriginalTriggers", 
        JsonSerializer.Serialize(request.Triggers)) // 保存完整設定
    .Build();
```

```csharp
// 讀取時，從 JobDataMap 還原
List<TriggerDto> originalTriggers = new();
if (detail.JobDataMap.ContainsKey("OriginalTriggers"))
{
    originalTriggers = JsonSerializer.Deserialize<List<TriggerDto>>(
        detail.JobDataMap.GetString("OriginalTriggers")!);
}

// 將原始設定與即時狀態（NextFireTime、State）合併
// （「API 啟動時」類型沒有對應的持久化觸發器，下次執行時間顯示為空白）
foreach (var origT in originalTriggers)
{
    var liveT = triggers.FirstOrDefault(
        x => x.Key.Name == origT.TriggerName && x.Key.Group == origT.TriggerGroup);
    
    if (liveT != null)
    {
        var state = await scheduler.GetTriggerState(liveT.Key);
        origT.State = state switch { TriggerState.Normal => "準備就緒", ... };
        origT.NextFireTime = liveT.GetNextFireTimeUtc()?.LocalDateTime;
    }
    
    jobInfo.Triggers.Add(origT);
}
```

---

## 19. 觸發時機模擬工具（Simulator）

### 現在請使用：預覽 API

`POST /api/triggers/preview` 直接使用正式的 `TriggerFactory` 建立觸發器，再以 `TriggerUtils.ComputeFireTimes` 推算未來時間，並套用每隔 N 週的過濾，結果與實際排程一致。UI 的觸發程序視窗「預覽未來 10 次」按鈕就是呼叫這個 API。

```http
POST /api/triggers/preview
Content-Type: application/json

{
  "trigger": { "cronExpression": "0 0 9 ? * MON", "weeklyInterval": 2, "startAt": "2027-01-04T09:00:00+08:00" },
  "misfireActionFireAndProceed": true,
  "count": 10
}
```

回應的 `nextFireTimesLocal` 即為未來 10 次本地時間；「API 啟動時」類型回傳空清單；設定不合法時回 400（與存檔驗證相同）。

```csharp
// 核心：Quartz 內建工具
var fireTimes = TriggerUtils.ComputeFireTimes((IOperableTrigger)trigger, null, computeLimit);
```

### 舊版 Console 工具

`Scheduler.Simulator` 仍保留在方案中，但它複製的是舊版的轉換邏輯（不支援「天」單位、每隔 N 週、補跑時間窗等），結果可能與正式引擎不同，僅供參考 Quartz `ComputeFireTimes` 的用法與並發情境推演。

## 20. WeeklyInterval：每隔 N 週執行

這是本專案的**自訂擴充**功能，Quartz 原生不支援「每隔 N 週執行」：排程本身是「每週」的 Cron，由 Job 在執行時判斷這一週是否為執行週。

### 基準週（WeeklyAnchorDate）

建立觸發器時，`TriggerFactory` 以使用者原始的 `StartAt` 計算該週的週日，存成 Trigger JobDataMap 的 `WeeklyAnchorDate`（`yyyy-MM-dd`）。這個值在任何起點調整之前就決定，所以「編輯存檔」「停用再啟用」「重建觸發器」都不會讓單雙週翻轉（舊版以 `Trigger.StartTimeUtc` 為基準，存檔時起點被移動就會翻轉，06 R-09）。

### 判斷邏輯

```csharp
// ProcessRunnerJob.Execute()：在寫入 107 之前判斷
if (context.Trigger.JobDataMap.GetIntOrDefault("WeeklyInterval", 1) is var wInt && wInt > 1)
{
    var anchorSunday = WeeklyIntervalHelper.ResolveAnchorSunday(context.Trigger.JobDataMap, context.Trigger.StartTimeUtc);
    var scheduledFireTime = context.ScheduledFireTimeUtc ?? context.FireTimeUtc;   // 用「排定時間」而非現在

    if (!WeeklyIntervalHelper.IsActiveWeek(anchorSunday, wInt, scheduledFireTime))
    {
        // 寫入 323（含間隔、基準週、排定時間），不寫 107，不算作上次執行
        return;
    }
}
```

- 使用排定時間判斷：週六 23:59 的觸發即使延遲到週日才執行，仍算原本那一週。
- 主畫面「下次執行時間」由 `JobQueryService` 以同一個 `IsActiveWeek` 跳過非執行週，顯示真正會執行的時間。
- 舊資料沒有 `WeeklyAnchorDate` 時退回以 `StartTimeUtc` 計算。

## 21. TriggerDescriptionHelper：人性化排程描述

`TriggerDescriptionHelper` 將 `TriggerDto` 轉換為人類可讀的中文描述，用於 UI 顯示。

### `GetDescription` 輸出範例

| 設定 | 輸出描述（範例） |
|-------------|---------|
| `0 30 10 * * ?` | `於每天 上午 10:30:00` |
| `0 0 9 ? * MON,FRI` ＋ 每 5 分鐘重複 | `從 2026/3/25 開始，每個星期的 星期一、星期五 的 上午 09:00:00 - 觸發之後，每 5 分鐘便重複一次。` |
| 定期循環，每 2 天 | `…觸發之後，每 2 天便重複一次。`（單位 `Day` 顯示為「天」） |
| API 啟動時，延遲 30 秒 | `API 啟動時（延遲 30 秒）` |
| 僅一次 | `於 2026/3/25 上午 10:00:00 執行一次` |

### `GetTriggerType` 輸出

| 條件 | 輸出 |
|------|------|
| `UiTabType = "OnStartup"` | `API 啟動時` |
| 無 CronExpression，`UiTabType = "Interval"` 或有重複間隔 | `定期循環` |
| 無 CronExpression，其他 | `僅一次` |
| 每天（含每隔 N 天） | `每天` |
| DOW 欄位有指定星期（非 `#`、`L`） | `每週` |
| 指定日期或第 N 個星期幾 | `每月` |
| 其他 | `自訂排程` |

## 22. 常見錯誤與除錯技巧

### ❌ Trigger 沒有觸發

**可能原因：**
- 開始時間已過且未勾選「錯過盡快執行」（一次性排程不會建立）
- `EndAt` 已過期
- 排程已停用
- 雙週排程的非執行週（歷程會有 323）
- 錯過排程且超過補跑時間窗（歷程會有 330 與 331）

**排查方式：**
```csharp
var state = await scheduler.GetTriggerState(triggerKey);
// TriggerState.Paused：已停用；TriggerState.Complete：時間窗口已結束

var nextFire = trigger.GetNextFireTimeUtc();
// 若為 null，代表不會再觸發
```

也可以直接在 UI 開啟該排程的「歷程記錄」，每一筆略過或失敗都有原因說明；或用預覽 API 確認觸發時間。

### ❌ `UseShellExecute` 衝突錯誤

**錯誤訊息**：`RedirectStandardOutput cannot be used when UseShellExecute is true.`

**解決**：`RedirectStandardOutput/Error` 必須在 `UseShellExecute = false` 時才能使用。

```csharp
// 正確：隱藏模式
processStartInfo.UseShellExecute = false;
processStartInfo.RedirectStandardOutput = true; // ✅

// 錯誤：顯示模式時不能 Redirect
processStartInfo.UseShellExecute = true;
processStartInfo.RedirectStandardOutput = true; // ❌ 會互相衝突
```

### ❌ JobDataMap 讀取失敗

由於 `UseProperties = true`，所有值都以字串儲存；而且舊版建立的排程可能**沒有**新版才加入的鍵。請一律使用 `JobDataMapExtensions`：

```csharp
// ❌ 錯誤：鍵不存在時丟 KeyNotFoundException；GetBoolean 也可能轉型失敗
bool isHidden = dataMap.GetBoolean("IsHidden");
string encoding = dataMap.GetString("OutputEncoding");

// ✅ 正確：缺少鍵時回傳預設值
bool isHidden = dataMap.GetBoolOrDefault("IsHidden", false);
string? encoding = dataMap.GetStringOrDefault("OutputEncoding", "OEM");
```

### ❌ DailyTimeIntervalTrigger 跨日設定

`DailyTimeIntervalTrigger` 的每日區間不能跨越午夜。舊版會把結束時間截斷成 23:59:59，導致 00:00 之後的執行默默消失；現在改為存檔時直接回 400「每日重複的持續時間不可跨越午夜」。需要跨夜執行時，請拆成兩個觸發程序，或改用「定期循環」。

### 🔧 使用 Simulator 除錯觸發邏輯

修改排程設定前，先在觸發程序視窗按「預覽未來 10 次」，或呼叫 `POST /api/triggers/preview`，確認觸發落點符合預期再存檔（第 19 章）。

## 23. 2026 穩定性強化：排程隔離、資料庫路徑與關閉流程

### 23.1 Quartz Thread Pool 與長任務

API 目前會在 Quartz 註冊時設定：

```csharp
var maxConcurrency = builder.Configuration.GetValue<int?>(
    "Quartz:ThreadPool:MaxConcurrency") ?? 50;

q.UseDefaultThreadPool(threadPool =>
{
    threadPool.MaxConcurrency = maxConcurrency;
});
```

`MaxConcurrency` 表示同時間可執行的 Job 執行個體上限。  
它不是可建立的 Job 數量上限，也不保證主機資源一定足夠支撐所有外部程序。

| 情境 | 影響 |
|------|------|
| 單一長任務搭配 `DoNotStart` | 長跑實例佔 1 個執行名額，後續同 Job 觸發會快速略過 |
| 多個長任務同時執行 | 可能排隊等待 Quartz worker |
| 外部程序吃滿 CPU、記憶體、磁碟或共用 DB | API/UI 也可能間接受影響 |

### 23.2 UI 未連線不等於 Quartz 已停止

UI 透過 `SchedulerApiService` 呼叫 API。  
本機預設使用 `http://127.0.0.1:5196/`，`HttpClient` 設 15 秒 timeout，畫面輪詢也避免重疊請求。

值班排查順序：

1. API 通知區程序是否仍在。
2. `Kestrel` Port 與 UI `BaseUrl` 是否一致。
3. `GET /api/jobs` 是否回應。
4. 主機資源是否被外部排程程序耗盡。
5. `quartz.db` 是否為目前 API `ContentRoot` 下的那一份。

### 23.3 通知區結束 API

通知區選單的「結束 API」會先查 `GetCurrentlyExecutingJobs()`：

* 沒有執行中 Job：直接呼叫 `StopApplication()`。
* 有執行中 Job：先列出目前執行中的排程並要求確認。
* 目前仍保留 `WaitForJobsToComplete = true`，確認後 API 會等現有 Job 結束才退出。
* 若已用 `scripts/register-startup-task.ps1` 註冊開機常駐工作，該工作每 5 分鐘會檢查一次，API 結束後會被重新啟動。

### 23.4 已驗證的隔離情境

整合測試至少覆蓋：

1. 新增第二個 Job 不會改動既有 Job。
2. 停用單一 Job 不會暫停其他 Job。
3. 啟用單一 Job 不會恢復其他已停用 Job。
4. 不同 Job 之間 TriggerKey 衝突會被拒絕。
5. 更新設定失敗時原 Job 仍保留且可繼續排程。

### 23.5 長時間運作

- `Scheduler.Api.csproj` 設定 `<ServerGarbageCollection>false</ServerGarbageCollection>`。ASP.NET Core 預設的 Server GC 在多核心電腦上每顆核心一個 heap，Gen0 預算可達 2 GB，高頻執行外部程序時 `Process`／`WaitHandle` 等可終結物件遲遲不被回收，造成記憶體與 handle 線性成長（07 B-9）。改用 Workstation GC 後，50 個每 10 秒的排程連跑 12 分鐘，記憶體穩定在約 115 MB。
- 以 `Program.cs` 的 `ContentRootPath = AppContext.BaseDirectory` 固定程式目錄：由 Windows 工作排程器啟動時工作目錄是 `C:\Windows\System32`，若不固定會在那裡建立新的空資料庫。

## 24. 2026-12 改版新增機制：重試、補跑時間窗、啟動觸發、備份與 Windows 匯入

本章彙整 05～08 改版加入、且與 Quartz 使用方式有關的機制。使用者操作請見 `docs/01_前端使用者操作手冊.md`，完整變更清單見 `docs/09_版本更新說明.md`。

| 機制 | 主要類別 | 與 Quartz 的關係 |
|---|---|---|
| 錯過排程紀錄、補跑時間窗 | `MisfireRecorderListener`、`MisfireOriginalTimeStore` | TriggerListener；見第 10 章 |
| 失敗自動重試 | `ProcessRunnerJob.ScheduleRetryTriggerAsync` | 群組 `SystemRetry` 的一次性觸發器；見第 14 章 |
| 並發規則 | `JobConcurrencyGate` | 取代 `GetCurrentlyExecutingJobs()` 判斷；見第 11 章 |
| API 啟動時觸發 | `StartupTriggerService` | 啟動前清除群組 `SystemStartup` 殘留觸發器，`ApplicationStarted` 後依 `OriginalTriggers` 排入一次性觸發器（`TriggerReason=Startup`）；存檔不會觸發 |
| 舊觸發器升級遷移 | `StartupLegacyTriggerMigrationService` | Quartz 啟動前把舊版 `IgnoreMisfires` 等觸發器以 `BuildForResume` 重建，記錄於 `SchemaMigrations`，只執行一次 |
| 觸發器重建 | `AdminController.RebuildTriggers` | `POST /api/admin/rebuild-triggers?dryRun=true` 先比對，`dryRun=false` 才重建 |
| 系統內部排程 | `SystemJobs`、`LogCleanupJob`、`DatabaseBackupJob` | 群組 `System` 為保留字，使用者不可建立；主畫面與重建都排除 |
| 單一執行個體 | `SingleInstanceGuard` | 具名 Mutex，避免兩個 API 對同一資料庫同時排程 |
| Windows 工作排程器匯入 | `WindowsTaskXmlConverter`、`WindowsTasksController` | 把工作 XML 轉成 `ScheduleRequest`／`TriggerDto`（與 UI 編輯器相同格式），寫入沿用 `POST /api/jobs/import`；讀取本機工作只透過 COM 唯讀 |

### Windows 工作排程器觸發程序的對應

| Windows | 本專案 TriggerDto |
|---|---|
| `TimeTrigger` | 僅一次 |
| `CalendarTrigger/ScheduleByDay`（`DaysInterval` = 1 / N） | 每天 Cron / `DailyInterval = N` |
| `ScheduleByWeek` | 每週 Cron＋`WeeklyInterval` |
| `ScheduleByMonth`（含 `Last`） | 每月指定日期（`Last` 與其他日期並存時拆成兩個觸發程序） |
| `ScheduleByMonthDayOfWeek` | 每月第 N 個星期幾（多個週次拆成多個觸發程序） |
| `Repetition` 每 N 分鐘、持續 1 天或無限期（每天） | 定期循環 |
| `BootTrigger` / `LogonTrigger` | API 啟動時（`Delay` → `StartupDelaySeconds`） |
| `IdleTrigger`、`EventTrigger`、`SessionStateChangeTrigger` 等 | 捨棄並列在轉換說明 |

---

## 附錄：JobExecutionLogs 資料庫結構

| 欄位 | 類型 | 說明 |
|------|------|------|
| `Id` | INTEGER PK | 自動遞增識別碼 |
| `JobName` | TEXT | 工作名稱 |
| `JobGroup` | TEXT | 工作群組 |
| `FireTimeUtc` | DATETIME | 觸發時間（UTC） |
| `RunTimeMs` | INTEGER | 執行耗時（毫秒） |
| `IsSuccess` | INTEGER | 是否成功（0/1） |
| `ExitCode` | INTEGER | 程序結束代碼（可為 NULL） |
| `StdOut` | TEXT | 舊版資料保留；新紀錄寫 NULL，輸出改存 `JobExecutionOutputs` |
| `StdErr` | TEXT | 同上 |
| `ErrorMessage` | TEXT | 錯誤訊息（可為 NULL） |
| `CorrelationId` | TEXT | 同一次執行的唯一關聯 ID |
| `EventId` | INTEGER | 事件識別碼（見第 16 章） |

---

`JobExecutionOutputs`：`LogId`（PK，對應 `JobExecutionLogs.Id`）、`FireTimeUtc`、`StdOut`、`StdErr`。
`JobRunSummary`：`JobGroup`＋`JobName`（PK）、`LastRunTimeUtc`、`LastResultEventId`、`LastResultTimeUtc`、`LastIsSuccess`、`LastExitCode`、`LastErrorMessage`。

---

*文件產生時間：2026-03-25；2026-12-12 依 05～08 改版後的程式碼更新 | 基於 Quartz_Task_Scheduler_v2 專案實作*
