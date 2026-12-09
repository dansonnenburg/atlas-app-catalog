#requires -Version 5.1
<#
.SYNOPSIS
    Build Atlas App Catalog (Avalonia, self-contained win-x64) and produce the installer MSI.

.DESCRIPTION
    Publishes Atlas.exe plus the bundled Atlas.Deploy.exe into .\publish-atlas, then packs both into
    out\Atlas-<Version>.msi with the WiX 5 CLI. The deploy tool ships in the same payload so the
    installed catalog can invoke it (close-apps / defer install UX); a missing deploy exe just falls
    back to driving the package manager directly.

    Requires the .NET 8 SDK and the WiX 5 CLI:
        dotnet tool install --global wix --version 5.0.2

    WiX 6/7 refuse to build without the paid OSMF EULA (WIX7015), so pin to 5.

.EXAMPLE
    .\scripts\package-atlas.ps1 -Version 1.5.0

.NOTES
    ASCII-only by convention. Version drives the MSI upgrade; always bump it.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $AppName      = 'Atlas',
    [string] $Executable   = 'Atlas.exe',
    [string] $Csproj       = 'src\Atlas\Atlas.csproj',
    [string] $DeployCsproj = 'src\Atlas.Deploy\Atlas.Deploy.csproj',
    [string] $Wxs          = 'packaging\Atlas.wxs'
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

$publishDir = Join-Path $repo 'publish-atlas'
$outDir     = Join-Path $repo 'out'
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# BUILD - one self-contained single-file win-x64 publish of the catalog. Atlas multi-targets
# (net8.0 for macOS/Linux, net8.0-windows for the toast APIs), so the Windows MSI pins the
# Windows TFM explicitly - a bare publish on a multi-TFM project errors.
$winTfm = 'net8.0-windows10.0.17763.0'
dotnet publish $Csproj -c Release -f $winTfm -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:Version=$Version -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

$exe = Join-Path $publishDir $Executable
if (-not (Test-Path $exe)) { throw "Published payload is missing $Executable at $exe" }

# Bundle the Atlas Deploy tool into the same payload.
dotnet publish $DeployCsproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:Version=$Version -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (Atlas.Deploy) failed (exit $LASTEXITCODE)" }

# MSI - -arch x64 is REQUIRED (install path + HKLM key must not land under WOW6432Node).
$msi = Join-Path $outDir "$AppName-$Version.msi"
wix build $Wxs -arch x64 -d Version=$Version -d PublishDir=$publishDir -bindpath $publishDir -o $msi
if ($LASTEXITCODE -ne 0) { throw "wix build failed (exit $LASTEXITCODE)" }
if (-not (Test-Path $msi)) { throw "Installer was not produced: $msi" }

Write-Host "Built $msi"
exit 0
