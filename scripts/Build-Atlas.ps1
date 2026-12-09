#Requires -Version 5.1
<#
.SYNOPSIS
    Publish Atlas App Catalog as a single, self-contained win-x64 Atlas.exe, and bundle the Atlas
    Deploy tool beside it (so Atlas can launch it for the close-apps/defer install UX).
    Output goes to artifacts\Atlas\ at the repo root.
#>
$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\Atlas\Atlas.csproj"
$outputDir = Join-Path $repoRoot "artifacts\Atlas"

Write-Host "Publishing Atlas App Catalog (self-contained, single file, win-x64)..." -ForegroundColor Cyan
dotnet publish $projectPath -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -o $outputDir
if ($LASTEXITCODE -ne 0) { Write-Host "Publish failed." -ForegroundColor Red; exit $LASTEXITCODE }

$exePath = Join-Path $outputDir "Atlas.exe"
if (-not (Test-Path $exePath)) { Write-Host "Atlas.exe not found at $exePath" -ForegroundColor Red; exit 1 }
$sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 1)
Write-Host "Done: $exePath ($sizeMb MB)" -ForegroundColor Green

# Bundle the Atlas Deploy tool beside Atlas.exe so DeployToolLauncher finds it.
Write-Host "Building the Atlas Deploy tool to bundle alongside..." -ForegroundColor Cyan
& (Join-Path $PSScriptRoot "Build-Atlas.Deploy.ps1")
$deployExe = Join-Path $repoRoot "artifacts\Deploy\Atlas.Deploy.exe"
if (Test-Path $deployExe) {
    Copy-Item -Path $deployExe -Destination $outputDir -Force
    Write-Host "Bundled Atlas.Deploy.exe into $outputDir" -ForegroundColor Green
} else {
    Write-Host "Atlas.Deploy.exe not found - Atlas will fall back to direct winget." -ForegroundColor Yellow
}
