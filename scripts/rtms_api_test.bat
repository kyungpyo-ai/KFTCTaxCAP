@echo off
rem RTMS update API test. Double-click to run with the defaults at the top of rtms_api_test.ps1.
rem Optional arguments are passed through as-is, e.g.:
rem   rtms_api_test.bat -Steps download -AcceptDownload "application/json"
rem   rtms_api_test.bat -Steps confirm -TermNo 010000160000GIRO
rem   (-HostUrl, -AcceptDownload, -TermNo, -RegNo, -TargetVer, -Steps, -OutDir)
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0rtms_api_test.ps1" %*
echo.
rem Pause only when double-clicked (no arguments) so the window stays open.
if "%~1"=="" pause
