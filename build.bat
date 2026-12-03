@echo off
rem ============================================================
rem  Build the local-mode tool with the C# compiler shipped with
rem  Windows. No SDK, no NuGet, no network. Keep this pure ASCII.
rem ============================================================
setlocal enabledelayedexpansion
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [X] csc.exe not found - needs .NET Framework 4.x
  exit /b 1
)

set "OUT=%~dp0L4D2LocalSetup.exe"
set "ICONARG="
if exist "%~dp0app.ico" set "ICONARG=/win32icon:"%~dp0app.ico""
rem WPF decoders (PresentationCore/WindowsBase) live in the WPF subfolder of
rem the framework dir, not next to csc.exe. Derive it from CSC. System files only.
for %%D in ("%CSC%") do set "WPFDIR=%%~dpD"
set "WPFREF="
if exist "%WPFDIR%WPF\PresentationCore.dll" set WPFREF=/reference:"%WPFDIR%WPF\PresentationCore.dll" /reference:"%WPFDIR%WPF\WindowsBase.dll" /reference:"%WPFDIR%System.Xaml.dll"
set "SRCS="
set /a N=0
for %%F in ("%~dp0*.cs") do (
  set "SRCS=!SRCS! "%%~fF""
  set /a N+=1
)
if %N%==0 (
  echo [X] No .cs files next to build.bat
  exit /b 1
)
echo [i] compiling %N% source files

"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /out:"%OUT%" %ICONARG% ^
  /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll ^
  %WPFREF% ^
  %SRCS%
if errorlevel 1 (
  echo.
  echo [X] Build failed.
  exit /b 1
)
echo [OK] Built: %OUT%
