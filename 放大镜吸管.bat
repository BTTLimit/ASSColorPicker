@echo off
chcp 65001 >nul
set "MAG=%~dp0MagnifierPicker.exe"
if exist "%MAG%" (
  "%MAG%" %*
) else (
  powershell -STA -NoProfile -ExecutionPolicy Bypass -File "%~dp0MagnifierPicker.ps1" %*
)
