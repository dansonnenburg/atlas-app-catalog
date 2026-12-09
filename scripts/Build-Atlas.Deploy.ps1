#Requires -Version 5.1
<#
.SYNOPSIS
    Publish the Atlas Deploy tool as a single, self-contained win-x64 exe (Atlas.Deploy.exe).
    The native PSADT-style deployment runner Atlas launches for the close-apps/defer install UX.
    Output goes to artifacts\Deploy\ at the repo root.
#>
$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\Atlas.Deploy\Atlas.Deploy.csproj"
$outputDir = Join-Path $repoRoot "artifacts\Deploy"

Write-Host "Publishing Atlas Deploy (self-contained, single file, win-x64)..." -ForegroundColor Cyan
dotnet publish $projectPath -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -o $outputDir
if ($LASTEXITCODE -ne 0) { Write-Host "Publish failed." -ForegroundColor Red; exit $LASTEXITCODE }

$exePath = Join-Path $outputDir "Atlas.Deploy.exe"
if (-not (Test-Path $exePath)) { Write-Host "Atlas.Deploy.exe not found at $exePath" -ForegroundColor Red; exit 1 }
$sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 1)
Write-Host "Done: $exePath ($sizeMb MB)" -ForegroundColor Green
