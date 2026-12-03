@echo off
setlocal
start "" /wait "%~dp0Setup.exe" /PORTABLE
exit /b %errorlevel%
