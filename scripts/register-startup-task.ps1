[CmdletBinding()]
param(
    [string]$ExePath,
    [string]$UserId = "$env:USERDOMAIN\$env:USERNAME",
    [string]$TaskName = "QuartzTaskSchedulerApi",
    [switch]$MigrateLegacy
)

$ErrorActionPreference = "Stop"

$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "請以系統管理員身分執行 PowerShell 後再註冊工作排程。"
    exit 1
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
    Write-Error "找不到 Scheduler.Api.exe，請使用 -ExePath 指定完整執行檔路徑。"
    exit 1
}

$resolvedExePath = (Resolve-Path $ExePath).Path
$workingDirectory = Split-Path -Parent $resolvedExePath

$action = New-ScheduledTaskAction -Execute $resolvedExePath -WorkingDirectory $workingDirectory

$triggerLogon = New-ScheduledTaskTrigger -AtLogOn -User $UserId

$triggerKeepAlive = New-ScheduledTaskTrigger -AtLogOn -User $UserId
$triggerKeepAlive.Repetition = (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)).Repetition

$principal = New-ScheduledTaskPrincipal -UserId $UserId -LogonType Interactive

$settings = New-ScheduledTaskSettingsSet `
    -MultipleInstances IgnoreNew `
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
    & (Join-Path $PSScriptRoot 'unregister-startup-task.ps1') -TaskName 'QuartzTaskSchedulerApi' -ExpectedExePath $resolvedExePath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Output "已註冊工作排程「$TaskName」，執行程式：$resolvedExePath，執行身分：$UserId"
