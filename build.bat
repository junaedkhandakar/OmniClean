@echo off
setlocal
title Build OmniClean (Rust)
cd /d "%~dp0"

echo ==============================================
echo Building OmniClean Standalone Rust Executable
echo ==============================================

where cargo >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Cargo / Rust toolchain not found on PATH.
    echo Install Rust from https://rustup.rs
    exit /b 1
)

cargo build --release --bin omniclean
if errorlevel 1 (
    echo [ERROR] Cargo build failed.
    exit /b 1
)

copy /y "target\release\omniclean.exe" "OmniClean.exe" >nul
if not exist "OmniClean.exe" (
    echo [ERROR] OmniClean.exe was not created.
    exit /b 1
)

echo [SUCCESS] OmniClean.exe built successfully!

"OmniClean.exe" --validate-taxonomy
if errorlevel 1 (
    echo [ERROR] Embedded taxonomy validation failed. See taxonomy-validation.log
    exit /b 1
)
echo [SUCCESS] Embedded taxonomy validated.

"OmniClean.exe" --validate-debloat
if errorlevel 1 (
    echo [ERROR] Embedded debloat validation failed. See debloat-validation.log
    exit /b 1
)
echo [SUCCESS] Embedded debloat catalogue validated.

endlocal
exit /b 0
