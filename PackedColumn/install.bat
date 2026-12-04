@echo off
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Please run this script as administrator.
    pause
    exit /b 1
)

set DIR=%~dp0
"%windir%\Microsoft.NET\Framework64\v4.0.30319\regasm.exe" /codebase "%DIR%PackedColumn.dll"
"%windir%\Microsoft.NET\Framework\v4.0.30319\regasm.exe" /codebase "%DIR%PackedColumn.dll"
echo.
echo Done. Check above for errors.
pause