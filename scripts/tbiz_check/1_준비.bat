@echo off
rem tbiz check step 1 (prepare): turn on RTMS raw dump, clear fake server URL, show current state.
rem Runs the .ps1 with the same name next to this file. No administrator rights needed.
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dpn0.ps1"
echo.
pause
