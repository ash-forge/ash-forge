# Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial
#
# Ash Forge Orchestrator Windows x64 1-Line Installer
# Usage:
#   irm https://raw.githubusercontent.com/ash-forge/ash-forge/main/scripts/install.ps1 | iex

param(
  [string]$Version = "latest",
  [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\Ash Forge"),
  [switch]$NoPath,
  [switch]$NoShortcuts,
  [switch]$DesktopShortcut,
  [switch]$Uninstall
)

$ErrorActionPreference = "Stop"
$Repo = "ash-forge/ash-forge"
$StartMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Ash Forge"

function Remove-FromUserPath([string]$Dir) {
  $cur = [Environment]::GetEnvironmentVariable("Path", "User")
  if ([string]::IsNullOrWhiteSpace($cur)) { return }
  $parts = $cur.Split(';', [StringSplitOptions]::RemoveEmptyEntries) | Where-Object { $_.TrimEnd('\') -ine $Dir.TrimEnd('\') }
  [Environment]::SetEnvironmentVariable("Path", ($parts -join ';'), "User")
}

function Add-ToUserPath([string]$Dir) {
  $cur = [Environment]::GetEnvironmentVariable("Path", "User")
  $parts = if ([string]::IsNullOrWhiteSpace($cur)) { @() } else { $cur.Split(';', [StringSplitOptions]::RemoveEmptyEntries) }
  if ($parts | Where-Object { $_.TrimEnd('\') -ieq $Dir.TrimEnd('\') }) { return }
  [Environment]::SetEnvironmentVariable("Path", (($parts + $Dir) -join ';'), "User")
}

if ($Uninstall) {
  Remove-FromUserPath $InstallDir
  if (Test-Path $StartMenuDir) { Remove-Item $StartMenuDir -Recurse -Force }
  if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
  Write-Host "[Ash Forge] Uninstalled cleanly (managed studios under %LOCALAPPDATA%\AshForge were preserved)."
  exit 0
}

if ($Version -eq "latest") {
  $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repo/releases/latest" -Headers @{ "User-Agent" = "Ash-Forge-Installer" }
  $Version = $rel.tag_name
  if ([string]::IsNullOrWhiteSpace($Version)) { throw "Could not resolve latest release tag." }
}

$Asset = "AshForge-$Version-win-x64.zip"
$BaseUrl = "https://github.com/$Repo/releases/download/$Version"
$TmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("ashforge_install_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $TmpDir -Force | Out-Null

try {
  $ZipPath = Join-Path $TmpDir $Asset
  $SumsPath = Join-Path $TmpDir "SHA256SUMS.txt"

  Write-Host "[Ash Forge] Downloading $Asset and SHA256SUMS.txt..."
  Invoke-WebRequest -Uri "$BaseUrl/$Asset" -OutFile $ZipPath -UseBasicParsing
  Invoke-WebRequest -Uri "$BaseUrl/SHA256SUMS.txt" -OutFile $SumsPath -UseBasicParsing

  $expectedLine = (Get-Content $SumsPath) | Where-Object { $_ -match "\s+$([Regex]::Escape($Asset))$" } | Select-Object -First 1
  if (-not $expectedLine) { throw "Checksum entry for $Asset not found in SHA256SUMS.txt." }
  $expectedHash = ($expectedLine.Trim() -split '\s+')[0].ToLowerInvariant()
  $actualHash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($actualHash -ne $expectedHash) { throw "SHA-256 mismatch for $Asset!" }

  New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
  Expand-Archive -Path $ZipPath -DestinationPath $InstallDir -Force
  if (-not $NoPath) { Add-ToUserPath $InstallDir }

  if (-not $NoShortcuts) {
    New-Item -ItemType Directory -Path $StartMenuDir -Force | Out-Null
    $wsh = New-Object -ComObject WScript.Shell
    $sc1 = $wsh.CreateShortcut((Join-Path $StartMenuDir "Ash Forge.lnk"))
    $sc1.TargetPath = Join-Path $InstallDir "AshForge.exe"
    $sc1.WorkingDirectory = $InstallDir
    $sc1.Description = "Ash Forge Sovereign AI Creation Studio Orchestrator"
    $sc1.Save()

    if ($DesktopShortcut) {
      $scD = $wsh.CreateShortcut((Join-Path ([Environment]::GetFolderPath("Desktop")) "Ash Forge.lnk"))
      $scD.TargetPath = Join-Path $InstallDir "AshForge.exe"
      $scD.WorkingDirectory = $InstallDir
      $scD.Save()
    }
  }

  Write-Host "[Ash Forge] Installed! Launch 'Ash Forge' from the Start Menu or run: ash-forge check-updates"
}
finally {
  Remove-Item $TmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
