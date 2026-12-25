@echo off
setlocal
where.exe pwsh.exe >nul 2>nul
if errorlevel 1 (
    powershell.exe -NoProfile -File "%~dp0build-android.ps1" %*
) else (
    pwsh.exe -NoProfile -File "%~dp0build-android.ps1" %*
)
exit /b %errorlevel%
