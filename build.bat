@echo off
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] .NET Framework 4.x compiler not found: %CSC%
    exit /b 1
)

echo Building MemoryOptimizer.exe ...
"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ ^
    /win32icon:icon.ico /win32manifest:app.manifest ^
    /out:MemoryOptimizer.exe ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    MemOptimizer.cs

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)

echo [OK] MemoryOptimizer.exe built.
endlocal
