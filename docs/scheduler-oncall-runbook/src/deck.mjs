/** @jsxRuntime automatic */
/** @jsxImportSource @oai/artifact-tool/presentation-jsx */

const {
  Presentation,
  PresentationFile,
  row,
  column,
  grid,
  panel,
  text,
  shape,
  rule,
  fill,
  hug,
  fixed,
  wrap,
  fr,
  auto
} = await import("@oai/artifact-tool");

const { paint, stroke } = await import("@oai/artifact-tool/presentation-jsx");

const W = 1920;
const H = 1080;
const BG = "#0B1220";
const BG2 = "#111C30";
const FG = "#F8FAFC";
const MUTED = "#B7C4D8";
const ACCENT = "#38BDF8";
const WARN = "#F97316";
const DANGER = "#F43F5E";
const OK = "#22C55E";
const RULE = "#334155";
const PANEL = "#142238";
const PANEL2 = "#1A2942";
const FONT = "Aptos";

const presentation = Presentation.create({
  slideSize: { width: W, height: H }
});

function t(value, name, size, color = FG, bold = false, width = fill) {
  return text(value, {
    name,
    width,
    height: hug,
    style: {
      fontFamily: FONT,
      fontSize: size,
      color,
      bold,
      letterSpacing: 0,
      lineHeight: 1.08
    }
  });
}

function pill(value, name, color) {
  return panel(
    {
      name,
      width: hug,
      height: hug,
      padding: { x: 18, y: 10 },
      fill: paint(color),
      borderRadius: 999
    },
    t(value, `${name}-text`, 18, BG, true, wrap(240))
  );
}

function banner(label, title, subtitle, note) {
  return column(
    { name: `${label}-banner`, width: fill, height: hug, gap: 14 },
    [
      row({ name: `${label}-eyebrow-row`, width: fill, height: hug, gap: 14 }, [
        panel(
          {
            name: `${label}-pill`,
            width: fixed(74),
            height: hug,
            padding: { x: 16, y: 10 },
            fill: paint(ACCENT),
            borderRadius: 999
          },
          t(label, `${label}-pill-text`, 18, BG, true, fixed(42))
        ),
        note ? t(note, `${label}-note`, 18, MUTED, false, fixed(250)) : shape({ width: fixed(1), height: fixed(1) })
      ]),
      t(title, `${label}-title`, 48, FG, true),
      t(subtitle, `${label}-subtitle`, 24, MUTED, false, wrap(1460))
    ]
  );
}

function footer(index, tag = "Quartz Task Scheduler v2") {
  return row(
    { name: `footer-${index}`, width: fill, height: hug, gap: 18 },
    [
      t(tag, `footer-tag-${index}`, 14, MUTED),
      shape({ width: fill, height: fixed(1) }),
      t(`${String(index).padStart(2, "0")} / 12`, `footer-page-${index}`, 14, MUTED, true, hug)
    ]
  );
}

function band(title, body, color, name) {
  return panel(
    {
      name,
      width: fill,
      height: hug,
      padding: { x: 24, y: 18 },
      fill: paint(PANEL),
      stroke: stroke(color, 3),
      borderRadius: 10
    },
    column({ width: fill, height: hug, gap: 8 }, [
      t(title, `${name}-title`, 22, color, true),
      t(body, `${name}-body`, 20, FG)
    ])
  );
}

function list(items, name, color = ACCENT, size = 24) {
  return column(
    { name, width: fill, height: hug, gap: 12 },
    items.map((item, i) =>
      row({ name: `${name}-row-${i}`, width: fill, height: hug, gap: 12 }, [
        t(">", `${name}-mark-${i}`, size, color, true, hug),
        t(item, `${name}-item-${i}`, size, FG)
      ])
    )
  );
}

function tableCell(value, name, size = 18, color = FG, bold = false) {
  return panel(
    {
      name,
      width: fill,
      height: hug,
      padding: { x: 14, y: 12 },
      fill: paint(PANEL),
      borderRadius: 4
    },
    t(value, `${name}-text`, size, color, bold)
  );
}

function addSlide(index, children, fillColor = BG) {
  const slide = presentation.slides.add();
  slide.compose(
    panel(
      {
        name: `slide-${index}-background`,
        width: fill,
        height: fill,
        padding: 0,
        fill: paint(fillColor)
      },
      column(
        {
          name: `slide-${index}-root`,
          width: fill,
          height: fill,
          padding: { x: 72, y: 60 },
          gap: 28
        },
        [...children, shape({ width: fill, height: fill }), footer(index)]
      )
    ),
    { frame: { left: 0, top: 0, width: W, height: H }, baseUnit: 8 }
  );
}

function metric(value, label, color, name) {
  return column({ name, width: fill, height: hug, gap: 8 }, [
    t(value, `${name}-value`, 72, color, true),
    t(label, `${name}-label`, 20, MUTED)
  ]);
}

function phase(title, bullets, color, name) {
  return column({ name, width: fill, height: hug, gap: 12 }, [
    row({ width: fill, height: hug, gap: 12 }, [
      shape({ name: `${name}-line`, width: fixed(12), height: fixed(44), fill: paint(color), borderRadius: 6 }),
      t(title, `${name}-title`, 28, FG, true)
    ]),
    list(bullets, `${name}-items`, color, 21)
  ]);
}

addSlide(1, [
  row({ name: "cover-header", width: fill, height: hug, gap: 18 }, [
    pill("值班異常排除", "cover-pill", WARN),
    t("RUNBOOK", "cover-runbook", 18, MUTED, true, fixed(180))
  ]),
  rule({ name: "cover-rule", width: fixed(280), stroke: ACCENT, weight: 6 }),
  t("排程器發生異常時，先保服務，再保證據", "cover-title", 72, FG, true, wrap(1540)),
  t("Quartz Task Scheduler v2 on-call playbook | API, UI, Quartz, SQLite, long-running jobs, restart verification", "cover-subtitle", 28, MUTED, false, wrap(1500)),
  row({ name: "cover-metrics", width: fill, height: hug, gap: 48 }, [
    metric("12", "張處理步驟", ACCENT, "cover-metric-slides"),
    metric("50", "預設 Quartz 併發名額", OK, "cover-metric-pool"),
    metric("15s", "UI API timeout", WARN, "cover-metric-timeout")
  ]),
  band("值班原則", "不要把 UI 未連線直接等同排程已停止；先確認 API、Quartz、主機資源與資料庫來源。", OK, "cover-principle")
], BG);

addSlide(2, [
  banner("01", "先分流症狀，避免一開始就重啟", "值班第一分鐘只做分類：所有排程、單一排程、UI 連線、關閉卡住。", "Triage"),
  grid(
    {
      name: "triage-grid",
      width: fill,
      height: hug,
      columns: [fr(1), fr(1)],
      rows: [auto, auto],
      columnGap: 18,
      rowGap: 18
    },
    [
      band("所有排程像沒跑", "先確認 API 是否仍在、`GET /api/jobs` 是否回應、主機資源是否飽和。", DANGER, "triage-all"),
      band("單一排程沒跑", "先看停用、NextFireTime、Trigger 是否過期、紀錄是否顯示併發略過。", WARN, "triage-one"),
      band("UI 顯示未連線", "先核對 Port/BaseUrl 與 API 回應，別直接把 UI 當 Quartz 狀態。", ACCENT, "triage-ui"),
      band("結束 API 卡住", "先看是否有長任務仍在執行；目前關閉會等待現有 Job 完成。", OK, "triage-stop")
    ]
  ),
  list([
    "先記下時間、主機、值班人、現象與最後一次正常觀察時間。",
    "若影響業務流程，先通知相關窗口再進行中斷或重啟。",
    "先保留 Job log、Audit log 與當下排程清單，再做破壞性動作。"
  ], "triage-rules", ACCENT, 23)
]);

addSlide(3, [
  banner("02", "第一分鐘檢查樹", "先確認服務存活，再確認排程狀態，再確認資源瓶頸。", "Decision tree"),
  row({ name: "decision-columns", width: fill, height: hug, gap: 28 }, [
    phase("A. API 是否存活", [
      "通知區是否有 Quartz Task Scheduler API",
      "API Port 是否為設定值",
      "`GET /api/jobs` 是否回應"
    ], ACCENT, "phase-api"),
    phase("B. 排程是否可觸發", [
      "Job 是否已停用",
      "Trigger 是否有 NextFireTime",
      "是否因 DoNotStart 被略過"
    ], WARN, "phase-schedule"),
    phase("C. 主機是否被拖垮", [
      "CPU / RAM / Disk I/O",
      "外部程序是否大量卡住",
      "共用 DB / 檔案 / 網路是否阻塞"
    ], DANGER, "phase-host")
  ]),
  band("判斷", "API 能回應但單一 Job 沒跑，先查該 Job。API 不能回應且主機資源異常，先穩住主機再談重啟。", OK, "decision-rule")
]);

addSlide(4, [
  banner("03", "UI 未連線排查", "UI 是 API 客戶端；UI 斷線本身不能證明 Quartz 停止。", "Connection"),
  grid(
    {
      name: "ui-grid",
      width: fill,
      height: hug,
      columns: [fr(0.9), fr(1.1)],
      rows: [auto],
      columnGap: 26
    },
    [
      column({ name: "ui-steps", width: fill, height: hug, gap: 16 }, [
        band("1. 設定", "API `Kestrel:Endpoints:Http:Url` 與 UI `SchedulerApi:BaseUrl` Port 要一致。", ACCENT, "ui-config"),
        band("2. 本機位址", "本機預設 UI 使用 `http://127.0.0.1:5196/`，避免 `localhost` 解析差異。", OK, "ui-loopback"),
        band("3. timeout", "UI API timeout 為 15 秒；API 太慢也會顯示未連線。", WARN, "ui-timeout")
      ]),
      column({ name: "ui-proof", width: fill, height: hug, gap: 16 }, [
        t("API 有回應時，依序證明：", "ui-proof-title", 30, FG, true),
        list([
          "排程清單能回傳",
          "UI 設定指向相同 Port",
          "API 回應時間沒有超過 timeout",
          "日誌 summary 查詢沒有被資料量拖慢"
        ], "ui-proof-list", OK, 24),
        band("不要先做", "不要先刪資料庫、不要直接認定所有排程停止、不要反覆重啟 UI 掩蓋 API 問題。", DANGER, "ui-dont")
      ])
    ]
  )
]);

addSlide(5, [
  banner("04", "長時間排程不是小事，但先分清影響面", "同一 Job 不重疊，和整台排程器不塞車，是兩件事。", "Long jobs"),
  row({ name: "long-metrics", width: fill, height: hug, gap: 54 }, [
    metric("1", "單一長跑 Job 主要佔用名額", ACCENT, "long-one"),
    metric("5m", "高頻觸發可快速略過", WARN, "long-five"),
    metric("50", "預設 worker pool 上限", OK, "long-fifty")
  ]),
  grid(
    {
      name: "long-grid",
      width: fill,
      height: hug,
      columns: [fr(1), fr(1)],
      rows: [auto, auto],
      columnGap: 18,
      rowGap: 18
    },
    [
      band("DoNotStart", "上一輪還在跑時，後續觸發會寫入略過紀錄，不會再開第二份同 Job 外部程序。", OK, "long-donotstart"),
      band("真正風險", "多個長任務、主機資源耗盡、共用 DB 或檔案鎖住，才會間接拖慢其他 Job 與 API。", DANGER, "long-risk"),
      band("處置", "設定 MaxRunTimeSeconds，追蹤異常拉長時段，必要時先終止可安全中止的作業。", WARN, "long-action"),
      band("證據", "查工作紀錄的觸發、開始、完成、略過與中斷 EventId；不要只看 UI 最後結果。", ACCENT, "long-proof")
    ]
  )
]);

addSlide(6, [
  banner("05", "所有排程都像沒跑", "這是值班優先級最高的症狀，先找共用層。", "Global symptom"),
  list([
    "API 是否已退出、卡在關閉等待，或被外部因素終止。",
    "Quartz worker 是否被大量長任務佔滿；預設併發上限雖為 50，主機仍可能先飽和。",
    "Quartz 持久化資料庫是否為 API ContentRoot 下的 `quartz.db`。",
    "SQLite 是否被清理、查詢、外部程序或磁碟異常拖慢。",
    "API log 與 schedule file log 是否出現啟動、寫入或執行錯誤。"
  ], "global-list", DANGER, 25),
  band("重啟前最低證據", "目前執行中 Job、API 回應結果、通知區狀態、最近 schedule log、CPU/RAM/Disk 快照。", WARN, "global-evidence")
]);

addSlide(7, [
  banner("06", "單一排程異常", "先排除設定與業務程序，再看 Quartz。", "Single job"),
  grid(
    {
      name: "single-table",
      width: fill,
      height: hug,
      columns: [fr(0.9), fr(1.1), fr(1.2)],
      rows: [auto, auto, auto, auto, auto],
      columnGap: 8,
      rowGap: 8
    },
    [
      tableCell("檢查點", "single-h1", 18, ACCENT, true),
      tableCell("看到什麼", "single-h2", 18, ACCENT, true),
      tableCell("處置", "single-h3", 18, ACCENT, true),
      tableCell("停用狀態", "single-r1c1"),
      tableCell("Job 或 Trigger 顯示已停用", "single-r1c2"),
      tableCell("確認業務允許後啟用", "single-r1c3"),
      tableCell("時間窗口", "single-r2c1"),
      tableCell("NextFireTime 為空或 EndAt 已過", "single-r2c2"),
      tableCell("調整 Trigger 設定", "single-r2c3"),
      tableCell("併發規則", "single-r3c1"),
      tableCell("工作紀錄顯示依並發規則略過", "single-r3c2"),
      tableCell("看上一輪是否卡住或耗時超預期", "single-r3c3"),
      tableCell("外部程序", "single-r4c1"),
      tableCell("ExitCode、STDERR、工作目錄或參數錯", "single-r4c2"),
      tableCell("修正腳本/路徑/權限，再手動測試", "single-r4c3")
    ]
  ),
  band("更新保護", "新增或編輯若遇到 Cron 格式或 TriggerKey 衝突，API 會拒絕新設定並保留既有 Job。", OK, "single-safe-update")
]);

addSlide(8, [
  banner("07", "重啟 API 的判斷點", "重啟是手段，不是診斷結果。", "Restart"),
  row({ name: "restart-columns", width: fill, height: hug, gap: 30 }, [
    phase("可以考慮重啟", [
      "API 已無回應",
      "主機資源已穩定",
      "業務窗口接受等待或中止"
    ], OK, "restart-yes"),
    phase("先不要重啟", [
      "正在跑不可中斷批次",
      "還沒記錄當下證據",
      "只看到 UI 未連線"
    ], DANGER, "restart-no"),
    phase("重啟後驗證", [
      "API 可回應",
      "排程清單一致",
      "NextFireTime 恢復",
      "下一輪實際執行"
    ], ACCENT, "restart-after")
  ]),
  band("注意", "通知區關閉 API 有執行中 Job 時會先要求確認；目前確認後仍等待現有 Job 完成。", WARN, "restart-note")
]);

addSlide(9, [
  banner("08", "資料庫與資料來源一致性", "多份 `quartz.db` 會讓排程、日誌與 UI 看起來像不同世界。", "SQLite"),
  list([
    "目前 API 以 `ContentRoot` 固定資料庫位置。",
    "Quartz persistent store、JobExecutionLogs、AuditLogs 與 LogCleanupJob 共用同一連線服務。",
    "不要從不同輸出目錄混用 API 執行檔後再比對 UI 畫面。",
    "不要在值班中手動搬移或覆蓋 `quartz.db`，除非已有備份與回復計畫。"
  ], "db-list", ACCENT, 24),
  grid(
    {
      name: "db-grid",
      width: fill,
      height: hug,
      columns: [fr(1), fr(1)],
      rows: [auto],
      columnGap: 18
    },
    [
      band("先看", "資料庫檔案最後修改時間、大小、API 根目錄與目前部署路徑。", OK, "db-look"),
      band("再看", "QRTZ trigger 狀態與 JobExecutionLogs 最近事件是否對得上。", WARN, "db-next")
    ]
  )
]);

addSlide(10, [
  banner("09", "關閉 API 與中斷 Job 的差別", "值班必須知道自己停的是服務，還是外部程序。", "Shutdown"),
  grid(
    {
      name: "shutdown-grid",
      width: fill,
      height: hug,
      columns: [fr(0.8), fr(1.2), fr(1.2)],
      rows: [auto, auto, auto, auto],
      columnGap: 8,
      rowGap: 8
    },
    [
      tableCell("動作", "shutdown-h1", 18, ACCENT, true),
      tableCell("目前行為", "shutdown-h2", 18, ACCENT, true),
      tableCell("值班判斷", "shutdown-h3", 18, ACCENT, true),
      tableCell("通知區結束 API", "shutdown-r1c1"),
      tableCell("無 Job 直接關；有 Job 先確認，之後等待完成。", "shutdown-r1c2"),
      tableCell("適合正常維護與保守停機。", "shutdown-r1c3"),
      tableCell("UI 中斷 Job", "shutdown-r2c1"),
      tableCell("發送 interrupt，ProcessRunnerJob 會終止 process tree。", "shutdown-r2c2"),
      tableCell("只對可安全中止的工作使用。", "shutdown-r2c3"),
      tableCell("MaxRunTimeSeconds", "shutdown-r3c1"),
      tableCell("超時後自動取消並記錄停止事件。", "shutdown-r3c2"),
      tableCell("長任務應事先設定。", "shutdown-r3c3")
    ]
  ),
  band("底線", "不要用直接殺程序取代有紀錄的中斷流程，除非服務已完全失控且已保存證據。", DANGER, "shutdown-bottom")
]);

addSlide(11, [
  banner("10", "重啟後的驗證與交班", "沒有驗證的重啟，只是把問題延後。", "Verify"),
  row({ name: "verify-columns", width: fill, height: hug, gap: 28 }, [
    phase("驗證服務", [
      "API 回應",
      "UI 已連線",
      "Port/BaseUrl 正確"
    ], ACCENT, "verify-service"),
    phase("驗證排程", [
      "關鍵 Job NextFireTime",
      "下一輪實際觸發",
      "長任務未重疊"
    ], OK, "verify-jobs"),
    phase("交班紀錄", [
      "現象與時間線",
      "做過的動作",
      "未解風險"
    ], WARN, "verify-handoff")
  ]),
  band("必要欄位", "事件時間、受影響 Job、API 狀態、主機資源、log 證據、是否中斷 Job、是否重啟 API、後續追蹤人。", OK, "verify-fields")
]);

addSlide(12, [
  banner("11", "值班口袋清單", "遇到異常時照順序做，降低憑感覺操作。", "Checklist"),
  grid(
    {
      name: "checklist-grid",
      width: fill,
      height: hug,
      columns: [fr(1), fr(1)],
      rows: [auto, auto, auto],
      columnGap: 18,
      rowGap: 18
    },
    [
      band("1. 分類", "全域、單一 Job、UI 連線、關閉等待。", ACCENT, "check-1"),
      band("2. 證據", "API 回應、Job log、schedule log、主機資源、資料庫位置。", OK, "check-2"),
      band("3. 處置", "修設定、中斷可安全中止的 Job、或重啟 API。", WARN, "check-3"),
      band("4. 驗證", "下一輪觸發、UI 連線、NextFireTime、無重疊執行。", OK, "check-4"),
      band("5. 交班", "時間線、影響面、根因假設、未解風險。", ACCENT, "check-5"),
      band("6. 升級", "涉及業務資料一致性、外部 DB lock 或主機資源失控時升級處理。", DANGER, "check-6")
    ]
  ),
  t("優先順序：先確認服務真相，再保留證據，最後才做中斷與重啟。", "closing-line", 34, FG, true, wrap(1500))
]);

export async function exportDeck(outputPath) {
  const pptx = await PresentationFile.exportPptx(presentation);
  await pptx.save(outputPath);
  return presentation;
}

export { presentation };
