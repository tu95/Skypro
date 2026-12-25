param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$Test
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$WinRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$DistDir = Join-Path $WinRoot "dist"
$TestBuildDir = Join-Path $WinRoot "build-tests"
if (Test-Path $DistDir) {
    Remove-Item -Path $DistDir -Recurse -Force
}
if (Test-Path $TestBuildDir) {
    Remove-Item -Path $TestBuildDir -Recurse -Force
}
New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

# Copy install/uninstall scripts into dist\scripts for one-click elevation
$DistScripts = Join-Path $DistDir "scripts"
New-Item -ItemType Directory -Path $DistScripts -Force | Out-Null
Copy-Item -Path (Join-Path $WinRoot "scripts\*.ps1") -Destination $DistScripts -Force

# Prefer dotnet 8+ SDK when available (e.g. GitHub Actions windows-latest).
# Fallback seamlessly to built-in .NET Framework 4.8 csc.exe (zero extra toolchain required).
$dotnetCmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
$hasDotnetSdk = $false
if ($dotnetCmd) {
    $sdks = & $dotnetCmd.Source --list-sdks 2>$null
    if ($LASTEXITCODE -eq 0 -and $sdks) {
        $hasDotnetSdk = $true
    }
}

if ($hasDotnetSdk) {
    Write-Host "Building Skypro for Windows with .NET SDK ($Configuration)..."
    & $dotnetCmd.Source build (Join-Path $WinRoot "Skypro.Windows.sln") -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $projects = @(
        @{ Path = "src\Skypro.App\bin\$Configuration\net8.0-windows\*"; Name = "Skypro.App" },
        @{ Path = "src\Skypro.Bridge\bin\$Configuration\net8.0-windows\*"; Name = "Skypro.Bridge" },
        @{ Path = "src\Skypro.Tester\bin\$Configuration\net8.0-windows\*"; Name = "Skypro.Tester" }
    )
    foreach ($p in $projects) {
        Copy-Item -Path (Join-Path $WinRoot $p.Path) -Destination $DistDir -Recurse -Force
    }

    if ($Test) {
        $testExe = Join-Path $WinRoot "tests\bin\$Configuration\net8.0-windows\Skypro.Tests.exe"
        Write-Host "Running Skypro.Tests..."
        & $testExe
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
} else {
    $csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) {
        throw "Neither .NET SDK nor .NET Framework 4.8 csc.exe was found."
    }

    Write-Host "Building Skypro for Windows with .NET Framework 4.8 csc.exe ($Configuration)..."
    $optFlags = @("/nologo", "/warn:4", "/warnaserror+", "/platform:x64")
    if ($Configuration -eq "Release") {
        $optFlags += "/optimize+"
    } else {
        $optFlags += "/debug+"
    }

    $coreOut = Join-Path $DistDir "Skypro.Core.dll"
    $coreSrc = @(Get-ChildItem -Path (Join-Path $WinRoot "src\Skypro.Core") -Recurse -Filter "*.cs" |
               ForEach-Object { $_.FullName })
    & $csc @optFlags /target:library /out:$coreOut `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        @coreSrc
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "  [OK] Skypro.Core.dll"

    $bridgeOut = Join-Path $DistDir "SkyproHIDBridge.exe"
    $bridgeSrc = @(Get-ChildItem -Path (Join-Path $WinRoot "src\Skypro.Bridge") -Recurse -Filter "*.cs" |
                 ForEach-Object { $_.FullName })
    & $csc @optFlags /target:exe /out:$bridgeOut /r:$coreOut `
        /r:System.dll /r:System.Core.dll `
        @bridgeSrc
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "  [OK] SkyproHIDBridge.exe"

    $testerOut = Join-Path $DistDir "SkyproTester.exe"
    $testerSrc = @(Get-ChildItem -Path (Join-Path $WinRoot "src\Skypro.Tester") -Recurse -Filter "*.cs" |
                 ForEach-Object { $_.FullName })
    & $csc @optFlags /target:winexe /out:$testerOut /r:$coreOut `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        @testerSrc
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "  [OK] SkyproTester.exe"

    $appOut = Join-Path $DistDir "Skypro.exe"
    $appSrc = @(Get-ChildItem -Path (Join-Path $WinRoot "src\Skypro.App") -Recurse -Filter "*.cs" |
              ForEach-Object { $_.FullName })
    & $csc @optFlags /target:winexe /out:$appOut /r:$coreOut `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        @appSrc
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "  [OK] Skypro.exe"

    if ($Test) {
        New-Item -ItemType Directory -Path $TestBuildDir -Force | Out-Null
        Copy-Item -Path $coreOut -Destination (Join-Path $TestBuildDir "Skypro.Core.dll") -Force
        $testOut = Join-Path $TestBuildDir "Skypro.Tests.exe"
        $testSrc = @(Get-ChildItem -Path (Join-Path $WinRoot "tests") -Recurse -Filter "*.cs" |
                   ForEach-Object { $_.FullName })
        & $csc @optFlags /target:exe /out:$testOut /r:$coreOut `
            /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
            @testSrc
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        Write-Host "  [OK] Skypro.Tests.exe (isolated in build-tests/)"
        Write-Host "Running Skypro.Tests..."
        & $testOut
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

Write-Host "Build completed successfully -> $DistDir"
