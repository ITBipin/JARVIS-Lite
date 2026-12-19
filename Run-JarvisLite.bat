@echo off
setlocal
title JARVIS Lite - One-Click Setup & Launcher
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\run-jarvis.ps1" %*
if errorlevel 1 (
    echo.
    echo [ERROR] JARVIS Lite setup encountered a problem. See output above.
    pause
    exit /b 1
)
