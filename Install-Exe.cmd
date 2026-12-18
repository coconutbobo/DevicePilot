@echo off
rem Double-click to compile TouchpadTray.cs into DevicePilot.exe and install.
rem Uses the csc.exe built into Windows; no dev tools needed.
rem NOTE: keep this file ASCII-only. cmd.exe reads batch files in the
rem system ANSI codepage, so non-ASCII text here turns into mojibake
rem and can even be executed as commands.
setlocal
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo csc.exe not found, cannot compile.
    pause
    exit /b 1
)

rem Stop the running tray exe first, otherwise the output file is locked.
taskkill /IM TouchpadTray.exe /F >nul 2>&1
taskkill /IM DevicePilot.exe /F >nul 2>&1

rem Icon is optional: compile without it if the .ico file is absent.
set "ICONARG="
if exist "%~dp0TouchpadTray.ico" set ICONARG=/win32icon:"%~dp0TouchpadTray.ico"
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 ^
    /out:"%~dp0DevicePilot.exe" %ICONARG% ^
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ^
    /reference:System.Management.dll /reference:Microsoft.CSharp.dll ^
    "%~dp0TouchpadTray.cs"
if errorlevel 1 (
    echo.
    echo Compile failed. Screenshot the error above and send it to Xiaoba.
    pause
    exit /b 1
)

echo Compiled. Installing (a UAC prompt may appear, click Yes)...
"%~dp0DevicePilot.exe" --install
endlocal
