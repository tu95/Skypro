#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs the Microsoft-signed Interception kernel filter driver for Skypro on Windows.
.DESCRIPTION
    Preserves Skypro's strict supply-chain and "No False Kills" guarantees:
      - Records whether Interception was pre-existing in %ProgramData%\Skypro\install-manifest.json
        so uninstall never removes a user's standalone installation.
      - Enforces pinned SHA-256 verification on any offline or downloaded archive.
      - Never disables Secure Boot or enables testsigning.
#>
param(
    [string]$LocalZipPath = "",
    # Populate with the verified SHA-256 digest of Interception.zip at release packaging time,
    # or pass -ExpectedSha256 explicitly on the command line. Refuses unverified archives.
    [string]$ExpectedSha256 = "",
    [string]$DownloadUrl = "https://github.com/oblitum/Interception/releases/download/v1.0.1/Interception.zip"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$SkyproProgramData = Join-Path $env:ProgramData "Skypro"
$ManifestPath = Join-Path $SkyproProgramData "install-manifest.json"
$InstallDir = Join-Path $env:ProgramFiles "Skypro\driver"

New-Item -ItemType Directory -Path $SkyproProgramData -Force | Out-Null
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null

# Detect pre-existing Interception installation before changing anything
$kbdSvc = Get-Service -Name "keyboard" -ErrorAction SilentlyContinue
$mouseSvc = Get-Service -Name "mouse" -ErrorAction SilentlyContinue
$preExisting = $false
if ($kbdSvc -and $mouseSvc) {
    $kbdImg = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\keyboard" -ErrorAction SilentlyContinue).ImagePath
    $mouseImg = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\mouse" -ErrorAction SilentlyContinue).ImagePath
    if (($kbdImg -match "keyboard\.sys") -and ($mouseImg -match "mouse\.sys")) {
        $preExisting = $true
    }
}

$zipToUse = $LocalZipPath
$tempZip = ""
$tempExtract = Join-Path $env:TEMP ("skypro-vhid-" + [Guid]::NewGuid().ToString("N"))

try {
    if ([string]::IsNullOrWhiteSpace($zipToUse)) {
        $tempZip = Join-Path $env:TEMP ("interception-" + [Guid]::NewGuid().ToString("N") + ".zip")
        Write-Host "Downloading signed Interception release..."
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $tempZip -UseBasicParsing
        $zipToUse = $tempZip
    }

    if (-not (Test-Path $zipToUse)) {
        throw "Driver archive not found: $zipToUse"
    }

    if ([string]::IsNullOrWhiteSpace($ExpectedSha256)) {
        throw "Refusing to install unverified archive: pass -ExpectedSha256 <64-hex-sha256> matching the official signed release."
    }

    $actualHash = (Get-FileHash -Path $zipToUse -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualHash -ne $ExpectedSha256.ToUpperInvariant()) {
        throw "SHA-256 verification failed! Expected=$ExpectedSha256 Actual=$actualHash. Aborting installation."
    }
    Write-Host "SHA-256 verified: $actualHash"

    Expand-Archive -Path $zipToUse -DestinationPath $tempExtract -Force

    $dll = Get-ChildItem -Path $tempExtract -Recurse -Filter "interception.dll" |
           Where-Object { $_.FullName -match "\\x64\\" } |
           Select-Object -First 1
    $installer = Get-ChildItem -Path $tempExtract -Recurse -Filter "install-interception.exe" |
                 Select-Object -First 1

    if (-not $dll -or -not $installer) {
        throw "Archive layout unexpected: missing x64 interception.dll or install-interception.exe"
    }

    Copy-Item -Path $dll.FullName -Destination (Join-Path $InstallDir "interception.dll") -Force
    Copy-Item -Path $installer.FullName -Destination (Join-Path $InstallDir "install-interception.exe") -Force

    $manifest = @{
        installedAtUtc = [DateTime]::UtcNow.ToString("o")
        preExistingInterception = $preExisting
        archiveSha256 = $actualHash
        installDir = $InstallDir
    }
    $manifest | ConvertTo-Json | Set-Content -Path $ManifestPath -Encoding UTF8

    if ($preExisting) {
        Write-Host "Detected pre-existing Interception driver; keeping it intact and only copying x64 interception.dll."
    } else {
        Write-Host "Installing signed Interception kernel filter driver..."
        & (Join-Path $InstallDir "install-interception.exe") /install
        if ($LASTEXITCODE -ne 0) {
            throw "install-interception.exe failed with exit code $LASTEXITCODE"
        }
        Write-Host "Installation complete. PLEASE REBOOT Windows so the kernel filter driver activates."
    }
}
finally {
    if ($tempZip -and (Test-Path $tempZip)) {
        Remove-Item -Path $tempZip -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $tempExtract) {
        Remove-Item -Path $tempExtract -Recurse -Force -ErrorAction SilentlyContinue
    }
}
