<#
.SYNOPSIS
  透過 codex 內建的 app-server（account/rateLimitResetCredit/consume）使用即將到期的重置券。

.DESCRIPTION
  -Mode List   ：只列出目前用量與可用的重置券（不會使用）。
  -Mode Consume：使用「最早到期」的那張重置券；結果 reset / nothingToReset / noCredit / alreadyRedeemed 寫入記錄檔。
                 nothingToReset 代表目前沒有可重置的額度窗，重置券不會被扣。
  使用成功後會在 codex-loop 記錄資料夾建立 resume-now，讓正在等待的 run-codex-loop.ps1 立即繼續。
#>
[CmdletBinding()]
param(
    [ValidateSet("List", "Consume")]
    [string]$Mode = "List",
    [string]$LogDir = (Join-Path $env:LOCALAPPDATA "QuartzTaskScheduler\codex-loop"),
    [int]$TimeoutSeconds = 60,
    # 只使用在此時間（含）以前到期的重置券；找不到就不使用，避免誤用其他張
    [Nullable[datetime]]$ExpiringBefore,
    # 只顯示會使用哪一張，不實際使用
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$logFile = Join-Path $LogDir "reset-credit.log"
function Write-Log([string]$message) {
    $line = "[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $message
    Write-Host $line
    Add-Content -Path $logFile -Value $line -Encoding utf8
}

$codexJs = Join-Path $env:APPDATA "npm\node_modules\@openai\codex\bin\codex.js"
$node = (Get-Command node -ErrorAction SilentlyContinue).Source
if (-not $node) { $node = Join-Path $env:APPDATA "npm\node.exe" }

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $node
$psi.ArgumentList.Add($codexJs)
$psi.ArgumentList.Add("app-server")
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
$proc = [System.Diagnostics.Process]::Start($psi)
$proc.StandardInput.AutoFlush = $true
$errTask = $proc.StandardError.ReadToEndAsync()

$script:nextId = 0
function Invoke-Rpc([string]$method, $params) {
    $script:nextId++
    $id = $script:nextId
    $msg = @{ id = $id; method = $method }
    if ($null -ne $params) { $msg.params = $params }
    $proc.StandardInput.WriteLine(($msg | ConvertTo-Json -Depth 10 -Compress))
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $readTask = $proc.StandardOutput.ReadLineAsync()
        if (-not $readTask.Wait([TimeSpan]::FromSeconds([Math]::Max(1, ($deadline - (Get-Date)).TotalSeconds)))) { break }
        $line = $readTask.Result
        if ($null -eq $line) { break }
        try { $obj = $line | ConvertFrom-Json -Depth 20 } catch { continue }
        if ($obj.PSObject.Properties.Name -contains "id" -and $obj.id -eq $id) {
            if ($obj.PSObject.Properties.Name -contains "error" -and $obj.error) { throw "$method 失敗：$($obj.error | ConvertTo-Json -Depth 5 -Compress)" }
            return $obj.result
        }
    }
    throw "$method 逾時（$TimeoutSeconds 秒）"
}

function Format-Time($unix) {
    if ($null -eq $unix) { return "不會到期" }
    return [DateTimeOffset]::FromUnixTimeSeconds([long]$unix).LocalDateTime.ToString("yyyy/MM/dd HH:mm")
}

try {
    [void](Invoke-Rpc "initialize" @{ clientInfo = @{ name = "quartz-codex-reset"; version = "1.0" }; capabilities = @{ experimentalApi = $true } })
    $proc.StandardInput.WriteLine((@{ method = "initialized" } | ConvertTo-Json -Compress))

    $limits = Invoke-Rpc "account/rateLimits/read" @{}
    $rl = $limits.rateLimits
    if ($rl -and $rl.primary) {
        Write-Log ("用量：5 小時 {0}%（{1} 重置），本週 {2}%（{3} 重置）" -f $rl.primary.usedPercent, (Format-Time $rl.primary.resetsAt), $rl.secondary.usedPercent, (Format-Time $rl.secondary.resetsAt))
    }
    $summary = $limits.rateLimitResetCredits
    $credits = @()
    if ($summary) {
        Write-Log "可用重置券：$($summary.availableCount) 張"
        if ($summary.credits) {
            $credits = @($summary.credits | Where-Object { $_.status -eq "available" } |
                Sort-Object @{ Expression = { if ($null -eq $_.expiresAt) { [long]::MaxValue } else { [long]$_.expiresAt } } })
            foreach ($c in $credits) { Write-Log ("  - {0}｜到期 {1}｜{2}" -f $c.id, (Format-Time $c.expiresAt), $c.title) }
        }
    }
    else {
        Write-Log "回應中沒有重置券資訊。"
    }

    if ($Mode -eq "Consume") {
        if ($summary -and $summary.availableCount -eq 0) { Write-Log "沒有可用的重置券，不執行。"; exit 3 }
        $candidates = $credits
        if ($ExpiringBefore) {
            $limit = ([DateTimeOffset]$ExpiringBefore).ToUnixTimeSeconds()
            $candidates = @($credits | Where-Object { $null -ne $_.expiresAt -and [long]$_.expiresAt -le $limit })
            if ($candidates.Count -eq 0) { Write-Log "沒有在 $($ExpiringBefore.ToString('MM/dd HH:mm')) 前到期的重置券（可能已使用），不執行。"; exit 4 }
        }
        $target = $candidates | Select-Object -First 1
        if (-not $target -and $ExpiringBefore) { Write-Log "未取得重置券明細，無法確認到期時間，不執行。"; exit 4 }
        $params = @{ idempotencyKey = [guid]::NewGuid().ToString() }
        if ($target) { $params.creditId = $target.id; Write-Log "使用最早到期的重置券 $($target.id)（到期 $(Format-Time $target.expiresAt)）" }
        else { Write-Log "未取得重置券明細，交由伺服器選擇下一張。" }
        if ($DryRun) { Write-Log "DryRun：不實際使用。"; exit 0 }
        $result = Invoke-Rpc "account/rateLimitResetCredit/consume" $params
        Write-Log "結果：$($result.outcome)"
        if ($result.outcome -eq "reset" -or $result.outcome -eq "alreadyRedeemed") {
            New-Item -ItemType File -Force -Path (Join-Path $LogDir "resume-now") | Out-Null
            exit 0
        }
        if ($result.outcome -eq "nothingToReset") { exit 2 }
        exit 3
    }
    exit 0
}
catch {
    Write-Log "錯誤：$($_.Exception.Message)"
    exit 1
}
finally {
    try { $proc.StandardInput.Close() } catch {}
    if (-not $proc.WaitForExit(5000)) { try { $proc.Kill($true) } catch {} }
}
