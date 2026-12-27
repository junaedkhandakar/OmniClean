@echo off
setlocal
title OmniClean Web Edition
cd /d "%~dp0"

if /i "%1"=="stop" (
    taskkill /f /im OmniClean.exe >nul 2>&1
    echo Stopped OmniClean web server.
    exit /b 0
)

if /i "%1"=="restart" (
    taskkill /f /im OmniClean.exe >nul 2>&1
)

if not exist "OmniClean.exe" (
    echo OmniClean.exe not found. Building first...
    call build.bat
    if errorlevel 1 exit /b 1
)

set "PORT_ARG="
if not "%PORT%"=="" set "PORT_ARG=--port %PORT%"

start "" "OmniClean.exe" --serve %PORT_ARG% --open
echo OmniClean Web Edition launched.
endlocal
exit /b 0
