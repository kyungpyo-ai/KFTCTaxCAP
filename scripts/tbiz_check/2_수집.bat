@echo off
rem tbiz check last step (collect): make KFTCTaxCAP_tbiz_<time>.zip on the desktop.
rem Runs the .ps1 with the same name next to this file. No administrator rights needed.
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dpn0.ps1"
echo.
pause
