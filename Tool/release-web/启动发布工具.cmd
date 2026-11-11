@echo off
rem Double-click entry for Windows. Keep this file ASCII-only: cmd mis-parses non-ASCII batch files.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-windows.ps1" %*
if errorlevel 1 pause
