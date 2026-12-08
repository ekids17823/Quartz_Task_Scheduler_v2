[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$DbPath,

    [int]$JobCount = 100,

    [int]$Days = 30,

    [int]$RunsPerJobPerDay = 288,

    [double]$OutputRatio = 0.1,

    [int]$OutputKB = 16,

    [bool]$PausedTriggers = $true
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($DbPath)) {
    throw "必須指定 -DbPath 資料庫副本路徑。"
}

$projectPath = Join-Path $PSScriptRoot "..\tools\StressSeeder\StressSeeder.csproj"
if (-not (Test-Path $projectPath)) {
    throw "找不到壓力測試工具專案：$projectPath"
}

& dotnet run --project $projectPath -- `
    --db-path $DbPath `
    --job-count $JobCount `
    --days $Days `
    --runs-per-job-per-day $RunsPerJobPerDay `
    --output-ratio $OutputRatio `
    --output-kb $OutputKB `
    --paused-triggers $PausedTriggers

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
