param(
    [int[]]$TargetYears = @()
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$DistRoot = Join-Path $ScriptDir "dist"
$ReleaseBinRoot = Join-Path $ScriptDir "src\AV.Snap.RevitAddin\bin\Release"

Write-Host "======================================================================"
Write-Host "              AV TOOLS - AV SNAP (REVIT 2024 - CURRENT)"
Write-Host "         Shared AV Tools Ribbon Installer (No pyRevit Required)"
Write-Host "======================================================================"
Write-Host ""

function Resolve-BinaryRoot {
    $required = @("net48", "net8.0-windows", "net10.0-windows")
    foreach ($candidate in @($DistRoot, $ReleaseBinRoot)) {
        $allFound = $true
        foreach ($tfm in $required) {
            if (-not (Test-Path (Join-Path $candidate "$tfm\AVTools_Snap.dll"))) {
                $allFound = $false
                break
            }
        }
        if ($allFound) { return $candidate }
    }
    return $null
}

$SourceBinRoot = Resolve-BinaryRoot
if (-not $SourceBinRoot) {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($dotnet) {
        Write-Host "[0/4] Compiled binaries not found yet — building AV Snap Revit add-in..."
        & (Join-Path $ScriptDir "build_revit_addin.ps1") -SkipTests
        $SourceBinRoot = Resolve-BinaryRoot
    }
}

if (-not $SourceBinRoot) {
    Write-Error "Could not locate compiled AVTools_Snap.dll binaries for net48, net8.0-windows, and net10.0-windows. Install .NET 8/10 SDK and run build_revit_addin.ps1 first."
    exit 1
}

$RoamingAddinsRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins"
$ProgramDataAddinsRoot = Join-Path $env:ProgramData "Autodesk\Revit\Addins"
$PyRevitExtRoot = Join-Path $env:APPDATA "pyRevit\Extensions"
$InstallCoreDir = Join-Path $RoamingAddinsRoot "AVTools\AVSnap"

# 1. Detect whether AV Tools (NX Xplode, AV Orch, etc.) is already installed
$ExistingAvTools = $false
if (Test-Path $RoamingAddinsRoot) {
    $otherManifests = Get-ChildItem -Path $RoamingAddinsRoot -Filter "AVTools*.addin" -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ine "AVTools_Snap.addin" }
    if ($otherManifests) { $ExistingAvTools = $true }
}
if (Test-Path (Join-Path $PyRevitExtRoot "AV Tools.extension\AV Tools.tab")) {
    $ExistingAvTools = $true
}

# 2. Clean up any legacy standalone "AV Snap" ribbon manifests / pyRevit extensions
Write-Host "[1/4] Checking for and removing any legacy standalone 'AV Snap' ribbon..."
$RemovedLegacy = @()
$LegacyManifestPatterns = @("AVSnap*.addin", "AV_Snap*.addin", "AV-Snap*.addin")

foreach ($root in @($RoamingAddinsRoot, $ProgramDataAddinsRoot)) {
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem -Path $root -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        foreach ($pattern in $LegacyManifestPatterns) {
            Get-ChildItem -Path $_.FullName -Filter $pattern -File -ErrorAction SilentlyContinue | ForEach-Object {
                if ($_.Name -notlike "AVTools*") {
                    try {
                        Remove-Item -Path $_.FullName -Force -ErrorAction Stop
                        $RemovedLegacy += $_.FullName
                        Write-Host "  - Removed legacy manifest: $($_.FullName)"
                    } catch {
                        Write-Warning "Could not remove legacy manifest $($_.FullName) (try running as Administrator): $($_.Exception.Message)"
                    }
                }
            }
        }
    }
}

foreach ($legacyExt in @("AV Snap.extension", "AVSnap.extension", "AV_Snap.extension", "AV-Snap.extension")) {
    $extPath = Join-Path $PyRevitExtRoot $legacyExt
    if (Test-Path $extPath) {
        Remove-Item -Path $extPath -Recurse -Force -ErrorAction SilentlyContinue
        $RemovedLegacy += $extPath
        Write-Host "  - Removed legacy pyRevit extension: $extPath"
    }
}

$LegacyTabInAvTools = Join-Path $PyRevitExtRoot "AV Tools.extension\AV Snap.tab"
if (Test-Path $LegacyTabInAvTools) {
    Remove-Item -Path $LegacyTabInAvTools -Recurse -Force -ErrorAction SilentlyContinue
    $RemovedLegacy += $LegacyTabInAvTools
    Write-Host "  - Removed legacy pyRevit tab: $LegacyTabInAvTools"
}

# 3. Copy multi-target binaries into %APPDATA%\Autodesk\Revit\Addins\AVTools\AVSnap\<tfm>
Write-Host "[2/4] Installing AV Snap binaries into $InstallCoreDir..."
foreach ($tfm in @("net48", "net8.0-windows", "net10.0-windows")) {
    $src = Join-Path $SourceBinRoot $tfm
    $dst = Join-Path $InstallCoreDir $tfm
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    Copy-Item -Path (Join-Path $src "AVTools_Snap.dll") -Destination $dst -Force
    Copy-Item -Path (Join-Path $src "AV.Snap.Revit.Core.dll") -Destination $dst -Force
    $depsFile = Join-Path $src "AVTools_Snap.deps.json"
    if (Test-Path $depsFile) {
        Copy-Item -Path $depsFile -Destination $dst -Force
    }
    $resSrc = Join-Path $src "Resources"
    if (Test-Path $resSrc) {
        Copy-Item -Path $resSrc -Destination (Join-Path $dst "Resources") -Recurse -Force
    }
}

# 4. Detect installed Revit versions (2024 to current) and register AVTools_Snap.addin
Write-Host "[3/4] Detecting installed Revit versions (2024 - current)..."
$DetectedYears = New-Object System.Collections.Generic.SortedSet[int]

if ($TargetYears.Count -gt 0) {
    foreach ($y in $TargetYears) {
        if ($y -ge 2024) { [void]$DetectedYears.Add($y) }
    }
} else {
    foreach ($y in 2024..2030) {
        $hasRoaming = Test-Path (Join-Path $RoamingAddinsRoot "$y")
        $hasProgData = Test-Path (Join-Path $ProgramDataAddinsRoot "$y")
        $hasProgramFiles = Test-Path "C:\Program Files\Autodesk\Revit $y"
        if ($hasRoaming -or $hasProgData -or $hasProgramFiles) {
            [void]$DetectedYears.Add($y)
        }
    }
}

if ($DetectedYears.Count -eq 0) {
    Write-Warning "No installed Revit 2024+ folders were detected automatically. Registering default Revit 2024, 2025, 2026, and 2027 manifest folders."
    foreach ($y in @(2024, 2025, 2026, 2027)) { [void]$DetectedYears.Add($y) }
}

Write-Host "[4/4] Registering AVTools_Snap.addin under shared [ AV Tools ] ribbon..."
foreach ($year in $DetectedYears) {
    $tfm = if ($year -eq 2024) { "net48" } elseif ($year -le 2026) { "net8.0-windows" } else { "net10.0-windows" }
    $dllPath = Join-Path $InstallCoreDir "$tfm\AVTools_Snap.dll"
    $yearDir = Join-Path $RoamingAddinsRoot "$year"
    New-Item -ItemType Directory -Path $yearDir -Force | Out-Null

    $manifestPath = Join-Path $yearDir "AVTools_Snap.addin"
    $xml = @"
<?xml version="1.0" encoding="utf-8" standalone="no"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>AV Tools - AV Snap</Name>
    <Assembly>$dllPath</Assembly>
    <AddInId>B4E7F2A1-6C93-4D58-8E12-7A3B9C4D5E21</AddInId>
    <FullClassName>AV.Snap.RevitAddin.App</FullClassName>
    <VendorId>AVTL</VendorId>
    <VendorDescription>Artificial Vision, Inc. - AV Tools</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
    Set-Content -Path $manifestPath -Value $xml -Encoding UTF8
    Write-Host "  - Registered Revit $year ($tfm) -> $manifestPath"
}

Write-Host ""
Write-Host "======================================================================"
if ($ExistingAvTools) {
    Write-Host "[SUCCESS] Added AV Snap to your existing [ AV Tools ] Revit ribbon!"
    Write-Host "          All existing AV Tools plugins (NX Xplode, AV Orch, etc.) were preserved."
} else {
    Write-Host "[SUCCESS] Created the [ AV Tools ] Revit ribbon and installed AV Snap!"
}
Write-Host "======================================================================"
Write-Host "Ribbon location: [ AV Tools ] -> [ Snap ] -> Model to Cloud | Cloud to Model | Snap Settings"
if ($RemovedLegacy.Count -gt 0) {
    Write-Host "Removed $($RemovedLegacy.Count) legacy standalone AV Snap ribbon item(s)."
}
