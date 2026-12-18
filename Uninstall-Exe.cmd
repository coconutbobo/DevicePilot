@echo off
rem Double-click to uninstall (remove autostart and scheduled tasks, stop tray icon).
rem Keep this file ASCII-only to avoid cmd.exe mojibake.
if exist "%~dp0DevicePilot.exe" (
    "%~dp0DevicePilot.exe" --uninstall
) else (
    echo DevicePilot.exe not found, nothing to uninstall.
    pause
)
