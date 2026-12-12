[CmdletBinding()]
param(
    [string]$TaskName = "QuartzTaskSchedulerApi",
    [string]$ExpectedExePath
)

$ErrorActionPreference = "Stop"

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "請以系統管理員身分執行 PowerShell 後再移除工作排程。"
    exit 1
}

$existing = Get-ScheduledTask -TaskPath '\' -TaskName ([WildcardPattern]::Escape($TaskName)) -ErrorAction SilentlyContinue |
    Where-Object { $_.TaskName -eq $TaskName }
if ($null -eq $existing) {
    Write-Output "找不到工作排程「$TaskName」，無需移除。"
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
Write-Output "已移除工作排程「$TaskName」。"
exit 0
