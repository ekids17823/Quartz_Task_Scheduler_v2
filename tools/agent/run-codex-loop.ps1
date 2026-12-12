<#
.SYNOPSIS
  反覆以同一份 prompt 執行 codex，直到進度檔標示全部完成；5 小時額度不足或用盡時自動等到重置後繼續。

.DESCRIPTION
  - 每次都以新的 codex 執行（codex exec）讀取同一份 prompt，工作進度以 repo 內的進度表為準，不依賴對話紀錄。
  - 啟動前讀取 %USERPROFILE%\.codex\sessions 最新紀錄中的 rate_limits：
      5 小時用量 >= -Threshold 時，等到 resets_at 之後再開始；
      週用量 >= -WeeklyStop 時停止並說明原因。
  - 執行中額度用盡導致 codex 結束時，等到重置後以同一份 prompt 重新執行（prompt 會先處理未 commit 的半成品）。
  - 進度檔出現「整體狀態：全部完成」時結束；出現「整體狀態：需要擁有者」時停止並顯示原因。
  - 執行期間防止電腦進入睡眠。

.EXAMPLE
  pwsh -File tools\agent\run-codex-loop.ps1
#>
[CmdletBinding()]
param(
    [string]$RepoDir = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path,
    [string]$PromptFile = (Join-Path $PSScriptRoot "codex-ui-round5.prompt.md"),
    [string]$ProgressFile = "docs\12_UI設計審查_Apple觀點.md",
    [double]$Threshold = 85,
    [double]$WeeklyStop = 97,
    [int]$MaxRuns = 40,
    [int]$FallbackWaitMinutes = 30,
    [double]$ResetGraceMinutes = 2,
    [switch]$FullAccess,
    [string]$Model,
    [string]$CodexCommand = "codex",
    [string]$UsageFile,
    [string]$LogDir = (Join-Path $env:LOCALAPPDATA "QuartzTaskScheduler\codex-loop")
)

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
    $file = $UsageFile
    if (-not $file) {
        $root = Join-Path $env:USERPROFILE ".codex\sessions"
        if (-not (Test-Path $root)) { return $null }
        $file = Get-ChildItem $root -Recurse -Filter *.jsonl | Sort-Object LastWriteTime -Descending |
            Where-Object { Select-String -Path $_.FullName -Pattern '"rate_limits"' -Quiet } | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $file -or -not (Test-Path $file)) { return $null }
    $line = Select-String -Path $file -Pattern '"rate_limits"' | Select-Object -Last 1
    if (-not $line) { return $null }
    $m = [regex]::Match($line.Line, '"primary":\{"used_percent":([\d.]+),"window_minutes":\d+,"resets_at":(\d+)\},"secondary":\{"used_percent":([\d.]+),"window_minutes":\d+,"resets_at":(\d+)')
    if (-not $m.Success) { return $null }
    [pscustomobject]@{
        Primary       = [double]$m.Groups[1].Value
        PrimaryReset  = [DateTimeOffset]::FromUnixTimeSeconds([long]$m.Groups[2].Value).LocalDateTime
        Weekly        = [double]$m.Groups[3].Value
        WeeklyReset   = [DateTimeOffset]::FromUnixTimeSeconds([long]$m.Groups[4].Value).LocalDateTime
    }
}

function Get-State {
    $path = Join-Path $RepoDir $ProgressFile
    $line = Select-String -Path $path -Pattern '^整體狀態：(.+)$' | Select-Object -First 1
    if ($line) { return $line.Matches[0].Groups[1].Value.Trim() }
    return "（找不到整體狀態）"
}

function Wait-Until([datetime]$until, [string]$reason) {
    $until = $until.AddMinutes($ResetGraceMinutes)
    Write-Log "$reason，等待到 $($until.ToString('MM/dd HH:mm')) 後繼續。"
    while ((Get-Date) -lt $until) {
        Start-Sleep -Seconds ([Math]::Min(300, [Math]::Max(1, ($until - (Get-Date)).TotalSeconds)))
    }
}

$codexArgs = @("exec", "-C", $RepoDir)
if ($FullAccess) { $codexArgs += "--dangerously-bypass-approvals-and-sandbox" }
else { $codexArgs += "--approve-for-me" }   # workspace-write 沙箱；需要提升權限的指令（git commit 等）交由自動審核
if ($Model) { $codexArgs += @("-m", $Model) }
$codexArgs += "-"

$prompt = Get-Content -Raw -Encoding utf8 $PromptFile
$limitPattern = 'usage limit|rate limit|hit your .*limit|429|Too Many Requests|try again (in|at)'
$failures = 0
$noProgress = 0

Write-Log "開始。repo=$RepoDir prompt=$PromptFile 記錄檔=$logFile"
Set-KeepAwake $true
try {
    for ($run = 1; $run -le $MaxRuns; $run++) {
        $state = Get-State
        if ($state -eq "全部完成") { Write-Log "進度表已標示全部完成，結束。"; exit 0 }
        if ($state -like "需要擁有者*") { Write-Log "停止：$state"; exit 2 }

        $usage = Get-Usage
        if ($usage) {
            Write-Log ("額度：5 小時 {0}%（{1:MM/dd HH:mm} 重置），本週 {2}%（{3:MM/dd HH:mm} 重置）" -f $usage.Primary, $usage.PrimaryReset, $usage.Weekly, $usage.WeeklyReset)
            if ($usage.Weekly -ge $WeeklyStop) { Write-Log "停止：本週額度已用 $($usage.Weekly)%，於 $($usage.WeeklyReset) 重置後再執行本腳本。"; exit 3 }
            if ($usage.Primary -ge $Threshold -and $usage.PrimaryReset -gt (Get-Date)) {
                Wait-Until $usage.PrimaryReset "5 小時額度已用 $($usage.Primary)%"
            }
        }

        $headBefore = (git -C $RepoDir rev-parse HEAD).Trim()
        $progressBefore = Get-Content -Raw -Encoding utf8 (Join-Path $RepoDir $ProgressFile)
        Write-Log "第 $run 次執行 codex（目前狀態：$state）"
        $output = $prompt | & $CodexCommand @codexArgs 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $logFile -Append
        $exitCode = $LASTEXITCODE
        $headAfter = (git -C $RepoDir rev-parse HEAD).Trim()
        $progressAfter = Get-Content -Raw -Encoding utf8 (Join-Path $RepoDir $ProgressFile)
        $progressed = ($headAfter -ne $headBefore) -or ($progressAfter -ne $progressBefore)
        Write-Log "第 $run 次結束：結束代碼 $exitCode，HEAD $($headBefore.Substring(0,7)) → $($headAfter.Substring(0,7))"

        $hitLimit = ($output -join "`n") -match $limitPattern
        $usage = Get-Usage
        if ($usage -and $usage.Primary -ge 99) { $hitLimit = $true }
        if ($hitLimit) {
            $failures = 0
            if ($usage -and $usage.PrimaryReset -gt (Get-Date)) { Wait-Until $usage.PrimaryReset "額度用盡" }
            else { Wait-Until (Get-Date).AddMinutes($FallbackWaitMinutes) "額度用盡（讀不到重置時間）" }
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
