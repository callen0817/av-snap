@echo off
setlocal
title AV Tools - AV Snap Revit Add-in Installer (Revit 2024 - Current)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_revit_addin.ps1" %*
echo.
pause
