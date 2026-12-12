# 每次使用空白的 TEMP 子目錄，只比對本次測試主機建立的項目。
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('Quartz-C5-')
try {
    $before = @($root.GetDirectories()).Count
    dotnet test (Join-Path $PSScriptRoot '../QuartzTaskScheduler.slnx') --no-build -v minimal --environment "TMP=$($root.FullName)" --environment "TEMP=$($root.FullName)"
    $result = $LASTEXITCODE
    $after = @($root.GetDirectories())
    Write-Host "C-5 TEMP $before -> $($after.Count)"
    if ($after.Count -gt $before) {
        $after | ForEach-Object { Write-Host $_.Name }
        $root.GetFiles('*', [IO.SearchOption]::AllDirectories) | ForEach-Object { Write-Host $_.FullName }
        throw '測試主機留下暫存目錄'
    }
    if ($result -ne 0) { throw "dotnet test exit $result" }
}
finally {
    $root.Delete($true)
}
