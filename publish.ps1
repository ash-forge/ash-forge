#!/usr/bin/env pwsh
# Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

param(
    [string]$Version = "1.2.0",
    [string]$OutDir = "$PSScriptRoot\dist",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$winDir = Join-Path $OutDir "win-x64"
$linDir = Join-Path $OutDir "linux-x64"

if (Test-Path $winDir) { Remove-Item -Recurse -Force $winDir }
if (Test-Path $linDir) { Remove-Item -Recurse -Force $linDir }
New-Item -ItemType Directory -Force -Path $winDir, $linDir | Out-Null

Write-Host "[ash-forge-publish] Publishing AshForge.Core CLI + Web Hub (win-x64)..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\AshForge.Core\AshForge.Core.csproj" -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -o $winDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[ash-forge-publish] Publishing AshForge.App WPF Desktop Hub (win-x64)..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\AshForge.App\AshForge.App.csproj" -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -o $winDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[ash-forge-publish] Publishing AshForge.Core CLI + Web Hub (linux-x64)..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\AshForge.Core\AshForge.Core.csproj" -c Release -r linux-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    -o $linDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($d in @($winDir, $linDir)) {
    Get-ChildItem $d -Include "*.pdb","*.deps.json","*.runtimeconfig.json" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
    foreach ($doc in @("catalog.json", "guides.json", "ROADMAP.md", "README.md", "LICENSE", "NOTICE", "COMMERCIAL_LICENSE.md", "RESELL_COMMERCIAL_LICENSE.md", "SECURITY.md")) {
        $src = Join-Path $PSScriptRoot $doc
        if (Test-Path $src) { Copy-Item $src $d -Force }
    }
}

$winZip = Join-Path $OutDir "AshForge-v$Version-win-x64.zip"
$linZip = Join-Path $OutDir "AshForge-v$Version-linux-x64.zip"
if (Test-Path $winZip) { Remove-Item -Force $winZip }
if (Test-Path $linZip) { Remove-Item -Force $linZip }

Compress-Archive -Path "$winDir\*" -DestinationPath $winZip -CompressionLevel Optimal
Compress-Archive -Path "$linDir\*" -DestinationPath $linZip -CompressionLevel Optimal

$assets = [System.Collections.Generic.List[string]]::new()
$iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if (-not $SkipInstaller -and (Test-Path $iscc)) {
    Write-Host "[ash-forge-publish] Compiling Inno Setup Windows Installer..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "installer\build-installer-license.ps1")
    & $iscc "/DAppVersion=$Version" "/DStageDir=$winDir" "/DOutDir=$OutDir" (Join-Path $PSScriptRoot "installer\AshForge.iss")
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $setupExe = Join-Path $OutDir "AshForge-Setup-v$Version-win-x64.exe"
    if (Test-Path $setupExe) { $assets.Add($setupExe) }
}

$assets.Add($winZip)
$assets.Add($linZip)

$sumLines = $assets | ForEach-Object {
    $h = (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $(Split-Path $_ -Leaf)"
}
$sumPath = Join-Path $OutDir "SHA256SUMS.txt"
$sumLines | Set-Content -Path $sumPath -Encoding ASCII

Write-Host "[ash-forge-publish] Published Ash Forge v$Version -> $OutDir" -ForegroundColor Green
Get-Content $sumPath
