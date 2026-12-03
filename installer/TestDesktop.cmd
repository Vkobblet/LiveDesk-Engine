@echo off
setlocal
set "APP=%~dp0Portable\app\LiveDeskEngine.exe"
if not exist "%APP%" set "APP=%~dp0Portable\LiveDeskEngine.exe"
if not exist "%APP%" set "APP=%LOCALAPPDATA%\Programs\LiveDeskEngine\app\LiveDeskEngine.exe"
if not exist "%APP%" (
  echo Install or extract LiveDesk Engine 1.4 first.
  pause
  exit /b 2
)
start "" "%APP%" --desktop-test
