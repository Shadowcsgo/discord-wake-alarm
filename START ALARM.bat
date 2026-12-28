@echo off
title Discord alarm
if not exist "%~dp0files\alarm.ps1" (
  echo.
  echo  This is still inside the zip.
  echo  Close this, right-click the zip, choose "Extract All", then open START ALARM in the new folder.
  echo.
  pause
  exit /b 1
)
powershell.exe -NoLogo -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0files\alarm.ps1"
if errorlevel 1 pause
