@echo off
rem Builds the Android app: mobile\android\dist\TreeckoRemote.apk
rem Needs Android Studio (or a JDK 17+ and the Android SDK).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0mobile\scripts\build-apk.ps1"
if errorlevel 1 (
    echo APK build failed. See the messages above.
    pause
    exit /b 1
)
echo.
echo Install it on the phone in one of these ways:
echo   - USB: adb install -r "%~dp0mobile\android\dist\TreeckoRemote.apk"
echo   - Run start.bat rebuild, then open https://YOUR-PC.ts.net/TreeckoRemote.apk on the phone
echo   - Copy the file to the phone and open it
