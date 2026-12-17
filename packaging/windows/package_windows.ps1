param(
    [string]$Version = "1.0.0",
    [switch]$SkipPyInstaller,
    [switch]$SkipInstallTest
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Resolve-Path (Join-Path $ScriptDir "..\..")
$DistAppDir = Join-Path $RepoRoot "dist\AV_Snap"
$ReleaseDir = Join-Path $RepoRoot "release"
$IssPath = Join-Path $ScriptDir "AV_Snap.iss"
$ReadmePath = Join-Path $ScriptDir "README-Windows.txt"

function Invoke-SmokeTest {
    param(
        [Parameter(Mandatory = $true)][string]$ExePath,
        [Parameter(Mandatory = $true)][string]$Label
    )

    if (-not (Test-Path $ExePath)) {
        throw "[$Label] Executable not found: $ExePath"
    }

    $shotPath = Join-Path $env:TEMP ("av-snap-smoke-" + [Guid]::NewGuid().ToString("N") + ".png")
    $prevQt = $env:QT_QPA_PLATFORM
    $prevHeadless = $env:AV_SNAP_HEADLESS
    $prevShot = $env:AV_SNAP_SCREENSHOT

    try {
        $env:QT_QPA_PLATFORM = "offscreen"
        $env:AV_SNAP_HEADLESS = "1"
        $env:AV_SNAP_SCREENSHOT = $shotPath

        Write-Host "  -> Running smoke test [$Label]: $ExePath --smoke-test"
        $proc = Start-Process -FilePath $ExePath -ArgumentList "--smoke-test" -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "[$Label] Smoke test exited with code $($proc.ExitCode)"
        }
        if (-not (Test-Path $shotPath)) {
            throw "[$Label] Smoke test exited 0 but did not produce expected screenshot: $shotPath"
        }
        $shotSize = (Get-Item $shotPath).Length
        if ($shotSize -lt 1024) {
            throw "[$Label] Smoke test screenshot is unexpectedly small ($shotSize bytes)."
        }
        Write-Host "  [OK] Smoke test [$Label] passed (ExitCode=0, screenshot=${shotSize} bytes)."
    } finally {
        Remove-Item -Path $shotPath -Force -ErrorAction SilentlyContinue
        $env:QT_QPA_PLATFORM = $prevQt
        $env:AV_SNAP_HEADLESS = $prevHeadless
        $env:AV_SNAP_SCREENSHOT = $prevShot
    }
}

function Find-InnoSetupCompiler {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    foreach ($candidate in @(
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )) {
        if (Test-Path $candidate) { return $candidate }
    }

    return $null
}

Write-Host "======================================================================"
Write-Host "           AV SNAP WINDOWS DESKTOP PACKAGING (v$Version)"
Write-Host "======================================================================"

Push-Location $RepoRoot
try {
    if (-not $SkipPyInstaller) {
        Write-Host "[1/5] Building standalone Windows desktop bundle via PyInstaller..."
        python -m PyInstaller --noconfirm AV_Snap.spec
        if ($LASTEXITCODE -ne 0) {
            throw "PyInstaller build failed with exit code $LASTEXITCODE"
        }
    }

    $BuiltExe = Join-Path $DistAppDir "AV_Snap.exe"
    Write-Host "[2/5] Smoke-testing packaged PyInstaller executable..."
    Invoke-SmokeTest -ExePath $BuiltExe -Label "PyInstaller Bundle"

    if (Test-Path $ReleaseDir) {
        Remove-Item -Path $ReleaseDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $ReleaseDir -Force | Out-Null

    Write-Host "[3/5] Creating portable Windows ZIP archive..."
    $PortableStage = Join-Path $env:TEMP ("av-snap-portable-" + [Guid]::NewGuid().ToString("N"))
    $PortableRoot = Join-Path $PortableStage "AV_Snap"
    New-Item -ItemType Directory -Path $PortableRoot -Force | Out-Null
    try {
        Copy-Item -Path (Join-Path $DistAppDir "*") -Destination $PortableRoot -Recurse -Force
        Copy-Item -Path $ReadmePath -Destination (Join-Path $PortableRoot "README-Windows.txt") -Force

        $PortableZip = Join-Path $ReleaseDir "AV-Snap-Windows-x64-Portable.zip"
        $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
        if ($sevenZip) {
            & $sevenZip.Source a -tzip -mx=5 $PortableZip $PortableRoot | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "7z failed with exit code $LASTEXITCODE" }
        } else {
            Compress-Archive -Path $PortableRoot -DestinationPath $PortableZip -CompressionLevel Optimal -Force
        }
        $zipMB = [Math]::Round((Get-Item $PortableZip).Length / 1MB, 2)
        Write-Host "  [OK] Created $PortableZip ($zipMB MB)"
    } finally {
        Remove-Item -Path $PortableStage -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "[4/5] Compiling Windows installer via Inno Setup..."
    $iscc = Find-InnoSetupCompiler
    if (-not $iscc) {
        $choco = Get-Command choco -ErrorAction SilentlyContinue
        if ($choco) {
            Write-Host "  -> Inno Setup not found; installing via Chocolatey..."
            choco install innosetup -y --no-progress | Out-Null
            $iscc = Find-InnoSetupCompiler
        }
    }
    if (-not $iscc) {
        throw "Inno Setup 6 (ISCC.exe) not found. Install Inno Setup 6 to build AV-Snap-Windows-x64-Setup.exe."
    }

    & $iscc "/DMyAppVersion=$Version" $IssPath
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe failed with exit code $LASTEXITCODE"
    }

    $SetupExe = Join-Path $ReleaseDir "AV-Snap-Windows-x64-Setup.exe"
    if (-not (Test-Path $SetupExe)) {
        throw "Expected installer was not generated: $SetupExe"
    }
    $setupMB = [Math]::Round((Get-Item $SetupExe).Length / 1MB, 2)
    Write-Host "  [OK] Created $SetupExe ($setupMB MB)"

    if (-not $SkipInstallTest) {
        Write-Host "[5/5] End-to-end silent install -> installed app smoke test -> silent uninstall..."
        $TestInstallDir = Join-Path $env:TEMP ("av-snap-install-test-" + [Guid]::NewGuid().ToString("N"))
        try {
            $installProc = Start-Process -FilePath $SetupExe `
                -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER", "/DIR=`"$TestInstallDir`"" `
                -Wait -PassThru
            if ($installProc.ExitCode -ne 0) {
                throw "Silent install failed with exit code $($installProc.ExitCode)"
            }

            $InstalledExe = Join-Path $TestInstallDir "AV_Snap.exe"
            Invoke-SmokeTest -ExePath $InstalledExe -Label "Installed Windows App"

            $Uninstaller = Join-Path $TestInstallDir "unins000.exe"
            if (-not (Test-Path $Uninstaller)) {
                throw "Expected uninstaller not found: $Uninstaller"
            }
            $uninstallProc = Start-Process -FilePath $Uninstaller `
                -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" `
                -Wait -PassThru
            if ($uninstallProc.ExitCode -ne 0) {
                throw "Silent uninstall failed with exit code $($uninstallProc.ExitCode)"
            }
            Start-Sleep -Seconds 2
            if (Test-Path $InstalledExe) {
                throw "AV_Snap.exe still exists after uninstall: $InstalledExe"
            }
            Write-Host "  [OK] Silent install, installed smoke test, and silent uninstall all succeeded."
        } finally {
            Remove-Item -Path $TestInstallDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # Generate SHA-256 checksums for release artifacts
    $ChecksumLines = @()
    foreach ($file in @($SetupExe, $PortableZip)) {
        $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $ChecksumLines += "$hash  $(Split-Path -Leaf $file)"
    }
    $ChecksumFile = Join-Path $ReleaseDir "SHA256SUMS.txt"
    Set-Content -Path $ChecksumFile -Value $ChecksumLines -Encoding ASCII
    Write-Host ""
    Write-Host "SHA-256 Checksums:"
    $ChecksumLines | ForEach-Object { Write-Host "  $_" }
    Write-Host ""
    Write-Host "[SUCCESS] AV Snap Windows Desktop v$Version packaged and verified."
} finally {
    Pop-Location
}
