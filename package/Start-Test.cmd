@echo off
call "%~dp0tools\Start-Test.cmd" %*
exit /b %ERRORLEVEL%
