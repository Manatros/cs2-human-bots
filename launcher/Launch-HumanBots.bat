@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0HumanBotsLauncher.ps1" %*
if errorlevel 1 pause
