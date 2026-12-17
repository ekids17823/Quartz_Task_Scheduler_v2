[CmdletBinding()]
param(
    [string]$TaskName = "QuartzTaskSchedulerApi",
    [string]$ExpectedExePath,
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

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Stop-WithResult "請以系統管理員身分執行 PowerShell 後再移除工作排程。" 1
}

$existing = Get-ScheduledTask -TaskPath '\' -TaskName ([WildcardPattern]::Escape($TaskName)) -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -eq $TaskName }
if ($null -eq $existing) {
    Write-Result "找不到工作排程「$TaskName」，無需移除。"
    exit 0
}

if ($ExpectedExePath) {
    $actions = @($existing.Actions)
    if ($actions.Count -ne 1 -or -not $actions[0].Execute) { exit 0 }
    $actual = [IO.Path]::GetFullPath($actions[0].Execute.Trim('"'))
    $expected = [IO.Path]::GetFullPath($ExpectedExePath)
    if ($actual -ne $expected) { exit 0 }
}

Unregister-ScheduledTask -InputObject $existing -Confirm:$false
Write-Result "已移除工作排程「$TaskName」。"
exit 0
