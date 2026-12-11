# Quartz Task Scheduler v2 — API 與 UI 功能盤點、穩定性健檢與優化建議表

文件版本：2026-12-08  
適用專案：`Quartz_Task_Scheduler_v2`  
盤點目的：全面盤點現有 API 與 WPF UI 功能、評估長期穩定運作與防漏跑風險，並提出完全取代「Windows 工作排程器」的調整與擴充藍圖。

---

## 1. 專案總覽與驗證基線

### 1.1 系統架構概覽

| 專案 | 目標框架 | 角色與主要技術 | 關鍵檔案 |
|---|---|---|---|
| `Scheduler.Api` | `.NET 8.0` (`net8.0-windows`) | ASP.NET Core Web API + WinForms 系統通知區宿主 (`TrayApplicationService`) + Swagger | `Program.cs`、`Controllers/JobsController.cs`、`Controllers/HealthController.cs` |
| `Scheduler.Core` | `.NET 8.0` | 共用模型、Quartz.NET `3.16.1` Trigger 工廠、外部程序執行器、日誌/清理工作、SQLite 資料庫封裝 | `Services/TriggerFactory.cs`、`Jobs/ProcessRunnerJob.cs`、`Jobs/LogCleanupJob.cs` |
| `Scheduler.Ui` | `.NET 8.0` (`net8.0-windows`) | WPF 桌面管理介面（`WPF-UI 4.2.0` + `CommunityToolkit.Mvvm 8.4.1`） | `MainWindow.xaml`、`AddJobWindow.xaml`、`EditTriggerWindow.xaml` |
| `Scheduler.Simulator` | `.NET 10.0` | 獨立 CLI 沙盤模擬工具，呼叫 Quartz `TriggerUtils.ComputeFireTimes` 推演未來觸發點 | `Scheduler.Simulator/Program.cs` |
| `Scheduler.Tests` | `.NET 8.0` (`net8.0-windows`) | xUnit 整合與單元測試（`WebApplicationFactory`、`TriggerFactory`、資料庫與清理測試） | `JobsApiIntegrationTests.cs`、`TriggerFactoryTests.cs` |

### 1.2 本次實測基線

- 執行指令：`dotnet test QuartzTaskScheduler.slnx -v minimal`
- 測試結果：**25 通過、0 失敗、0 略過**（涵蓋 `Scheduler.Tests` 單元與整合測試）。
- 建置安全性警告：`NU1903` — `SQLitePCLRaw.lib.e_sqlite3` `2.1.11` 具有已知高嚴重性弱點（[GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q)）。

### 1.3 盤點狀態圖例

- ✅ **正常運作**：功能完整、與前後端契約一致、無明顯錯誤。
- ⚠️ **運作但有缺陷/風險**：基本可用，但在特定輸入、長期執行、高併發或異常情境下會出現偏差或資源風險。
- ❌ **邏輯錯誤/未接通**：存在明確 Bug、資料失真、功能未接線，或具嚴重阻斷穩定性的結構問題。

---

## 2. 後端 API 與背景引擎功能盤點表

### 2.1 REST API 端點完整盤點（共 13 個端點）

> [!WARNING]
> **安全性總註記**：下列 13 個端點目前**全部未設定任何認證（Authentication）或授權（Authorization）機制**（`Program.cs` 雖呼叫 `app.UseAuthorization()` 但無任何策略或驗證 Middleware），且 `Scheduler.Api/appsettings.json` 預設將 Kestrel 綁定於 `http://0.0.0.0:5196`。若部署於可連通內網的機器，任何可連線者皆可透過 `POST /api/jobs` 建立任意執行檔排程（相當於遠端程式碼執行 RCE 風險）。

| 分類 | HTTP Method & 路由 | Controller 方法 | 對應服務 / 實作 | 功能說明 | 狀態 | 備註與現存問題 |
|---|---|---|---|---|---|---|
| 健康檢查 | `GET /api/health` | `HealthController.Get` | 直接回傳 `ApiHealthInfo` | 回傳 `Status`、`ServerTimeUtc`、`ProcessId`、`RequestId`（停用快取） | ✅ | 不查詢 DB 與 Quartz Scheduler，確保 UI 心跳探測極速回應，不會因排程忙線誤判斷線 |
| 排程查詢 | `GET /api/jobs` | `JobsController.GetAllJobs` | `JobQueryService.GetAllJobsAsync` + `JobLogQueryService.GetRunSummaryAsync` | 列出所有排程設定、合併即時 Trigger 狀態、最後執行時間與結果 | ⚠️ | 自動隱藏 `System_LogCleanup`；`LastRunTimes` 取 `EventId IN (107, 110)`，連帶把「被週規則/並發略過」的觸發也算成上次執行時間 |
| 排程維護 | `POST /api/jobs` | `JobsController.CreateOrUpdateJob` | `SaveJobAsync` + `TriggerFactory.BuildForCreate` + `AuditLogService` | 新增或更新排程、驗證欄位與 TriggerKey 跨 Job 衝突、更新時保留 `IsDisabled` 狀態 | ⚠️ | 若更新前已有 `OriginalTriggers`，底層 `TriggerFactory` 存在「定期循環單位為天」、「Cron + 重複間隔遺失日期/月份」、「未設 Misfire 一次排程預設 FireNow」等缺陷 |
| 排程控制 | `POST /api/jobs/{group}/{name}/trigger` | `JobsController.TriggerJob` | `IScheduler.TriggerJob` | 立即手動觸發一次排程，寫入 `TriggerReason=Manual` | ⚠️ | 已正確防呆：停用中排程會回傳 `409 Conflict`；但 `ProcessRunnerJob` 未區分手動執行，仍會被 `WeeklyInterval` 非執行週規則攔截 |
| 排程控制 | `POST /api/jobs/{group}/{name}/interrupt` | `JobsController.InterruptJob` | `IScheduler.Interrupt` | 中斷正在執行的工作，觸發 `ProcessRunnerJob` 終止整個程序樹 | ✅ | 透過 `CancellationToken` + `process.Kill(entireProcessTree: true)` 連同子程序一併清理 |
| 排程控制 | `POST /api/jobs/{group}/{name}/pause` | `JobsController.PauseJob` | `IScheduler.PauseJob` + `IsDisabled=True` | 雙層停用排程，並寫入稽核紀錄 (`EventId=142`) | ✅ | 即使更新設定也能維持停用狀態不誤啟 |
| 排程控制 | `POST /api/jobs/{group}/{name}/resume` | `JobsController.ResumeJob` | `RebuildTriggersForResumeAsync` + `TriggerFactory.BuildForResume` | 重新啟用排程並寫入稽核紀錄 (`EventId=143`) | ⚠️ | 會從 `OriginalTriggers` 依未來時間重建 Trigger 以避免補跑；但會覆寫 Trigger 的 `StartTimeUtc`，進而影響 `WeeklyInterval` 基準週計算 |
| 排程維護 | `DELETE /api/jobs/{group}/{name}` | `JobsController.DeleteJob` | `IScheduler.DeleteJob` + `AuditLogService` | 徹底刪除排程與其觸發器，並寫入稽核紀錄 (`EventId=141`) | ✅ | 歷史執行日誌保留於 `JobExecutionLogs` 直到過期清理 |
| 日誌查詢 | `GET /api/jobs/{group}/{name}/logs` | `JobsController.GetJobLogs` | `JobLogQueryService.GetJobLogsAsync` | 查詢指定排程近 7 天內的執行歷程明細 | ⚠️ | 硬性限制 `FireTimeUtc >= -7 days` 且 `LIMIT 2000`，缺乏分頁與自訂日期區間查詢；資料雖保留 30 天但超過 7 天從 API 查不到 |
| 稽核查詢 | `GET /api/jobs/auditlogs` | `JobsController.GetAuditLogs` | `AuditLogQueryService.GetAuditLogsAsync` | 查詢系統管理與異動稽核紀錄 | ⚠️ | 硬性限制最新 1000 筆，無關鍵字/操作類型/日期篩選與分頁 |
| 匯出匯入 | `GET /api/jobs/export` | `JobsController.ExportAllJobs` | `JobQueryService.GetAllJobsAsync` | 匯出全部排程為 `JobExportPackage` (JSON v1)，含停用狀態 | ✅ | 乾淨完整，適合備份或跨環境遷移 |
| 匯出匯入 | `GET /api/jobs/{group}/{name}/export` | `JobsController.ExportJob` | `JobQueryService.GetAllJobsAsync` | 匯出單一排程為 `JobExportPackage` | ✅ | 找不到時回傳 `404 Not Found` |
| 匯出匯入 | `POST /api/jobs/import` | `JobsController.ImportJobs` | `SaveJobAsync` | 批次匯入 JSON 套件並回傳成功/失敗數量與錯誤清單 | ⚠️ | 同名同群組會無條件覆蓋既有排程，缺乏「略過既有 / 僅新增 / 乾跑預覽 (Dry-Run)」策略選項 |

### 2.2 後端排程引擎、執行器與維運元件盤點（共 9 項）

| 元件名稱 | 程式碼位置 | 核心職責與實作機制 | 狀態 | 現存問題與長期穩定性風險 |
|---|---|---|---|---|
| Quartz 持久化儲存 | `Scheduler.Api/Program.cs`、`Scheduler.Core/Services/SchedulerDatabase.cs`、`tables_sqlite.sql` | `UsePersistentStore` + `UseMicrosoftSQLite` + `UseNewtonsoftJsonSerializer` + `UseProperties = true`；啟動時啟用 `WAL` 模式與建立索引 | ⚠️ | 1. `SchedulerDatabase.cs` L23 使用 `SqliteCacheMode.Shared` 搭配 WAL，官方不建議共用快取與 WAL 混用，併發寫入易觸發 `SQLITE_LOCKED`。<br>2. 未設定 `synchronous=NORMAL` 與連線級 `busy_timeout`。<br>3. 未顯式設定 Quartz `MisfireThreshold`。 |
| 觸發器工廠 | `Scheduler.Core/Services/TriggerFactory.cs` | 將 `TriggerDto` 轉換為 Quartz `ISimpleTrigger` / `ICronTrigger` / `IDailyTimeIntervalTrigger`，控制建立與恢復時機 | ❌ | 1. **定期循環單位為 `Day` 時失效**：L121-123 只判斷 `"Second"`/`"Hour"`，其餘全走 `WithIntervalInMinutes(repVal)`。<br>2. **組合排程條件遺失**：L188-220 只要 `repVal > 0` 且 Cron ≥ 6 欄，就改用 `DailyTimeIntervalSchedule`，徹底丟棄 `dom`（每隔 X 天/每月幾號）與 `mon`（指定月份）。<br>3. **簡單排程 Misfire 策略過寬**：L125 用 `IgnoreMisfires()`，停機後恢復會補跑所有錯過輪次。<br>4. **一次排程未設 Misfire 預設補跑**：L142 僅在勾選時設 `FireNow()`，未勾選時套用 Quartz 預設 `SmartPolicy`（單次排程仍等於 `FireNow`）。 |
| 外部程式執行器 | `Scheduler.Core/Jobs/ProcessRunnerJob.cs` | 啟動外部 `exe`/`bat`/`cmd`/`py`、控制視窗隱藏與否、執行超時終止程序樹、記錄各階段 EventId | ⚠️ | 1. **OOM 風險**：L89-90 `stdOutBuilder`/`stdErrBuilder` 無容量上限，高輸出腳本會撐爆記憶體與 SQLite。<br>2. **並發規則 Race Condition**：L64-83 先查再決定略過/中斷，雙執行緒同時啟動會同時通過檢查；`StopExisting` 呼叫 `Interrupt` 後未等待舊進程退出即啟動新進程。<br>3. **結束碼判別失真**：L207-208 只要程序正常退出，即使 `ExitCode != 0` 仍記 `IsSuccess = true` 與 `ActionCompleted(201)`。<br>4. **週規則誤擋手動執行**：L43-60 未排除 `isManual`。<br>5. **寫入次數過多**：單次成功寫 5 筆 DB INSERT，且每行 `StdOut`/`StdErr` 都同步寫進 `ILogger`。 |
| 執行日誌寫入服務 | `Scheduler.Core/Services/JobExecutionLogService.cs` | 將 `JobExecutionLogs` 寫入 `quartz.db`，異常時只記錄錯誤不拋出 | ✅ | 邏輯簡單穩健；若未來高頻排程增多，可改為短暫緩衝批次寫入。 |
| 管理稽核寫入服務 | `Scheduler.Core/Services/AuditLogService.cs` | 將異動事件 (`106`/`140`/`141`/`142`/`143`) 寫入 `AuditLogs` | ⚠️ | L32 `AccountName` 固定抓取 API 伺服器端的 `Environment.UserDomainName + "\\" + Environment.UserName`，遠端跨機操作時無法記錄實際呼叫端使用者或來源 IP。 |
| 一般檔案日誌 | `Scheduler.Api/Services/ScheduleExecutionFileLoggerProvider.cs` | 記錄 `Scheduler.*` 命名空間 log 至 `logs/schedules/schedule-execution-yyyyMMdd.log`，依天數自動清理 | ⚠️ | L51-84 在全域 `lock (_sync)` 內執行同步 `File.AppendAllText`，遇大量 `STDOUT` 或磁碟 I/O 尖峰時會阻塞所有 Quartz Worker 執行緒。 |
| 系統每日清理任務 | `Scheduler.Core/Jobs/LogCleanupJob.cs` | 每日 `03:00` 執行（`[DisallowConcurrentExecution]`、Misfire `DoNothing`），批次刪除過期紀錄與可選 WAL checkpoint / VACUUM | ✅ | 設計極為謹慎（5000 筆分批、`BatchDelay`、分階段 Timeout、預設停用線上 `VACUUM` 避免鎖死 Scheduler）。唯一注意是無清理失敗告警通知。 |
| 通知區宿主與主控台 | `Scheduler.Api/Services/TrayApplicationService.cs`、`TrayConsoleOutput.cs` | 啟動獨立 STA 執行緒常駐系統匣，提供顯示/隱藏主控台、檢查執行中工作後安全退出 API | ❌ | 1. **非 Windows Service**：必須有人登入桌面才會執行，系統重開機未登入、使用者登出或 API Crash 時不會自動拉起。<br>2. **主控台凍結風險**：`ShowConsoleWindow` 呼叫 `AllocConsole()` 時未停用 Windows Console QuickEdit 模式；一旦使用者滑鼠點擊黑框選取文字，`TrayConsoleOutput.WriteLine`（有 `lock (Sync)`）會卡死整個背景排程系統。 |
| 沙盤模擬器與測試 | `Scheduler.Simulator/Program.cs`、`Scheduler.Tests/` | CLI 模擬推演未來觸發時間軸；25 個 xUnit 自動化測試 | ⚠️ | 1. `Scheduler.Simulator` 並非引用 `TriggerFactory`，而是複製貼上一份舊邏輯（不支援 `Second`/`Day` 單位、`WeeklyInterval` 及新 Misfire 邏輯），已與正式引擎分叉。<br>2. `Scheduler.Simulator.csproj` 目標框架為 `.NET 10.0`，其餘專案皆為 `.NET 8.0`。 |

---

## 3. 前端 WPF UI 功能盤點表

### 3.1 主視窗（`MainWindow.xaml` / `MainViewModel.cs` / `JobItemViewModel.cs`）

| UI 區塊 / 功能 | 程式碼位置 | 實作細節 | 狀態 | 備註與現存問題 |
|---|---|---|---|---|
| 連線監控與狀態燈號 | `MainViewModel.cs` L54-L251、`ConnectionStateTracker.cs`、`ConnectionDiagnosticsLog.cs` | 每 2.5 秒以 `GET /api/health`（3 秒逾時）進行探測；連續 3 次失敗才切為「未連線」（第 1-2 次顯示「連線不穩定」），成功後再以 10 秒逾時拉取 `GET /api/jobs`；並以背景 `Channel` 寫入 30 天本地 JSONL 診斷日誌 | ✅ | 有效消除瞬斷與高負載誤判；但若已連線後 `/api/jobs` 連續逾時失敗，UI 仍維持綠燈「已連線」而只寫本地 log，畫面無提示資料未更新 |
| 工具列：新增 / 重新整理 | `MainWindow.xaml` L94-L95、`MainViewModel.cs` L70-L74, L274-L282 | 開啟 `AddJobWindow` 建立排程；手動觸發列表與健康狀態刷新 | ✅ | 正常運作 |
| 工具列：匯入 / 匯出全部 / 匯出選取 | `MainWindow.xaml` L96-L98、`MainViewModel.cs` L348-L454 | 透過 `SaveFileDialog`/`OpenFileDialog` 讀寫 JSON 匯出檔，匯入前彈出覆蓋確認並顯示成功/失敗明細 | ✅ | 正常運作 |
| 工具列：執行 / 結束 / 停用 / 啟用 / 刪除 / 內容 | `MainWindow.xaml` L99-L106、`MainViewModel.cs` L284-L346 | 依選取列狀態動態啟用命令；「結束」「刪除」有確認視窗 | ⚠️ | `RunJobAsync` 有 `try-catch` 提示錯誤，但 `EndJobAsync`、`DisableJobAsync`、`EnableJobAsync`、`DeleteJobAsync` 皆缺少 `try-catch`，API 回錯時可能引發未處理例外 |
| 工具列：檢視管理記錄 | `MainWindow.xaml` L105、`MainViewModel.cs` L464-L469 | 開啟 `SystemLogViewerWindow` 檢視全系統稽核事件 | ✅ | 正常運作（但缺篩選工具與「檢視執行紀錄」快速按鈕） |
| 清單右鍵選單與雙擊 | `MainWindow.xaml` L127-L144、`MainWindow.xaml.cs` L23-L29 | 依 `IsActiveState` / `IsDisabledState` 動態顯示 7 個右鍵項目；雙擊列開啟「內容」 | ✅ | 正常運作 |
| 排程總覽 DataGrid（9 欄） | `MainWindow.xaml` L160-L170、`JobItemViewModel.cs` L68-L133 | 顯示名稱、狀態、觸發程序、下次/上次執行時間、上次結果、作者、建立日期、描述 | ❌ | 1. **「建立日期」是假資料**：`JobItemViewModel.cs` L69 寫死 `DateTimeOffset.Now`，每次新增畫面列都會變當前時間。<br>2. **多觸發器下次時間不準**：L116-L117 只取 `Triggers[0].NextFireTime`，若第一個觸發器已過期或時間較晚，主畫面會顯示錯誤的下次時間。<br>3. **缺少「群組 (JobGroup)」欄位**，不同群組同名任務在列表上無法直接區分。 |
| XAML 資源樣式定義 | `MainWindow.xaml` L18-L21 | 定義未使用的 `ConnectedDotStyle` | ❌ | L20 `<Setter Property="Setter.Value" Value="10"/>` 為無效語法寫錯（應為 `Height`），所幸目前未被任何元件引用 |

### 3.2 新增 / 編輯排程視窗（`AddJobWindow.xaml` / `AddJobViewModel.cs`）

| 分頁 / 功能 | 程式碼位置 | 實作細節 | 狀態 | 備註與現存問題 |
|---|---|---|---|---|
| 視窗生命週期與連線資源 | `AddJobViewModel.cs` L122 | 建構函式直接 `new SchedulerApiService()` 建立獨立 `HttpClient` | ⚠️ | 視窗關閉時未 `Dispose()`，`HttpClient` 與底層連線資源持續洩漏；新建模式事前檢查同名同群組時，若網路異常會被 `catch {}` 靜默吞掉 |
| 分頁 1「一般」 | `AddJobWindow.xaml` L19-L34 | 名稱（必填）、群組（預設「預設群組」）、描述（多行）、隱藏目標程式視窗 (`IsHidden`) | ✅ | 編輯模式下名稱與群組正確鎖定不可改，確保 JobKey 一致性 |
| 分頁 2「觸發程序」 | `AddJobWindow.xaml` L37-L67 | 多觸發器清單（型別、人類可讀描述）、雙擊編輯、新增/編輯/刪除 | ✅ | 正常運作；但對齊 Windows 體驗可再補充「單一觸發器啟用/停用」 |
| 分頁 3「動作」 | `AddJobWindow.xaml` L70-L83 | 執行檔路徑 (`FileName`)、引數 (`Arguments`)、開始於 (`WorkingDirectory`) | ⚠️ | 缺少檔案/資料夾「瀏覽...」對話框，也沒有確認目標路徑是否存在於本機的提示 |
| 分頁 4「設定」 | `AddJobWindow.xaml` L86-L105、`AddJobViewModel.cs` L133-L140 | 錯過盡快執行 (`MisfireActionFireAndProceed`)、最大執行時間限制（分/時/天）、並發規則（3 選 1） | ⚠️ | 若後端存有非整分鐘秒數（例如測試設定 `1` 秒），編輯重開 L139 `Math.Max(1, secs / 60)` 會無條件變成 `1 分鐘`，導致存檔被放大成 60 秒 |
| 分頁 5「歷程記錄」 | `AddJobWindow.xaml` L108-L174、`AddJobViewModel.cs` L181-L190 | 載入該 Job 近 7 天執行事件列表，下方顯示事件中文解釋與原生 `ErrorMessage` | ⚠️ | 1. 無法檢視隱藏模式收集的 `StdOut` / `StdErr` 輸出內容。<br>2. `LoadLogsAsync` 為 `async void` 且無重新整理按鈕、無篩選器、無複製錯誤按鈕。 |

### 3.3 觸發程序設定視窗（`EditTriggerWindow.xaml` / `EditTriggerViewModel.cs` / `TimePickerControl.xaml.cs`）

| 功能 / 模式 | 程式碼位置 | 實作細節 | 狀態 | 備註與現存問題 |
|---|---|---|---|---|
| 開始日期與時間選擇器 | `EditTriggerWindow.xaml` L63-L67、`TimePickerControl.xaml.cs` L89-L102 | `DatePicker` + 自訂 12 小時制（上午/下午 時:分:秒）時間控制項，支援上下按鈕與方向鍵微調 | ⚠️ | `TimePickerControl` 只有在 `LostFocus` 或點擊上下/上午下午時才更新綁定的 `Time` 字串；使用者直接輸入數字後若立刻點「儲存設定」（未移開焦點），有可能存到修改前的舊時間 |
| 到期時間 (`EndAt`) 設定 | `EditTriggerViewModel.cs` L33-L54, L424-L428 | ViewModel 與 `TriggerDto` 皆已實作 `HasEndDate` / `EndAtDate` / `EndAtTimeString` | ❌ | `EditTriggerWindow.xaml` 完全沒有畫出到期日期與時間的控制項，導致使用者無法透過 UI 設定排程自動失效日期 |
| 模式 1：僅一次 (`OneTime`) | `EditTriggerViewModel.cs` L77-L79, L355 | 不產生 Cron，交由 SimpleSchedule 執行一次 | ⚠️ | 未勾選 Misfire 補跑時，若存檔當下已過開始時間會直接被後端忽略不建 Trigger；未來觸發若因主機休眠錯過，受限 `TriggerFactory` L141 仍會被強制補跑 |
| 模式 2：定期循環 (`Interval`) | `EditTriggerViewModel.cs` L81-L92, L432-L449 | 支援「分鐘 / 小時 / 天」三種間隔，禁用下方進階重複區塊 | ❌ | 選擇「天 (Day)」時前端會送出 `RepeatIntervalUnit = "Day"`，但後端 `TriggerFactory` 不認得 `"Day"` 會當成 `"Minute"` 狂跑；`TriggerDescriptionHelper` L117 與 `EditTriggerViewModel` L218 也會錯當成分鐘顯示 |
| 模式 3：每天 (`Daily`) | `EditTriggerViewModel.cs` L100-L101, L363-L367 | 間隔 1 天產生 `* * ?`，大於 1 天產生 `1/N * ?` | ❌ | 1. Cron `1/N` 語意是「每月 1 號起每隔 N 天」，月底到下月 1 號間隔會被重置（例如每 3 天會在 28 號、31 號後隔天 1 號連跑）。<br>2. 只要開啟進階「重複工作每隔 N 分鐘」，`TriggerFactory` 會丢掉 `1/N`，退化成每天都跑。 |
| 模式 4：每週 (`Weekly`) | `EditTriggerViewModel.cs` L102-L111, L368-L380 | 間隔 `WeeklyInterval` 週 + 星期日～星期六複選 | ⚠️ | 1. 若一個星期都沒勾選，按儲存無錯誤提示，會靜默產生空 Cron 退化成「僅一次」。<br>2. `WeeklyInterval > 1` 在系統層是靠執行當下跳過實現，導致 UI 顯示的「下次執行時間」可能是會被跳過的無效時間。 |
| 模式 5：每月 (`Monthly`) | `EditTriggerViewModel.cs` L113-L133, L381-L412 | 支援「指定月份下拉複選 + 絕對天數（1～31、最後）或相對第 1～4/最後一個星期幾」 | ❌ | 1. 若同時勾選具體日期與「最後 (`L`)」，會產生如 `1,L` 的非法 Quartz Cron 導致儲存失敗。<br>2. 若同時開啟進階「重複工作每隔 N 分鐘」，`TriggerFactory` 會丟棄月份與日期條件，變成每天重複執行！ |
| 進階設定（重複間隔與持續時間） | `EditTriggerWindow.xaml` L193-L215 | 重複間隔（分鐘/小時）+ 持續時間（分鐘/小時/天） | ⚠️ | 僅搭配「每天（間隔 1 天）」或「每週（間隔 1 週）」時正確；搭配「每天 >1 天」或「每月」會發生條件遺失；對「僅一次」超過 24 小時的 `RepeatDuration` 會設定 `EndAt`，若兩者共用邏輯須注意邊界 |

### 3.4 日誌與稽核檢視視窗（`LogViewerWindow.xaml` & `SystemLogViewerWindow.xaml`）

| 視窗名稱 | 程式碼位置 | 實作細節 | 狀態 | 備註與現存問題 |
|---|---|---|---|---|
| 單一排程執行紀錄視窗 | `LogViewerWindow.xaml`、`LogViewerWindow.xaml.cs` | 獨立顯示選定 Job 的執行事件列表與詳細錯誤訊息 | ❌ | **孤兒視窗**：`MainViewModel.ViewLogsCommand` 雖已實作，但 `MainWindow.xaml` 的工具列與右鍵選單皆未綁定此命令，使用者無法開啟此視窗；且內部同樣沒有釋放 `SchedulerApiService`、也無法看到 `StdOut`/`StdErr` |
| 系統管理與稽核紀錄視窗 | `SystemLogViewerWindow.xaml`、`SystemLogViewerWindow.xaml.cs` | 顯示 `AuditLogs` 事件類型、時間、EventId、分類、影響目標、操作人員與詳細說明 | ⚠️ | 正常可用，但未釋放 `SchedulerApiService`，且缺乏篩選、搜尋與匯出 CSV 功能 |

---

## 4. 穩定性與正確性深度健檢（哪裡需要調整？）

以下依影響程度分為 **P0（立即修復）**、**P1（中期強化）**、**P2（體驗修正）** 三級，作為後續改造的施工依據。

### 4.1 P0 — 立即修復（攸關服務存活、不漏跑、資料正確與重大資安）

| 編號 | 問題項目 | 影響檔案與位置 | 問題描述與風險 | 建議調整方案 |
|---|---|---|---|---|
| **P0-1** | 改以 Windows Service 作為正式執行宿主 | `Scheduler.Api/Program.cs`、`TrayApplicationService.cs` | 目前 API 是靠 WinForms Tray 程式執行，若主機重開機未登入帳號、使用者登出或 API 意外崩潰，排程將完全停止執行且無人知曉 | 引入 `Microsoft.Extensions.Hosting.WindowsServices` 並支援 `--service` 或 `WindowsServiceHelpers.IsWindowsService()`，使正式環境能註冊為 Windows Service（設自動啟動 + 失敗後 1 分鐘自動重啟），並保留互動模式供本地開發與除錯 |
| **P0-2** | 根除主控台 QuickEdit 凍結與全域鎖死風險 | `TrayApplicationService.cs` L297-L325、`TrayConsoleOutput.cs` L34-L50 | 開啟主控台時未關閉 Windows Console QuickEdit，只要維運人員不小心在黑框內點擊滑鼠選取文字，Windows 會暫停標準輸出阻塞 `Console.WriteLine`，進而卡住 `TrayConsoleOutput` 的 `Sync` 鎖，導致所有寫 log 的排程執行緒全部凍結 | 1. 透過 Win32 `SetConsoleMode` 強制停用 `ENABLE_QUICK_EDIT_MODE`。<br>2. 或改為無阻塞環形緩衝區／寫檔日誌檢視，避免任何 Console UI 操作影響背景排程引擎 |
| **P0-3** | 修復「定期循環（天）」被誤當「分鐘」狂跑的 Bug | `TriggerFactory.cs` L121-L123, L199-L201、`EditTriggerViewModel.cs` L218, L441、`TriggerDescriptionHelper.cs` L117 | UI 選「定期循環 → 每隔 N 天」送出 `RepeatIntervalUnit = "Day"`，但 `TriggerFactory` 只判斷 `Second`/`Hour`，其餘 fallback 成 `WithIntervalInMinutes(N)`，導致「每 1 天執行一次」變成「每 1 分鐘狂跑一次」 | `TriggerFactory` 補上 `"Day"` 處理（轉 `WithIntervalInHours(repVal * 24)` 或 `CalendarIntervalSchedule`）；同步補齊 `EditTriggerViewModel` 與 `TriggerDescriptionHelper` 對 `"Day"` 的讀取與翻譯 |
| **P0-4** | 修復「每天每隔 N 天 / 每月」搭配「重複間隔」時條件遺失 | `TriggerFactory.cs` L188-L220、`EditTriggerWindow.xaml` | 只要有填 `RepeatInterval > 0`，`TriggerFactory` 就強制改用 `DailyTimeIntervalSchedule`，造成「每天每隔 3 天」或「每月 15 日 / 僅 1,4,7 月」的所有日期/月份條件全部被無視，變成每天都執行 | 1. 若 UI 保持通用「進階重複」，對於 `DailyInterval > 1` 或 `Monthly` 應於執行時檢查今日是否符合原始 Cron/日曆條件，或實作複合觸發器（主觸發器觸發後產生當日有限次重複子觸發器）。<br>2. 短期內若尚未改寫複合邏輯，應在 UI 明確鎖定不支援的組合並給提示，避免使用者誤設 |
| **P0-5** | 修正 SQLite 連線模式與併發設定 | `Scheduler.Core/Services/SchedulerDatabase.cs` L19-L28、`Program.cs` L63-L66 | `SqliteCacheMode.Shared` 在 Microsoft.Data.Sqlite 中與 WAL 模式混用容易發生表級 `SQLITE_LOCKED` 衝突，且未設 `PRAGMA synchronous=NORMAL` 與連線層級 `busy_timeout` | 移除 `Cache = SqliteCacheMode.Shared`（改用預設 `Private` + 連線池），於每條連線建立或啟動初始化時確保設定 `PRAGMA busy_timeout=30000;` 與 `PRAGMA synchronous=NORMAL;` |
| **P0-6** | 補齊 API 存取安全防護（防內網 RCE） | `Scheduler.Api/Program.cs`、`appsettings.json` | 預設監聽 `0.0.0.0:5196` 且毫無驗證，任何同網段設備皆可呼叫 `POST /api/jobs` 執行系統命令 | 1. 預設監聽改為 `http://127.0.0.1:5196`（僅本機管理）。<br>2. 若需遠端管理，強制加上 API Key Header 驗證（UI 由 `appsettings.json` 帶入）或 Windows Negotiate 驗證，並建議走 HTTPS / 內網反向代理 |
| **P0-7** | 限制 StdOut/StdErr 容量與改進檔案 Log 鎖定 | `ProcessRunnerJob.cs` L89-L90, L289-L318、`ScheduleExecutionFileLoggerProvider.cs` L51-L84 | 長時間執行且印出大量文字的程序會撐爆 `StringBuilder` 記憶體與 SQLite 欄位；且 `SaveLog` 又將全文透過 `ILogger` 同步寫檔，在 `lock (_sync)` 下造成執行緒阻塞 | 1. `StdOut`/`StdErr` 進 DB 前限制最大長度（例如保留最後 64 KB 並標記截斷），完整輸出改寫入獨立執行輸出檔。<br>2. `ScheduleExecutionFileLoggerProvider` 改用 `System.Threading.Channels.Channel<string>` 非同步背景批次寫檔（比照 `ConnectionDiagnosticsLog` 模式） |
| **P0-8** | 修正定期循環 Misfire 爆衝風險 | `TriggerFactory.cs` L125 | `SimpleSchedule` 在勾選補跑時使用 `IgnoreMisfires()`，若 API 停機數小時或主機休眠後恢復，會將停機期間錯過的所有執行一次補齊，引發程序風暴 | 改用 `WithMisfireHandlingInstructionNextWithRemainingCount()` 搭配「僅補跑最近一次」的客製邏輯或 `LimitSimpleMisfireCatchUp` 概念，確保停機恢復最多補跑一次 |

### 4.2 P1 — 中期強化（長期維運精確性、並發安全與資源健全）

| 編號 | 問題項目 | 影響檔案與位置 | 問題描述與風險 | 建議調整方案 |
|---|---|---|---|---|
| **P1-1** | 「每天每隔 N 天」改用真正的跨月間隔排程 | `EditTriggerViewModel.cs` L366、`TriggerFactory.cs` | Cron `1/N` 每月 1 號都會重新起算，跨月時間隔會壞掉 | 當 `DailyInterval > 1` 時改用 Quartz `WithCalendarIntervalSchedule(x => x.WithIntervalInDays(n))`（或記錄基準日），真正做到跨月每隔 N 天 |
| **P1-2** | 修正 `WeeklyInterval > 1` 四重邊界問題 | `ProcessRunnerJob.cs` L43-L60、`JobsController.cs` L385、`JobLogQueryService.cs` L98 | 1. 手動執行 (`isManual`) 也會被週規則攔截。<br>2. 跳過的記錄仍算在 `LastRunTimes`。<br>3. `Resume` 重建 Trigger 時改寫 `StartTimeUtc` 會偏移基準週。<br>4. UI 顯示的「下次執行時間」未扣掉非執行週。 | 手動執行跳過 `WeeklyInterval` 檢查；將最初設定基準週存入 JobDataMap 避免 `Resume` 偏移；查詢端計算「下次真正執行週」；`LastRunTimes` 應排除被跳過之執行或清楚區分 |
| **P1-3** | 明確指定「僅一次」排程的 Misfire 指令 | `TriggerFactory.cs` L139-L143 | 未勾選補跑時未呼叫 Misfire 指令，Quartz 預設對 RepeatCount=0 的 `SmartPolicy` 仍是 `FireNow` | 未勾選補跑時明確設定 `x.WithMisfireHandlingInstructionNextWithExistingCount()`（錯過即放棄不補跑） |
| **P1-4** | 消除並發規則 (`DoNotStart`/`StopExisting`) 競態 | `ProcessRunnerJob.cs` L62-L83 | `GetCurrentlyExecutingJobs()` 非原子鎖；`StopExisting` 沒等舊進程被殺乾淨就直接起新進程，容易發生檔案鎖定或 Port 衝突 | 以 `ConcurrentDictionary<JobKey, SemaphoreSlim>` 保護同一 Job 的併發進入檢查與 `StopExisting` 流程，並在 `Interrupt` 後短暫輪詢確認舊實例已釋放再啟動新程序 |
| **P1-5** | 修正非零結束碼 (`ExitCode != 0`) 成功/失敗判別 | `ProcessRunnerJob.cs` L206-L208, L252 | 外部腳本回傳 `ExitCode = 1` 時仍被標為 `IsSuccess = true` 與 `EventId = 201 (ActionCompleted)`，導致主畫面顯示「成功執行 (1)」，誤導告警與維運人員 | 預設 `ExitCode != 0` 應視為失敗 (`IsSuccess = false`、`ActionFailed(203)`)，或於 Job 設定提供「允許的非零成功結束碼清單（預設僅 `0`）」 |
| **P1-6** | 降低單次執行寫入 SQLite 的次數 | `ProcessRunnerJob.cs` L40, L102, L185, L187, L253 | 每次執行都進行 5 次獨立連線開啟與 `INSERT`（`107/110`、`129`、`100`、`200`、`201/203`），高頻排程下浪費大量交易 I/O | 保留關鍵節點（如 Triggered + Completed/Failed），或透過 `JobExecutionLogService` 重用單次批次交易寫入生命週期事件 |
| **P1-7** | 主畫面「下次執行時間」改取所有 Trigger 最早時間 | `JobItemViewModel.cs` L116-L117 | 目前寫死抓 `Triggers[0].NextFireTime`，多觸發器排程顯示失真 | 改用 `Triggers.Where(t => t.NextFireTime.HasValue).Min(t => t.NextFireTime)` |
| **P1-8** | 修正 UI `SchedulerApiService` (`HttpClient`) 資源洩漏 | `AddJobViewModel.cs`、`LogViewerWindow.xaml.cs`、`SystemLogViewerWindow.xaml.cs` | 每次開啟子視窗都 `new SchedulerApiService()` 且未 `Dispose()` | 改由應用程式層透過 DI 或靜態單例共用一個 `SchedulerApiService`（搭配單一長生命週期 `HttpClient`） |
| **P1-9** | 補齊 UI 操作錯誤處理 | `MainViewModel.cs` L311-L346 | `End/Disable/Enable/Delete` 皆未包覆 `try-catch`，API 離線或回傳錯誤時程式可能崩潰 | 比照 `RunJobAsync` 補上 `try-catch` 與友善錯誤視窗提示，並在操作期間顯示忙碌/防連點鎖定 |
| **P1-10** | 升級弱點套件並對齊 Simulator 核心邏輯 | `Scheduler.Api.csproj`、`Scheduler.Simulator/Program.cs` | `NU1903` 高風險弱點警告；Simulator 邏輯與 `TriggerFactory` 分叉且使用 `.NET 10` | 升級 `Microsoft.Data.Sqlite` / `SQLitePCLRaw` 至修補版本；讓 `Scheduler.Simulator` 直接引用 `Scheduler.Core` 的 `TriggerFactory` 並統一目標框架為 `.NET 8` |

### 4.3 P2 — 使用體驗與細節修正

| 編號 | 問題項目 | 影響檔案與位置 | 問題描述與建議方案 |
|---|---|---|---|
| **P2-1** | 實作真實「建立日期」與「最後修改時間」 | `JobItemViewModel.cs` L69、`JobsController.cs` | 於 `SaveJobAsync` 首次建立時將 `CreatedAtUtc` 寫入 `JobDataMap`（更新時保留原值，另存 `UpdatedAtUtc`），取代目前前端寫死的 `DateTimeOffset.Now` |
| **P2-2** | 補齊「到期時間 (`EndAt`)」介面與表單防呆 | `EditTriggerWindow.xaml`、`EditTriggerViewModel.cs` | 在 XAML 加上「到期日期/時間」勾選與輸入區；儲存前驗證「每週至少選一天」、「每月不可同時選 `L` 與其他天數」、「`EndAt` 不可早於 `StartAt`」 |
| **P2-3** | 修正 `TimePickerControl` 未失焦即存檔問題 | `TimePickerControl.xaml.cs`、`EditTriggerViewModel.cs` | 改為 `TextChanged` 即時驗證或按下儲存按鈕前強制刷新目前焦點控制項，確保時間不被吃字 |
| **P2-4** | 接通 `LogViewerWindow` 並顯示 `StdOut` / `StdErr` | `MainWindow.xaml`、`AddJobWindow.xaml`、`LogViewerWindow.xaml` | 在主畫面工具列與右鍵選單補上「執行紀錄」按鈕；在歷程詳情面板新增 `StdOut`/`StdErr` 分頁或折疊區塊與「複製全文」按鈕 |
| **P2-5** | 主清單補上「群組」欄位並清除無效 XAML 樣式 | `MainWindow.xaml` L18-L21, L160-L170 | DataGrid 增加「群組 (`JobGroup`)」欄位；移除 `MainWindow.xaml` 中壞掉且未使用的 `ConnectedDotStyle` |
| **P2-6** | 支援標準輸出編碼設定與執行模式相容性 | `ProcessRunnerJob.cs` L135-L157 | 隱藏執行增加編碼選項（系統預設 OEM / UTF-8 / Big5），解決 Python/Node/.NET CLI 輸出中文亂碼；轉為 Windows Service 後提示或自動將非互動排程轉為隱藏執行（Session 0 無法顯示視窗） |

---

## 5. 徹底解決「每天指定時間排程漏跑」的根因對照與五道防線

使用者提到**「使用 Windows 工作排程器常常遇到每天指定時間的排程漏跑」**。以下根據實務經驗盤點 Windows 工作排程器漏跑的 6 大真實原因，對比本系統現況並給出具體防護設計：

### 5.1 漏跑根因與本系統現況對照表

| Windows 工作排程器常見漏跑原因 | 本系統現況表現 | 必須補齊的強化關鍵 |
|---|---|---|
| **1. 系統休眠 / Modern Standby 睡死**（錯過時間點，醒來後預設不補跑） | ⚠️ 僅有二元開關（勾選補跑 or 完全不補跑）；`SimpleTrigger` 勾選會爆衝，Cron 則視 `MisfireThreshold` 而定 | 1. API 服務於執行期間或設定啟用防睡眠提示。<br>2. 新增「**補跑時間窗（例如錯過 30 分鐘內補跑一次，超過則告警不補跑）**」。 |
| **2. 前一次執行卡死未退出**（預設「不要啟動新執行個體」把後續每天的排程無限期擋掉） | ⚠️ 已支援 `MaxRunTimeSeconds` 超時強殺與 `StopExisting`，但 `DoNotStart` 被略過時沒有告警推播，使用者可能好幾天才發現 | 加入「連續略過 N 次」與「執行超時強制中斷」的即時告警通知 |
| **3. 帳號未登入 / 登出 / 密碼變更**（「只有使用者登入時才執行」導致沒人登入就漏跑） | ❌ 目前 `Scheduler.Api` 是 Tray 桌面程式，**必須有人登入桌面才會跑**，比 Windows Service 更容易因未登入或鎖機重開而漏跑！ | **P0-1 改為 Windows Service**（以本機系統帳戶或專用服務帳號在背景開機自啟，完全不依賴使用者登入狀態） |
| **4. 系統更新半夜自動重開機**（剛好撞到凌晨指定執行時間） | ❌ 重開機後若無人登入桌面，API 不會啟動；即使啟動，沒有明確的「錯過時間窗」也容易判定失敗 | Windows Service 自動啟動 + 開機延遲緩衝 + Misfire 補跑時間窗 |
| **5. 外部依賴短暫異常**（開機網路未就緒、檔案鎖定、遠端 DB 重啟瞬間失敗） | ❌ `ProcessRunnerJob` 失敗一次即結束，沒有自動重試機制 | 新增 **失敗自動重試策略（Retry N 次、間隔秒數 / 指數退避）** |
| **6. 排程器自身卡死或時鐘跳變**（主控台 QuickEdit 凍結、無外部監控） | ❌ 無 Watchdog，也沒有心跳外部通知，API 掛掉或卡死沒人知道 | 獨立 **Missed-Run Watchdog**（每分鐘核對預期應跑未跑的任務）+ 外部 Webhook 心跳 |

### 5.2 建議建立的「零漏跑五道防線」

1. **第一道防線 — 服務高可用宿主**：將 `Scheduler.Api` 改為 Windows Service，安裝時設定服務復原原則（第 1/2/後續次失敗皆於 1 分鐘內自動重啟），確保 7×24 全年無休且免登入自啟。
2. **第二道防線 — 智慧型 Misfire 補跑時間窗（Misfire Window）**：針對每天固定時間的排程，新增「允許補跑的最大遲到時間（例如 `30 分鐘`）」。主機若因重開機或短暫停機晚了 5 分鐘啟動，自動補跑該天任務；若超過時間窗（如隔天才開機）則安全略過並發送「錯過排程告警」，避免在錯誤時段誤觸發業務工作。
3. **第三道防線 — 任務級失敗自動重試（Retry Policy）**：當程式回傳非 0 ExitCode 或啟動失敗時，可設定自動重試（如最多重試 3 次，每次間隔 60 秒），專門克服清晨網路未連線、檔案被防毒/備份暫鎖的偶發失敗。
4. **第四道防線 — 獨立漏跑看門狗（Missed-Run Watchdog）**：由排程引擎內部獨立背景執行緒每分鐘巡檢一次「過去 10 分鐘內理論上應觸發、但 `JobExecutionLogs` 無對應觸發紀錄」的啟用中排程，若發現異常漏跑立即記錄嚴重錯誤並送出告警。
5. **第五道防線 — 多管道主動告警通知**：一旦發生「執行失敗（ExitCode ≠ 0）」、「執行超時強制中斷」、「因併發略過達 N 次」或「看門狗偵測漏跑」，立即透過 Email / Teams / Discord / Line / Telegram / 自訂 Webhook 主動通知維運人員，不再需要人工天天開視窗檢查。

---

## 6. 功能擴充建議路線圖（完全取代 Windows 工作排程器）

為了真正取代並全面超越 Windows 工作排程器，建議依以下三階段逐步擴充：

### Phase 1：高可靠核心與防漏跑補強（最優先）
- **Windows Service 化與一鍵安裝腳本**：提供 `install-service.ps1` / `uninstall-service.ps1`（含自動復原與防火牆提醒）。
- **失敗自動重試 (Retry Policy)**：每個 Job 可設定重試次數、重試間隔與是否只對非 0 ExitCode 重試。
- **補跑時間窗 (Misfire Grace Window)**：超越傳統「補跑 / 不補跑」二選一，精準控制遲到容許範圍。
- **告警通知整合 (Notification Channels)**：支援 Webhook（Teams / Discord / Slack / 自訂 HTTP）、SMTP Email；可針對單一 Job 或全域設定「失敗時通知」、「超時時通知」、「漏跑時通知」。
- **Missed-Run Watchdog 與健康心跳**：主動偵測漏跑，並可定期對外推送 Heartbeat（可接 Uptime Kuma / Healthchecks.io）。

### Phase 2：超越原生排程器的實用功能
- **工作相依串接 (Job Chaining / DAG)**：支援「A 排程成功完成後自動觸發 B 排程」（如先抓取資料 → 再轉檔 → 再發報表），解決以往靠估算時間錯開排程的痛點。
- **排除日曆 / 國定假日休眠 (Exclusion Calendar)**：整合 Quartz `HolidayCalendar` 或匯入台灣人事行政局休假日曆，設定「工作日才執行」或「國定假日自動跳過」。
- **開機後觸發 (`AtStartup`) 與延遲啟動**：補足 Windows 工作排程器「電腦啟動時觸發並延遲 N 秒」的經典情境。
- **多元動作類型 (Action Types)**：除了傳統執行檔，直接內建：
  - **PowerShell 腳本模式**（直接內嵌指令碼免另存 `.ps1`）
  - **HTTP Webhook 呼叫器**（GET/POST API、Headers、Body、驗收狀態碼）
  - **多步驟動作清單**（一個排程依序執行多個動作）
- **自訂環境變數與執行身分**：支援為特定排程注入 `PATH`、資料庫連線等環境變數（支援遮罩加密儲存），以及在 Windows 下指定執行帳號或以系統管理員權限執行。
- **資料庫自動熱備份**：每天清理完成後透過 SQLite `VACUUM INTO` 或備份 API 自動將 `quartz.db` 備份至指定路徑並保留最近 N 份。

### Phase 3：UI 操作體驗與大規模管理升級
- **即時搜尋、篩選與群組側邊欄**：支援依名稱/執行檔關鍵字搜尋、依狀態篩選（執行中 / 已停用 / 上次失敗 / 今日有執行）、依群組樹狀檢視（完全取代 Windows 工作排程器資料夾結構）。
- **批次操作與一鍵複製 (Duplicate)**：清單支援多選批次啟用 / 停用 / 刪除 / 匯出；右鍵新增「複製排程」快速建立相似任務。
- **內嵌「未來 10 次執行時間預覽」**：直接把 `Scheduler.Simulator` 邏輯整合進 `EditTriggerWindow`，設定當下即時顯示未來 10 次精準發動時間點，徹底杜絕設錯排程。
- **專家 Cron 模式與動態檔案瀏覽**：`EditTriggerWindow` 增加「直接輸入 Cron 表達式」分頁；`AddJobWindow` 增加瀏覽執行檔與工作目錄按鈕。
- **即時日誌串流 (Live Tail) 與完整日誌查詢**：執行中的排程可即時查看 `StdOut`/`StdErr` 串流輸出；日誌視窗支援超過 7 天的分頁查詢、成功/失敗篩選與匯出 CSV。
- **Windows 工作排程器 `.xml` 匯入轉換器**：支援直接匯入從 Windows 原生「工作排程器」匯出的 `.xml` 定義檔，自動解析轉換為本系統 `ScheduleRequest`，大幅降低大量排程搬遷成本。
- **多主機連線切換與深色模式切換**：UI 頂部支援下拉切換管理多台伺服器的 `Scheduler.Api`，並提供淺色 / 深色 / 跟隨系統主題切換。
