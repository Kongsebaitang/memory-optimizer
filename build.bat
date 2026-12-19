@echo off
setlocal
rem ============================================================
rem  MemoryOptimizer v3.0 single-file build script
rem  Requires: csc from .NET Framework 4.x (built into Windows)
rem  Put WebView2 SDK components into .\lib\ :
rem    lib\Microsoft.Web.WebView2.Core.dll     (from lib\net462)
rem    lib\Microsoft.Web.WebView2.WinForms.dll (from lib\net462)
rem    lib\WebView2Loader.dll                  (from runtimes\win-x64\native)
rem ============================================================
set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "LIBDIR=%~dp0lib"
set "OUTNAME=MemoryOptimizer.exe"

if not exist "%CSC%" (
  echo [ERROR] csc not found: %CSC%
  exit /b 1
)
if not exist "%LIBDIR%\Microsoft.Web.WebView2.Core.dll" (
  echo [ERROR] missing %LIBDIR%\Microsoft.Web.WebView2.Core.dll
  exit /b 1
)
if not exist "%LIBDIR%\Microsoft.Web.WebView2.WinForms.dll" (
  echo [ERROR] missing %LIBDIR%\Microsoft.Web.WebView2.WinForms.dll
  exit /b 1
)
if not exist "%LIBDIR%\WebView2Loader.dll" (
  echo [ERROR] missing %LIBDIR%\WebView2Loader.dll
  exit /b 1
)

pushd "%~dp0"
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32icon:icon.ico /win32manifest:app.manifest /out:"%OUTNAME%" /resource:ui.html,MemOpt.ui.html /resource:"%LIBDIR%\Microsoft.Web.WebView2.Core.dll",MemOpt.Microsoft.Web.WebView2.Core.dll /resource:"%LIBDIR%\Microsoft.Web.WebView2.WinForms.dll",MemOpt.Microsoft.Web.WebView2.WinForms.dll /resource:"%LIBDIR%\WebView2Loader.dll",MemOpt.WebView2Loader.dll /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:"%LIBDIR%\Microsoft.Web.WebView2.Core.dll" /r:"%LIBDIR%\Microsoft.Web.WebView2.WinForms.dll" MemOptimizer.cs
set "RC=%ERRORLEVEL%"
popd

if not "%RC%"=="0" (
  echo [ERROR] build failed, csc exit code %RC%
  exit /b %RC%
)
echo [OK] built %OUTNAME% - WebView2 components embedded, no DLL needed next to exe
endlocal
