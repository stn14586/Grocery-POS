@echo off
rem Start Grocery POS from this folder (backs up the database first).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\run-local.ps1"
if errorlevel 1 pause
