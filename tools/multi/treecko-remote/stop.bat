@echo off
rem Stops the Treecko Remote agent cleanly: ends the remote session, releases held keys, and exits.
rem Falls back to ending the process if it has not exited after about 20 seconds.
setlocal
set "TOOL=%~dp0"
set "EXE=%TOOL%desktop\artifacts\TreeckoRemote-win-x64\TreeckoRemote.Agent.exe"
if not exist "%EXE%" set "EXE=%TOOL%desktop\src\TreeckoRemote.Agent\bin\Debug\net10.0-windows\win-x64\TreeckoRemote.Agent.exe"

tasklist /FI "IMAGENAME eq TreeckoRemote.Agent.exe" 2>nul | find /I "TreeckoRemote.Agent.exe" >nul
if errorlevel 1 (
    echo Treecko Remote is not running.
    exit /b 0
)

echo Stopping Treecko Remote...
if exist "%EXE%" start "" /wait "%EXE%" --stop

set /a TRIES=0
:wait
tasklist /FI "IMAGENAME eq TreeckoRemote.Agent.exe" 2>nul | find /I "TreeckoRemote.Agent.exe" >nul
if errorlevel 1 goto stopped
set /a TRIES+=1
if %TRIES% geq 5 goto kill
ping -n 2 127.0.0.1 >nul
goto wait

:kill
echo It did not stop cleanly. Ending the process.
taskkill /F /IM TreeckoRemote.Agent.exe >nul 2>&1

:stopped
echo Treecko Remote stopped.
exit /b 0
