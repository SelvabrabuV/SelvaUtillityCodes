@echo off
rem Starts the Treecko Remote agent (tray app) on this PC.
rem   start.bat            start it, building it first if it has never been built
rem   start.bat rebuild    rebuild (agent, phone app, and the APK if Android tools exist), then start
setlocal
set "TOOL=%~dp0"
set "OUT=%TOOL%desktop\artifacts\TreeckoRemote-win-x64"
set "EXE=%OUT%\TreeckoRemote.Agent.exe"

tasklist /FI "IMAGENAME eq TreeckoRemote.Agent.exe" 2>nul | find /I "TreeckoRemote.Agent.exe" >nul
if not errorlevel 1 (
    if /I "%~1"=="rebuild" (
        echo Treecko Remote is running. Run stop.bat first, then start.bat rebuild.
        exit /b 1
    )
    echo Treecko Remote is already running. Look for its icon in the notification area.
    exit /b 0
)

set "BUILD="
if /I "%~1"=="rebuild" set "BUILD=1"
if not exist "%EXE%" set "BUILD=1"
if defined BUILD (
    echo Building Treecko Remote. The first build takes a few minutes...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%TOOL%mobile\scripts\build-apk.ps1"
    if errorlevel 1 echo The Android APK was not built. The PC agent and the browser app still work.
    powershell -NoProfile -ExecutionPolicy Bypass -File "%TOOL%desktop\scripts\publish.ps1"
    if errorlevel 1 (
        echo Build failed. See the messages above.
        pause
        exit /b 1
    )
)

rem Start-Process launches it without inheriting this window's handles, so the agent never
rem keeps a caller's output pipe open after start.bat ends.
powershell -NoProfile -Command "Start-Process -FilePath $env:EXE -WorkingDirectory $env:OUT"
echo Treecko Remote started. Its icon is in the notification area, next to the clock.
echo On the phone, open your PC's Tailscale address, for example https://my-pc.tail1234.ts.net
echo The Android app can be downloaded from that address at /TreeckoRemote.apk
exit /b 0
