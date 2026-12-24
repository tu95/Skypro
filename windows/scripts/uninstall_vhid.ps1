#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Safely uninstalls Skypro's Windows Kernel Virtual HID driver artifacts.
.DESCRIPTION
    Strict "No False Kills" compliance:
      - Reads %ProgramData%\Skypro\install-manifest.json.
      - ONLY uninstalls Interception if Skypro originally installed it
        (preExistingInterception == false). Never breaks a user's existing driver.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$SkyproProgramData = Join-Path $env:ProgramData "Skypro"
$ManifestPath = Join-Path $SkyproProgramData "install-manifest.json"
$InstallDir = Join-Path $env:ProgramFiles "Skypro\driver"

# Stop Skypro bridge process if running
Get-Process -Name "SkyproHIDBridge" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

$preExisting = $true
if (Test-Path $ManifestPath) {
    $manifest = Get-Content -Path $ManifestPath -Raw | ConvertFrom-Json
    $preExisting = [bool]$manifest.preExistingInterception
    if ($manifest.installDir) {
        $InstallDir = [string]$manifest.installDir
    }
}

$installer = Join-Path $InstallDir "install-interception.exe"
if (-not $preExisting -and (Test-Path $installer)) {
    Write-Host "Removing Interception driver installed by Skypro..."
    & $installer /uninstall
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "install-interception.exe /uninstall exited with code $LASTEXITCODE"
    }
} elseif ($preExisting) {
    Write-Host "Pre-existing Interception installation detected; preserving driver."
}

# Remove Skypro driver directory and manifest
if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
}
if (Test-Path $ManifestPath) {
    Remove-Item -Path $ManifestPath -Force -ErrorAction SilentlyContinue
}

# Clean up Skypro HKCU registry keys
if (Test-Path "HKCU:\Software\Skypro") {
    Remove-Item -Path "HKCU:\Software\Skypro" -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Skypro Windows cleanup complete. Reboot if the kernel filter driver was uninstalled."
