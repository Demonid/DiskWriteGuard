@echo off
setlocal
cd /d "%~dp0"

if not exist "DiskWriteGuard.exe" (
    echo DiskWriteGuard.exe no encontrado. Compilando...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
    if errorlevel 1 (
        echo Error al compilar DiskWriteGuard.
        pause
        exit /b 1
    )
)

start "" "%~dp0DiskWriteGuard.exe"
endlocal
