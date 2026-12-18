@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Test-Chess.ps1" %*
set "test_exit=%ERRORLEVEL%"
echo.
if not "%test_exit%"=="0" echo Some tests failed. See above.
pause
exit /b %test_exit%
