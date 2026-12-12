@echo off
title AlBayan Velopack Publisher
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File .\Publish-Update.ps1
pause
