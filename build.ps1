param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\FileSwapper\FileSwapper.csproj'
$destination = Join-Path $PSScriptRoot 'dist\win-x64'
if ($FrameworkDependent) {
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $destination
} else {
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $destination
}
if ($LASTEXITCODE -ne 0) { throw 'Сборка не завершена.' }
Write-Host "Готово: $destination"
