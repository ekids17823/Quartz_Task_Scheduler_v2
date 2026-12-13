<#
.SYNOPSIS
  反覆以同一份 prompt 執行 codex，直到進度檔標示全部完成；5 小時額度不足或用盡時自動等到重置後繼續。

.DESCRIPTION
  - 每次都以新的 codex 執行（codex exec）讀取同一份 prompt，工作進度以 repo 內的進度表為準，不依賴對話紀錄。
  - 啟動前讀取 %USERPROFILE%\.codex\sessions 最新紀錄中的 rate_limits：
      5 小時用量 >= -Threshold 時，等到 resets_at 之後再開始；
      週用量 >= -WeeklyStop 時停止並說明原因。
  - 執行中額度用盡導致 codex 結束時，等到重置後以同一份 prompt 重新執行（prompt 會先處理未 commit 的半成品）。
  - 進度檔出現「整體狀態：全部完成」時結束；出現「整體狀態：需要擁有者」時停止並顯示原因；找不到「整體狀態：進行中」也停止（結束代碼 7），不空跑 codex。
  - 執行期間防止電腦進入睡眠。

.EXAMPLE
  pwsh -File tools\agent\run-codex-loop.ps1
#>
[CmdletBinding()]
param(
    [string]$RepoDir = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$PromptFile = (Join-Path $PSScriptRoot "codex-ui-round5.prompt.md"),
    [string]$ProgressFile = "docs\12_UI設計審查_Apple觀點.md",
    [double]$Threshold = 95,
    [double]$WeeklyStop = 97,
    [int]$MaxRuns = 40,
    [int]$FallbackWaitMinutes = 30,
    [double]$ResetGraceMinutes = 2,
    [switch]$FullAccess,
    [string]$Model = "gpt-6.3-astra",
    [ValidateSet("low", "medium", "high", "xhigh")]
    [string]$ReasoningEffort = "medium",
    # 重置券：等待時間超過 CouponHintMinutes 且在到期前，跳出桌面通知提醒可以使用
    [datetime]$CouponExpiry = [datetime]"2026-12-13 05:39",
    [int]$CouponHintMinutes = 90,
    [switch]$NoNotify,
    [string]$CodexCommand = "codex",
    [string]$UsageFile,
    [string]$LogDir = (Join-Path $env:LOCALAPPDATA "QuartzTaskScheduler\codex-loop")
)
$ProgressPath = if ([IO.Path]::IsPathRooted($ProgressFile)) { $ProgressFile } else { Join-Path $RepoDir $ProgressFile }

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$logFile = Join-Path $LogDir ("loop-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))

function Write-Log([string]$message) {
    $line = "[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $message
    Write-Host $line
    Add-Content -Path $logFile -Value $line -Encoding utf8
}

Add-Type -Namespace CodexLoop -Name Power -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll")]
public static extern uint SetThreadExecutionState(uint flags);
"@
function Set-KeepAwake([bool]$on) {
    # ES_CONTINUOUS | ES_SYSTEM_REQUIRED
    [uint32]$flags = if ($on) { [uint32]2147483649 } else { [uint32]2147483648 }
    [void][CodexLoop.Power]::SetThreadExecutionState($flags)
}

function Get-Usage {
    # 同一份紀錄可能同時有 limit_id=codex（含用量）與 limit_id=premium（primary 為 null）的 rate_limits；
    # 額度用盡後的新紀錄甚至只有 premium。因此由新到舊逐檔、逐行往回找第一筆含有效 primary／secondary 的資料。
    $pattern = '"primary":\{"used_percent":([\d.]+),"window_minutes":\d+,"resets_at":(\d+)\},"secondary":\{"used_percent":([\d.]+),"window_minutes":\d+,"resets_at":(\d+)'
    if ($UsageFile) { $files = @($UsageFile) }
    else {
        $root = Join-Path $env:USERPROFILE ".codex\sessions"
        if (-not (Test-Path $root)) { return $null }
        $files = Get-ChildItem $root -Recurse -Filter *.jsonl | Sort-Object LastWriteTime -Descending | Select-Object -First 10 -ExpandProperty FullName
    }
    $m = $null
    foreach ($file in $files) {
        if (-not (Test-Path $file)) { continue }
        $lines = @(Select-String -Path $file -Pattern '"rate_limits"')
        for ($i = $lines.Count - 1; $i -ge 0 -and -not $m; $i--) {
            $hit = [regex]::Match($lines[$i].Line, $pattern)
            if ($hit.Success) { $m = $hit }
        }
        if ($m) { break }
    }
    if (-not $m) { return $null }
    [pscustomobject]@{
        Primary       = [double]$m.Groups[1].Value
        PrimaryReset  = [DateTimeOffset]::FromUnixTimeSeconds([long]$m.Groups[2].Value).LocalDateTime
        Weekly        = [double]$m.Groups[3].Value
        WeeklyReset   = [DateTimeOffset]::FromUnixTimeSeconds([long]$m.Groups[4].Value).LocalDateTime
    }
}

function Get-State {
    $path = $ProgressPath
    $line = Select-String -Path $path -Pattern '^整體狀態：(.+)$' | Select-Object -First 1
    if ($line) { return $line.Matches[0].Groups[1].Value.Trim() }
    return "（找不到整體狀態）"
}

$resumeFlag = Join-Path $LogDir "resume-now"

function Show-Notification([string]$title, [string]$text) {
    if ($NoNotify) { return }
    $ps = @"
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
`$n = New-Object System.Windows.Forms.NotifyIcon
`$n.Icon = [System.Drawing.SystemIcons]::Information
`$n.Visible = `$true
`$n.ShowBalloonTip(15000, '$($title.Replace("'", "''"))', '$($text.Replace("'", "''"))', 'Info')
Start-Sleep -Seconds 20
`$n.Dispose()
"@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($ps))
    Start-Process powershell.exe -WindowStyle Hidden -ArgumentList "-NoProfile", "-EncodedCommand", $encoded | Out-Null
}

function Wait-Until([datetime]$until, [string]$reason) {
    $until = $until.AddMinutes($ResetGraceMinutes)
    if (Test-Path $resumeFlag) { Remove-Item $resumeFlag -Force }
    Write-Log "$reason，等待到 $($until.ToString('MM/dd HH:mm')) 後繼續。使用重置券後，建立檔案 $resumeFlag 即可立即繼續。"
    $minutes = ($until - (Get-Date)).TotalMinutes
    if ($minutes -ge $CouponHintMinutes -and (Get-Date) -lt $CouponExpiry) {
        $msg = "codex 額度已用完，需等待 {0:N0} 分鐘（到 {1:HH:mm}）。重置券於 {2:MM/dd HH:mm} 到期，現在是使用的好時機；使用後執行 New-Item '{3}' 即可立即繼續。" -f $minutes, $until, $CouponExpiry, $resumeFlag
        Write-Log $msg
        Show-Notification "Codex 額度：可使用重置券" $msg
    }
    while ((Get-Date) -lt $until) {
        if (Test-Path $resumeFlag) {
            Remove-Item $resumeFlag -Force
            Write-Log "偵測到 resume-now，略過等待立即繼續。"
            return $true
        }
        Start-Sleep -Seconds ([Math]::Min(30, [Math]::Max(1, ($until - (Get-Date)).TotalSeconds)))
    }
    return $false
}

$codexArgs = @("exec", "-C", $RepoDir)
if ($FullAccess) { $codexArgs += "--dangerously-bypass-approvals-and-sandbox" }
else { $codexArgs += "--approve-for-me" }   # workspace-write 沙箱；需要提升權限的指令（git commit 等）交由自動審核
if ($Model) { $codexArgs += @("-m", $Model) }
# 推理強度在每次執行前決定：%LOCALAPPDATA%\QuartzTaskScheduler\codex-loop\effort.txt（low／medium／high／xhigh）優先於 -ReasoningEffort，
# 可在迴圈執行中修改，下一次執行 codex 時生效。
$effortFile = Join-Path $LogDir "effort.txt"
function Get-RunEffort {
    if (Test-Path $effortFile) {
        $e = (Get-Content -Raw $effortFile).Trim().ToLowerInvariant()
        if ($e -in @("low", "medium", "high", "xhigh")) { return $e }
    }
    return $ReasoningEffort
}

$prompt = Get-Content -Raw -Encoding utf8 $PromptFile
$limitPattern = 'usage limit|rate limit|hit your .*limit|\b429\b|Too Many Requests|try again (in|at)'
$failures = 0
$noProgress = 0
$skipUsageCheck = $false

Write-Log "開始。repo=$RepoDir 模型=$Model 推理強度=$ReasoningEffort 門檻=$Threshold% 記錄檔=$logFile"
Set-KeepAwake $true
try {
    for ($run = 1; $run -le $MaxRuns; $run++) {
        $state = Get-State
        if ($state -eq "全部完成") { Write-Log "進度表已標示全部完成，結束。"; exit 0 }
        if ($state -like "需要擁有者*") { Write-Log "停止：$state"; exit 2 }
        if ($state -ne "進行中") { Write-Log "停止：進度檔沒有「整體狀態：進行中」的輪次（目前：$state），不執行 codex。"; exit 7 }

        $usage = if ($skipUsageCheck) { $null } else { Get-Usage }
        $skipUsageCheck = $false
        if ($usage) {
            Write-Log ("額度：5 小時 {0}%（{1:MM/dd HH:mm} 重置），本週 {2}%（{3:MM/dd HH:mm} 重置）" -f $usage.Primary, $usage.PrimaryReset, $usage.Weekly, $usage.WeeklyReset)
            if ($usage.Weekly -ge $WeeklyStop) { Write-Log "停止：本週額度已用 $($usage.Weekly)%，於 $($usage.WeeklyReset) 重置後再執行本腳本。"; exit 3 }
            if ($usage.Primary -ge $Threshold -and $usage.PrimaryReset -gt (Get-Date)) {
                $skipUsageCheck = Wait-Until $usage.PrimaryReset "5 小時額度已用 $($usage.Primary)%"
            }
        }

        $headBefore = (git -C $RepoDir rev-parse HEAD).Trim()
        $progressBefore = Get-Content -Raw -Encoding utf8 ($ProgressPath)
        $runEffort = Get-RunEffort
        $runArgs = $codexArgs + @("-c", "model_reasoning_effort=$runEffort", "-")
        Write-Log "第 $run 次執行 codex（目前狀態：$state，推理強度：$runEffort）"
        $output = $prompt | & $CodexCommand @runArgs 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $logFile -Append
        $exitCode = $LASTEXITCODE
        $headAfter = (git -C $RepoDir rev-parse HEAD).Trim()
        $progressAfter = Get-Content -Raw -Encoding utf8 ($ProgressPath)
        $progressed = ($headAfter -ne $headBefore) -or ($progressAfter -ne $progressBefore)
        Write-Log "第 $run 次結束：結束代碼 $exitCode，HEAD $($headBefore.Substring(0,7)) → $($headAfter.Substring(0,7))"

        if ((Get-State) -ne "進行中") { continue }   # 全部完成、需要擁有者或狀態列被改名：回到迴圈開頭依狀態結束
        # 只看 codex 異常結束時的最後幾行，避免檔名或測試輸出中的 429 等字樣被誤判為額度用盡
        $tail = ($output | Select-Object -Last 40) -join "`n"
        $hitLimit = ($exitCode -ne 0) -and ($tail -match $limitPattern)
        $usage = Get-Usage
        if ($usage -and $usage.Primary -ge 99) { $hitLimit = $true }
        if ($hitLimit) {
            $failures = 0
            if ($usage -and $usage.PrimaryReset -gt (Get-Date)) { $skipUsageCheck = Wait-Until $usage.PrimaryReset "額度用盡" }
            else {
                # 讀不到用量檔時，改從錯誤訊息「try again at 3:07 AM」取得重置時刻
                $retry = [regex]::Match($tail, 'try again at (\d{1,2}:\d{2}\s*[AP]M)')
                $at = [datetime]::MinValue
                if ($retry.Success -and [datetime]::TryParse($retry.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$at)) {
                    $at = (Get-Date).Date.Add($at.TimeOfDay)
                    if ($at -le (Get-Date)) { $at = $at.AddDays(1) }
                    $skipUsageCheck = Wait-Until $at "額度用盡（依錯誤訊息的重置時間）"
                }
                else { $skipUsageCheck = Wait-Until (Get-Date).AddMinutes($FallbackWaitMinutes) "額度用盡（讀不到重置時間）" }
            }
            continue
        }

        if ($exitCode -ne 0) {
            $failures++
            Write-Log "codex 異常結束（連續 $failures 次）。"
            if ($failures -ge 3) { Write-Log "停止：連續 3 次異常結束，請查看記錄檔 $logFile"; exit 4 }
            Start-Sleep -Seconds 60
            continue
        }
        $failures = 0

        if ($progressed) { $noProgress = 0 }
        else {
            $noProgress++
            if ($noProgress -ge 2) { Write-Log "停止：連續 2 次執行沒有任何 commit 或進度變化，請查看記錄檔 $logFile"; exit 5 }
        }
    }
    Write-Log "停止：已達最大執行次數 $MaxRuns。"
    exit 6
}
finally {
    Set-KeepAwake $false
}
