@echo off
rem RTMS update API test - double-click to run. Edit inputs at the top of rtms_api_test.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rtms_api_test.ps1"
echo.
pause
