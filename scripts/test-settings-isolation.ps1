$ErrorActionPreference = 'Stop'
$settings = Join-Path $env:LOCALAPPDATA 'QuartzTaskScheduler/ui-settings.json'
function Get-SettingsHash {
    if (Test-Path -LiteralPath $settings) { return (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash }
    return 'absent'
}
$before = Get-SettingsHash
dotnet test (Join-Path $PSScriptRoot '../QuartzTaskScheduler.slnx') -v minimal
$result = $LASTEXITCODE
$after = Get-SettingsHash
Write-Host "ui-settings.json SHA256 $before -> $after"
if ($before -ne $after) { throw 'b7_SettingsIsolated: user settings changed during the full test run' }
exit $result
