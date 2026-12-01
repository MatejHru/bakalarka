@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Spustit-hru.ps1" %*
if errorlevel 1 pause

