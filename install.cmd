@echo off
:: Preferencia: Install.exe (instalador normal). Fallback: install.ps1
cd /d "%~dp0"
if exist "%~dp0Install.exe" (
  start "" "%~dp0Install.exe"
  exit /b 0
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
exit /b %ERRORLEVEL%
