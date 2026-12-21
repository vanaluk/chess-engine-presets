@echo off
setlocal
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0PageFile.ps1" -Action Restore
set "rc=%ERRORLEVEL%"
timeout /t 25 /nobreak >nul 2>&1
exit /b %rc%
