param(
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SlnPath = Join-Path $ScriptDir "AV.Snap.Revit.sln"
$AddinBinRoot = Join-Path $ScriptDir "src\AV.Snap.RevitAddin\bin\Release"
$DistRoot = Join-Path $ScriptDir "dist"

Write-Host "======================================================================"
Write-Host "         AV TOOLS - AV SNAP REVIT ADD-IN BUILD (2024 - Current)"
Write-Host "======================================================================"

dotnet build $SlnPath -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

if (-not $SkipTests) {
    $TestProj = Join-Path $ScriptDir "tests\AV.Snap.Revit.Tests\AV.Snap.Revit.Tests.csproj"
    dotnet test $TestProj -c Release --no-build --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

if (Test-Path $DistRoot) {
    Remove-Item -Path $DistRoot -Recurse -Force
}

$Tfms = @("net48", "net8.0-windows", "net10.0-windows")
foreach ($tfm in $Tfms) {
    $srcDir = Join-Path $AddinBinRoot $tfm
    $dstDir = Join-Path $DistRoot $tfm
    if (-not (Test-Path (Join-Path $srcDir "AVTools_Snap.dll"))) {
        throw "Expected compiled add-in not found: $srcDir\AVTools_Snap.dll"
    }
    New-Item -ItemType Directory -Path $dstDir -Force | Out-Null
    Copy-Item -Path (Join-Path $srcDir "AVTools_Snap.dll") -Destination $dstDir -Force
    Copy-Item -Path (Join-Path $srcDir "AV.Snap.Revit.Core.dll") -Destination $dstDir -Force
    $depsFile = Join-Path $srcDir "AVTools_Snap.deps.json"
    if (Test-Path $depsFile) {
        Copy-Item -Path $depsFile -Destination $dstDir -Force
    }
    $resSrc = Join-Path $srcDir "Resources"
    if (Test-Path $resSrc) {
        Copy-Item -Path $resSrc -Destination (Join-Path $dstDir "Resources") -Recurse -Force
    }
    Write-Host "  [+] Staged $tfm -> $dstDir"
}

Write-Host ""
Write-Host "[SUCCESS] AV Snap Revit add-in built for Revit 2024 (net48), 2025-2026 (net8.0-windows), and 2027+ (net10.0-windows)."
