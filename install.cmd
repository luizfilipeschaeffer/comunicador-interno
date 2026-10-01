@echo off
:: Launcher do Comunicador Interno — contorna ExecutionPolicy
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
exit /b %ERRORLEVEL%
