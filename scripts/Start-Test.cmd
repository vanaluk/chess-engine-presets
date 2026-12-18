@echo off
setlocal
if not "%~1"=="" goto custom
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0Test-Chess.ps1" -AutoTune
set "rc=%ERRORLEVEL%"
if not "%rc%"=="0" goto failed
timeout /t 12 /nobreak >nul 2>&1
exit /b 0
:failed
echo.
echo Auto-tuning could not finish. See the message above.
pause
exit /b %rc%
:custom
powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0Test-Chess.ps1" %*
exit /b %ERRORLEVEL%
