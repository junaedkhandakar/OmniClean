@echo off
setlocal
title Build OmniClean Windows Setup Installer
cd /d "%~dp0"

if not exist "OmniClean.exe" (
    echo OmniClean.exe not found. Building first...
    call build.bat
    if errorlevel 1 exit /b 1
)

set "ISCC="
where iscc.exe >nul 2>&1 && set "ISCC=iscc.exe"
if "%ISCC%"=="" if exist "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" set "ISCC=C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if "%ISCC%"=="" if exist "C:\Program Files\Inno Setup 6\ISCC.exe" set "ISCC=C:\Program Files\Inno Setup 6\ISCC.exe"

if "%ISCC%"=="" (
    echo [ERROR] Inno Setup 6 (ISCC.exe) not found.
    echo Install from https://jrsoftware.org/isdl.php or run via GitHub Actions Release workflow.
    exit /b 1
)

"%ISCC%" "installer\OmniClean.iss"
if errorlevel 1 (
    echo [ERROR] Installer build failed.
    exit /b 1
)

echo [SUCCESS] Setup installer created in dist\
endlocal
exit /b 0
