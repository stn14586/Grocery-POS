@echo off
rem Get the latest code from GitHub, back up the database, then start Grocery POS from this folder.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\run-local.ps1" -Update
if errorlevel 1 pause
