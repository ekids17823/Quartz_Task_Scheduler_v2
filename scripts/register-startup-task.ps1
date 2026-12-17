[CmdletBinding()]
param(
    [string]$ExePath,
    [string]$UserId = "$env:USERDOMAIN\$env:USERNAME",
    [string]$TaskName = "",
    [switch]$MigrateLegacy,
    [string]$MigrateLegacyTaskName = "",
    [switch]$Force,
    [string]$ResultPath = ""
)

$ErrorActionPreference = "Stop"

# 結果輸出：UI 以隱藏視窗執行本腳本時，透過 -ResultPath 檔案把訊息帶回 UI 顯示。
function Write-Result([string]$Message) {
    Write-Output $Message
    if (-not [string]::IsNullOrWhiteSpace($ResultPath)) {
        try { [IO.File]::AppendAllText($ResultPath, "$Message`r`n", (New-Object Text.UTF8Encoding($false))) } catch { }
    }
}

# 失敗：寫出原因並以指定結束代碼結束（不用 Write-Error，避免 Stop 模式下提前以代碼 1 結束）。
function Stop-WithResult([string]$Message, [int]$Code = 1) {
    Write-Result $Message
    [Console]::Error.WriteLine($Message)
    exit $Code
}

trap {
    Stop-WithResult "執行失敗：$($_.Exception.Message)" 1
}

# 依執行檔路徑推導工作名稱：QuartzTaskSchedulerApi_<實例名稱>，不加雜湊。
# 實例名稱 = 從 exe 所在目錄往上找到的第一個非泛用資料夾名稱（略過 api、publish、bin、Debug…）。
# 規則必須與 Scheduler.Core\Helpers\StartupTaskNameHelper.BuildTaskName 一致。
function Get-StartupTaskName([string]$Path) {
    $prefix = "QuartzTaskSchedulerApi_"
    $generic = @('api', 'scheduler.api', 'ui', 'scheduler.ui', 'bin', 'debug', 'release', 'publish',
        'win-x64', 'win-x86', 'win-arm64', 'net8.0', 'net8.0-windows', 'net9.0', 'net9.0-windows',
        'net10.0', 'net10.0-windows')
    $immediateDir = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Path))
    $label = [IO.Path]::GetFileName($immediateDir)
    $current = $immediateDir
    while (-not [string]::IsNullOrWhiteSpace($current)) {
        $folder = [IO.Path]::GetFileName($current)
        if ([string]::IsNullOrWhiteSpace($folder)) { break }
        if ($generic -notcontains $folder.ToLowerInvariant()) { $label = $folder; break }
        $current = [IO.Path]::GetDirectoryName($current)
    }
    if ([string]::IsNullOrWhiteSpace($label)) { $label = "App" }
    $sanitized = -join ($label.ToCharArray() | ForEach-Object {
        if ([char]::IsWhiteSpace($_) -or '\/:*?"<>|'.Contains($_)) { '_' } else { $_ }
    })
    $max = 200 - $prefix.Length
    if ($sanitized.Length -gt $max) {
        $sanitized = $sanitized.Substring(0, $max)
        if ([char]::IsHighSurrogate($sanitized[$sanitized.Length - 1])) { $sanitized = $sanitized.Substring(0, $max - 1) }
    }
    return "$prefix$sanitized"
}

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Stop-WithResult "請以系統管理員身分執行 PowerShell 後再註冊工作排程。" 1
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidates = @(
        (Join-Path $repoRoot "Scheduler.Api\Scheduler.Api.exe"),
        (Join-Path $repoRoot "Scheduler.Api\bin\Release\net8.0-windows\win-x64\publish\Scheduler.Api.exe"),
        (Join-Path $repoRoot "Scheduler.Api\bin\Release\net8.0-windows\Scheduler.Api.exe"),
        (Join-Path $repoRoot "Scheduler.Api\bin\Debug\net8.0-windows\Scheduler.Api.exe")
    )
    $ExePath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path $ExePath)) {
    Stop-WithResult "找不到 Scheduler.Api.exe，請使用 -ExePath 指定完整執行檔路徑。" 1
}

$resolvedExePath = (Resolve-Path $ExePath).Path
$workingDirectory = Split-Path -Parent $resolvedExePath
if ([string]::IsNullOrWhiteSpace($TaskName)) {
    $TaskName = Get-StartupTaskName $resolvedExePath
}

# 撞名保護：同名工作已指向另一個仍存在的 Scheduler.Api.exe 時拒絕覆蓋（其他實例）。
# 原執行檔已不存在（搬移或升級）時視為舊設定，允許更新；-Force 可強制覆蓋。
$existing = Get-ScheduledTask -TaskPath '\' -TaskName ([WildcardPattern]::Escape($TaskName)) -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -eq $TaskName }
if ($null -ne $existing -and -not $Force) {
    $existingActions = @($existing.Actions)
    if ($existingActions.Count -ge 1 -and $existingActions[0].Execute) {
        $existingExe = [IO.Path]::GetFullPath($existingActions[0].Execute.Trim('"'))
        if ($existingExe -ne $resolvedExePath -and (Test-Path -LiteralPath $existingExe)) {
            Stop-WithResult "工作名稱「$TaskName」已被另一個實例使用：$existingExe。請將實例資料夾改成不同名稱，或以 -TaskName 指定其他名稱。" 2
        }
    }
}

$action = New-ScheduledTaskAction -Execute $resolvedExePath -WorkingDirectory $workingDirectory

# 觸發程序 1：使用者登入時立即啟動 API。
$triggerLogon = New-ScheduledTaskTrigger -AtLogOn -User $UserId

# 觸發程序 2：自註冊當下起每 5 分鐘無限期重複，不需重新登入即生效；API 已在執行時由 IgnoreNew 略過，結束後下一輪重新拉起。
$triggerKeepAlive = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)
if ($null -ne $triggerKeepAlive.Repetition) {
    $triggerKeepAlive.Repetition.StopAtDurationEnd = $false
}

$principal = New-ScheduledTaskPrincipal -UserId $UserId -LogonType Interactive

$settings = New-ScheduledTaskSettingsSet `
    -MultipleInstances IgnoreNew `
    -StartWhenAvailable `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -RestartInterval (New-TimeSpan -Minutes 1) `
    -RestartCount 3

Register-ScheduledTask `
    -TaskName $TaskName `
    -TaskPath '\' `
    -Action $action `
    -Trigger @($triggerLogon, $triggerKeepAlive) `
    -Principal $principal `
    -Settings $settings `
    -Force | Out-Null

if ($MigrateLegacy -and $TaskName -ne 'QuartzTaskSchedulerApi') {
    & (Join-Path $PSScriptRoot 'unregister-startup-task.ps1') -TaskName 'QuartzTaskSchedulerApi' -ExpectedExePath $resolvedExePath -ResultPath $ResultPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not [string]::IsNullOrWhiteSpace($MigrateLegacyTaskName) -and $MigrateLegacyTaskName -ne $TaskName) {
    & (Join-Path $PSScriptRoot 'unregister-startup-task.ps1') -TaskName $MigrateLegacyTaskName -ExpectedExePath $resolvedExePath -ResultPath $ResultPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$taskInfo = Get-ScheduledTaskInfo -TaskName $TaskName -TaskPath '\' -ErrorAction SilentlyContinue
$nextRunDisplay = if ($null -ne $taskInfo -and $null -ne $taskInfo.NextRunTime) { $taskInfo.NextRunTime.ToString("yyyy/MM/dd HH:mm:ss") } else { "（尚未排定）" }
Write-Result "已註冊工作排程「$TaskName」（登入時＋每 5 分鐘巡檢），執行程式：$resolvedExePath，執行身分：$UserId，下次巡檢：$nextRunDisplay"
exit 0
