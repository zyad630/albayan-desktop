@echo off
title AlBayan Velopack Update Server
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-UpdateServer.ps1
pause
