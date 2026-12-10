$ErrorActionPreference = "Stop"

Write-Host "======================================================================"
Write-Host "            AV TOOLS - AV SNAP REVIT ADD-IN UNINSTALLER"
Write-Host "======================================================================"
Write-Host ""

$RoamingAddinsRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins"
$ProgramDataAddinsRoot = Join-Path $env:ProgramData "Autodesk\Revit\Addins"
$PyRevitExtRoot = Join-Path $env:APPDATA "pyRevit\Extensions"
$InstallCoreDir = Join-Path $RoamingAddinsRoot "AVTools\AVSnap"

foreach ($root in @($RoamingAddinsRoot, $ProgramDataAddinsRoot)) {
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem -Path $root -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        $manifest = Join-Path $_.FullName "AVTools_Snap.addin"
        if (Test-Path $manifest) {
            Remove-Item -Path $manifest -Force -ErrorAction SilentlyContinue
            Write-Host "  - Removed $manifest"
        }
        foreach ($legacyPattern in @("AVSnap*.addin", "AV_Snap*.addin", "AV-Snap*.addin")) {
            Get-ChildItem -Path $_.FullName -Filter $legacyPattern -File -ErrorAction SilentlyContinue | ForEach-Object {
                if ($_.Name -notlike "AVTools*") {
                    Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
                    Write-Host "  - Removed legacy manifest $($_.FullName)"
                }
            }
        }
    }
}

foreach ($legacyExt in @("AV Snap.extension", "AVSnap.extension", "AV_Snap.extension", "AV-Snap.extension")) {
    $extPath = Join-Path $PyRevitExtRoot $legacyExt
    if (Test-Path $extPath) {
        Remove-Item -Path $extPath -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "  - Removed legacy extension $extPath"
    }
}

if (Test-Path $InstallCoreDir) {
    Remove-Item -Path $InstallCoreDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "  - Removed binaries directory $InstallCoreDir"
}

Write-Host ""
Write-Host "[SUCCESS] AV Snap has been uninstalled. All other AV Tools plugins (NX Xplode, AV Orch, etc.) were preserved."
