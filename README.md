# Quartz Task Scheduler v2

文件版本：2026-12-18

一個整合 **ASP.NET Core API + Quartz.NET 3.16.1 + SQLite WAL 持久化** 與 **WPF (Fluent UI) 桌面管理端** 的 Windows 排程管理系統，適合需要完整執行歷程與輸出留存、錯過補跑時間窗與失敗重試、Windows 工作排程器匯入，以及穩定長期常駐執行的環境。

---

## 核心功能與技術亮點

- **排程生命週期管理與改名**：完整支援新增、修改、複製、重新命名與群組搬移／群組整批改名（含 `140` 欄位差異記錄與 `145`「已重新命名」事件）、多選批次執行／結束／停用／啟用／匯出／刪除，並具備同名新建防誤覆蓋保護（`409 Conflict`）。
- **直覺操作與範本輔助**：動作分頁支援五種動作範本與本機瀏覽按鈕；「顯示進階設定」預設折疊（非預設值自動展開）；單擊即可編輯觸發時間與鍵盤快捷鍵操作；記住視窗大小、欄寬與清單排序。
- **跨排程查詢、時間軸與系統狀態**：提供「執行紀錄查詢」跨排程檢視（含事件代碼中文說明與右鍵查看最近一次輸出）、虛擬化「未來排程時間軸」（含每 15 分鐘執行數長條與現在時間線）、以及「系統狀態」視窗（API／UI 版本、資料庫容量、立即備份、啟動本機 API 與管理登入自動啟動）。
- **高階管理檢視與 Windows 工作排程器匯入**：主畫面提供可收合階層式群組樹與右鍵選單、即時搜尋提示與六種執行狀態篩選（含狀態圖示與相對時間）；JSON 匯入先顯示預覽視窗並預設「略過已存在」；Windows 匯入支援本機／XML 預覽、匯入前編輯，並可選擇於本機匯入成功後停用 Windows 中的原工作。
- **多元觸發模式與精準週期控制**：支援「僅一次」、「定期循環（分／時／天）」、「每天／每隔 N 天」、「每週／每隔 N 週（指定星期幾）」、「每月（指定月分、第幾日或第 N 個星期幾）」及「API 啟動時（延遲 0～3600 秒）」，支援設定到期時間（`EndAt`）與「預覽未來 10 次」即時試算。
- **補跑時間窗與失敗自動重試**：新建排程預設勾選「錯過盡快執行」，可自訂 `0`～`1440` 分鐘補跑時間窗（預設 `10` 分鐘）與自動重試次數／間隔秒數，並區分 `330`（偵測錯過）、`331`（超過時間窗略過）與 `332`（已停用略過）事件。
- **可控執行結果與輸出留存**：支援自訂「視為成功的結束代碼」（如 `0`、`0,2`、`0-7`）、外部程式輸出編碼（`OEM` / `UTF8` / `Big5`）及尾端緩衝保留上限（預設 `16 KB`，可調 `1`～`1024 KB`）；隱藏模式啟動子程序後立即關閉標準輸入。歷史事件清單與輸出本文分表儲存（`JobExecutionOutputs`），點選單筆事件後按需載入與複製完整輸出。
- **長時間運作與維運自動化**：啟用 SQLite WAL、`Private` 快取與 `JobRunSummary` 摘要表；`Scheduler.Api` 採用 Workstation GC 並具備單一執行個體 Mutex 保護；內建每日 03:00 日誌清理（`System_LogCleanup`）與每日 03:30 線上一致資料庫備份（`System_DatabaseBackup`），同時可透過 `scripts/register-startup-task.ps1` 或「系統狀態」視窗註冊登入自動啟動；UI 與 API 皆配置原創雙版本識別圖示。

---

## 專案架構

| 專案 / 目錄 | 目標框架 | 職責說明 |
|---|---|---|
| **`Scheduler.Core`** | `.NET 8.0` | 共用資料模型、系統保留定義 (`SystemJobs`)、共用驗證與觸發器工廠、外部程序執行與並發閘門、備份／清理工作及 Windows Task XML 轉換器 |
| **`Scheduler.Api`** | `.NET 8.0` (Windows) | ASP.NET Core Web API 宿主與 WinForms 系統通知區域圖示、單一執行個體保護、啟動遷移與開機排程服務、背景記錄與查詢服務、Swagger 文件 |
| **`Scheduler.Ui`** | `.NET 8.0` (Windows) | WPF + WPF-UI + CommunityToolkit.Mvvm 桌面端操作介面、群組樹與搜尋篩選、排程／觸發編輯、Windows 匯入與日誌檢視視窗 |
| **`Scheduler.Simulator`** | `.NET 10.0` | 獨立 CLI 觸發時間點模擬測試輔助工具 |
| **`Scheduler.Tests`** | `.NET 8.0` (Windows) | xUnit 自動化單元、整合與 WPF UI STA 測試套件 |
| **`tools/` & `scripts/`** | `.NET 8.0` / PowerShell | 資料庫壓測資料產生器（`StressSeeder`）、原創圖示產生工具（`IconGenerator`）及常駐工作註冊／壓測輔助腳本 |

---

## 快速開始

### 1. 環境需求
- Windows 10 / 11 或 Windows Server（含桌面工作階段）
- 開發：Visual Studio（「.NET 桌面開發」與「ASP.NET 與網頁程式開發」工作負載），含 .NET 8 SDK（若要編譯執行 `Scheduler.Simulator` 則另需 .NET 10 SDK）
- 部署目標電腦：**不需安裝 .NET**。對 `Scheduler.Api` 與 `Scheduler.Ui` 按右鍵 →「發行…」→ 設定檔 `SelfContained-win-x64`，輸出於 `publish\QuartzScheduler\`，整個資料夾複製過去即可（詳見 [部署維運與測試手冊](docs/03_部署維運與測試手冊.md) 第 5、6 節）

### 2. 建置與執行測試
於專案根目錄開啟終端機：

```powershell
dotnet build QuartzTaskScheduler.slnx -v minimal
dotnet test QuartzTaskScheduler.slnx --no-build -v minimal
```

### 3. 啟動順序
1. **啟動後端 API 引擎**：執行 `Scheduler.Api`（以偵錯或發佈後的 `Scheduler.Api.exe` 執行），程式常駐於系統通知區圖示。以 `dotnet run --project Scheduler.Api\Scheduler.Api.csproj` 啟動時為 Development 環境，可開啟 `http://localhost:5196/swagger` 檢視 API 文件；直接執行 `Scheduler.Api.exe`（Production 環境）不提供 Swagger。
2. **啟動前端 WPF 桌面端**：執行 `Scheduler.Ui`（可先確認 `Scheduler.Ui/appsettings.json` 中之 `SchedulerApi:BaseUrl`），主畫面自動檢查 API 連線與清單狀態。
3. **註冊登入自動啟動（選用）**：UI「系統 ▾」→「自動啟動管理」→「註冊自動啟動」（登入時啟動＋每 5 分鐘檢查，工作名稱 `QuartzTaskSchedulerApi_<實例資料夾名稱>`）。也可以系統管理員身分執行 `.\scripts\register-startup-task.ps1 -ExePath "<Scheduler.Api.exe 路徑>"`。

---

## 重要設定說明 (`Scheduler.Api/appsettings.json`)

```json
{
  "Kestrel": {
    "Endpoints": {
      "Http": {
        "Url": "http://0.0.0.0:5196"
      }
    }
  },
  "Quartz": {
    "MisfireThresholdSeconds": 60,
    "ThreadPool": {
      "MaxConcurrency": 50
    }
  },
  "JobExecutionLogRetentionDays": 30,
  "AuditLogRetentionDays": 365,
  "ProcessOutput": {
    "DefaultMaxCapturedKB": 16
  },
  "ScheduleExecutionFileLog": {
    "Enabled": true,
    "Directory": "logs/schedules",
    "RetentionDays": 30,
    "MinimumLevel": "Information",
    "MaxFileSizeMB": 100,
    "MaxTotalSizeMB": 2048
  },
  "DatabaseBackup": {
    "Enabled": true,
    "Directory": "backups",
    "KeepCount": 7,
    "TimeoutSeconds": 1800
  },
  "SystemCleanup": {
    "VacuumEnabled": false,
    "DeleteBatchSize": 5000,
    "BatchDelayMilliseconds": 25,
    "BusyTimeoutSeconds": 5,
    "DeleteStepTimeoutSeconds": 300,
    "WalCheckpointTimeoutSeconds": 60,
    "VacuumTimeoutSeconds": 1800,
    "TotalTimeoutSeconds": 2700,
    "VacuumMinimumFreeMegabytes": 64,
    "VacuumMinimumFreePercent": 10
  }
}
```

---

## 交接與維運文件

**2026.12.18** 修正日誌輪替期間的容量控管。雙 API 與發行版負載測試各跑滿四小時。請參閱[四小時耐久測試驗收報告](docs/15_四小時耐久測試驗收報告.md)，查看記憶體趨勢、清理與還原結果，以及磁碟用量估算。

系統完整操作與維護文件位於 `docs/` 目錄下：

- **[交接文件入口](docs/00_交接文件入口.md)** — 專案全貌、核心資料流、設計決策與快速排查指南
- **[前端使用者操作手冊](docs/01_前端使用者操作手冊.md)** — UI 所有按鈕、搜尋與群組樹、觸發類型、補跑時間窗、Windows 匯入與日常操作指南
- **[後端開發實作說明](docs/02_後端開發實作說明.md)** — Quartz 引擎設計、資料表結構、摘要與輸出分表、背景寫入、系統排程與全部 REST API
- **[部署維運與測試手冊](docs/03_部署維運與測試手冊.md)** — 實體機與遠端部署、常駐工作註冊、備份還原、觸發器重建與耐久壓測工具
- **[關鍵字索引](docs/04_關鍵字索引.md)** — 快速搜尋系統內所有 Symbol、設定鍵、錯誤碼與功能說明之位置
- **[版本更新說明](docs/09_版本更新說明.md)** — 完整改版總覽、行為變更、新功能操作、設定鍵／API 變更與升級步驟
- **[UI 操作手冊（簡報）](<docs/10_UI操作手冊_(Security C).pptx>)** — 含操作畫面的圖解版 UI 手冊
- **[使用者簡易指南](USER_MANUAL.md)** — 給終端維運與排程管理員的快速上手操作說明
- `docs/05`～`08` — 盤點審查、優化施工驗收與功能擴充規格歷史文件
