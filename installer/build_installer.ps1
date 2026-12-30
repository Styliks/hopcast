# HopCast - Copyright (C) 2026 Bogdan Tanas
# SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
# Builds the HopCast installer.
# Run in PowerShell, from this folder:   powershell -ExecutionPolicy Bypass -File build_installer.ps1
$ErrorActionPreference = "Stop"
$here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$app     = Join-Path $here "..\HopCast"
$native  = Join-Path $app "native"
$publish = Join-Path $here "publish"

if (-not (Test-Path (Join-Path $native "hc_engine.dll"))) {
    Write-Host "The engine has not been built yet. In MSYS2 UCRT64 run:  bash build_all.sh  (from the main hopcast folder), then try again."
    exit 1
}

$version = ([xml](Get-Content (Join-Path $app "HopCast.csproj"))).Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
Write-Host "Publishing HopCast $version (this includes the .NET runtime, so the installer needs nothing else installed)..."
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $app "HopCast.csproj") -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# the engine, the AirPlay receiver and their libraries
Copy-Item (Join-Path $native "*") $publish -Recurse -Force

$candidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Host "Inno Setup (the free tool that makes installers) was not found."
    Write-Host "Install it with:   winget install JRSoftware.InnoSetup   and run this script again."
    exit 1
}
& $iscc "/DAppVersion=$version" (Join-Path $here "HopCast.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
Write-Host ""
Write-Host "Done: $(Join-Path $here "Output\HopCast-Setup-$version.exe")"
