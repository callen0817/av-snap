@echo off
setlocal
title AV Tools - AV Snap Revit Add-in Uninstaller
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall_revit_addin.ps1" %*
echo.
pause
