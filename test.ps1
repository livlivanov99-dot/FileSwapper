$ErrorActionPreference = 'Stop'
$results = Join-Path $PSScriptRoot ('test-results\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
dotnet run --project (Join-Path $PSScriptRoot 'src\FileSwapper.Tests') -c Release -- $results
if ($LASTEXITCODE -ne 0) { throw 'Сетевые/файловые тесты не прошли.' }
dotnet run --project (Join-Path $PSScriptRoot 'src\FileSwapper.WindowsTests') -c Release -- (Join-Path $results 'windows-results.json')
if ($LASTEXITCODE -ne 0) { throw 'Windows-тесты не прошли.' }
$core = Get-Content (Join-Path $results 'results.json') -Raw | ConvertFrom-Json
$windows = Get-Content (Join-Path $results 'windows-results.json') -Raw | ConvertFrom-Json
Write-Host ('Все {0} проверок пройдены.' -f ($core.passed + $windows.passed))
