<#
.SYNOPSIS
    PSD VPN Pro Windows Installer Script
    Supports Standard AppData installation and self-contained Portable Mode.

.DESCRIPTION
    Installs PSD VPN Pro (PSDVpnPro.exe) and shared assets (servers, blocklists, themes).
    Author: Prabhu Kannan (PSD Technologies) <prabhukannanmail@gmail.com>

.PARAMETER Portable
    Install in Portable Mode (creates doLocalConf.xml beside PSDVpnPro.exe and stores
    configuration, profiles, logs, blocklists, and themes in a local config\ folder).

.PARAMETER InstallDir
    Target installation directory. Defaults to "$env:LOCALAPPDATA\PSD Technologies\PSDVpnPro"
    for Standard Mode or ".\PSDVpnPro-Portable" for Portable Mode.

.PARAMETER CreateShortcut
    Creates a Start Menu shortcut (Standard Mode) or Desktop shortcut.

.PARAMETER Uninstall
    Removes the installed files from InstallDir (preserves AppData unless -PurgeData is set).

.PARAMETER PurgeData
    When used with -Uninstall, also removes AppData configuration under
    "$env:APPDATA\PSD Technologies\PSDVpnPro".
#>
[CmdletBinding()]
param(
    [switch]$Portable,
    [string]$InstallDir = "",
    [switch]$CreateShortcut,
    [switch]$Uninstall,
    [switch]$PurgeData
)

$ErrorActionPreference = "Stop"

$AppName = "PSD VPN Pro"
$Company = "PSD Technologies"
$ExeName = "PSDVpnPro.exe"
$ScriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptRoot "..\..")

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    if ($Portable) {
        $InstallDir = Join-Path (Get-Location).Path "PSDVpnPro-Portable"
    }
    else {
        $InstallDir = Join-Path $env:LOCALAPPDATA "$Company\PSDVpnPro"
    }
}

function Remove-Installation {
    param([string]$TargetDir, [bool]$Purge)

    Write-Host "Uninstalling $AppName from $TargetDir..."
    if (Test-Path $TargetDir) {
        Remove-Item -Path $TargetDir -Recurse -Force
        Write-Host "Removed installation directory: $TargetDir"
    }
    else {
        Write-Host "Installation directory not found: $TargetDir"
    }

    $StartMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$Company\$AppName.lnk"
    if (Test-Path $StartMenuShortcut) {
        Remove-Item -Path $StartMenuShortcut -Force
        Write-Host "Removed Start Menu shortcut."
    }

    if ($Purge) {
        $AppDataDir = Join-Path $env:APPDATA "$Company\PSDVpnPro"
        if (Test-Path $AppDataDir) {
            Remove-Item -Path $AppDataDir -Recurse -Force
            Write-Host "Purged AppData directory: $AppDataDir"
        }
    }
    Write-Host "Uninstall complete."
}

if ($Uninstall) {
    Remove-Installation -TargetDir $InstallDir -Purge:$PurgeData
    exit 0
}

# Locate source executable
$SourceExeCandidates = @(
    (Join-Path $ScriptRoot $ExeName),
    (Join-Path $RepoRoot "dist\$ExeName")
)
$SourceExe = $SourceExeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $SourceExe) {
    throw "Could not find $ExeName in '$ScriptRoot' or '$(Join-Path $RepoRoot 'dist')'."
}

# Locate shared assets
$SourceSharedCandidates = @(
    (Join-Path $ScriptRoot "shared"),
    (Join-Path $RepoRoot "shared")
)
$SourceShared = $SourceSharedCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

$SourceLicenseCandidates = @(
    (Join-Path $ScriptRoot "LICENSE"),
    (Join-Path $RepoRoot "LICENSE")
)
$SourceLicense = $SourceLicenseCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

Write-Host "Installing $AppName..."
Write-Host "  Mode       : $(if ($Portable) { 'Portable (doLocalConf.xml)' } else { 'Standard (AppData)' })"
Write-Host "  Target Dir : $InstallDir"

New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path $SourceExe -Destination (Join-Path $InstallDir $ExeName) -Force

if ($SourceLicense) {
    Copy-Item -Path $SourceLicense -Destination (Join-Path $InstallDir "LICENSE") -Force
}

if ($SourceShared) {
    $TargetShared = Join-Path $InstallDir "shared"
    New-Item -ItemType Directory -Path $TargetShared -Force | Out-Null
    Copy-Item -Path (Join-Path $SourceShared "*") -Destination $TargetShared -Recurse -Force
}

$MarkerPath = Join-Path $InstallDir "doLocalConf.xml"
if ($Portable) {
    $MarkerContent = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`r`n<PSDVpnProPortable enabled=`"true`" />`r`n"
    Set-Content -Path $MarkerPath -Value $MarkerContent -Encoding UTF8
    New-Item -ItemType Directory -Path (Join-Path $InstallDir "config") -Force | Out-Null
    Write-Host "  Created Portable Mode marker: $MarkerPath"
}
else {
    if (Test-Path $MarkerPath) {
        Remove-Item -Path $MarkerPath -Force
    }
    $AppDataDir = Join-Path $env:APPDATA "$Company\PSDVpnPro"
    New-Item -ItemType Directory -Path $AppDataDir -Force | Out-Null
    Write-Host "  Standard AppData directory: $AppDataDir"
}

if ($CreateShortcut) {
    $WshShell = New-Object -ComObject WScript.Shell
    if ($Portable) {
        $ShortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "$AppName (Portable).lnk"
    }
    else {
        $StartMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$Company"
        New-Item -ItemType Directory -Path $StartMenuFolder -Force | Out-Null
        $ShortcutPath = Join-Path $StartMenuFolder "$AppName.lnk"
    }
    $Shortcut = $WshShell.CreateShortcut($ShortcutPath)
    $Shortcut.TargetPath = Join-Path $InstallDir $ExeName
    $Shortcut.WorkingDirectory = $InstallDir
    if ($Portable) {
        $Shortcut.Arguments = "--portable"
    }
    $Shortcut.Description = "$AppName - Multi-Protocol Desktop VPN Client"
    $Shortcut.Save()
    Write-Host "  Created shortcut: $ShortcutPath"
}

Write-Host "Installation complete. Launch $(Join-Path $InstallDir $ExeName) to start $AppName."
