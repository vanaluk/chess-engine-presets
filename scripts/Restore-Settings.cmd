@echo off
setlocal
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0Test-Chess.ps1" -Restore
set "rc=%ERRORLEVEL%"
timeout /t 10 /nobreak >nul 2>&1
exit /b %rc%
