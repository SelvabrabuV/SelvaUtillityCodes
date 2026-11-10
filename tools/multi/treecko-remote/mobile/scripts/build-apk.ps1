# Builds the Android app (a signed APK) for Treecko Remote.
# Output: mobile/android/dist/TreeckoRemote.apk (dist/ is gitignored).
# Needs a JDK 17+ and the Android SDK (Android Studio installs both).
# Usage: powershell -File mobile/scripts/build-apk.ps1
$ErrorActionPreference = 'Stop'
$android = Resolve-Path (Join-Path $PSScriptRoot '..\android')

# Android SDK
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) |
    Where-Object { $_ -and (Test-Path (Join-Path $_ 'platforms')) } | Select-Object -First 1
if (-not $sdk) { throw 'Android SDK not found. Install Android Studio, or set ANDROID_HOME.' }
Set-Content -Encoding ascii (Join-Path $android 'local.properties') ('sdk.dir=' + ($sdk -replace '\\', '/'))

# JDK 17 or newer (Gradle and the Android plugin need it)
function Get-JavaMajor([string]$jdkHome) {
    $exe = Join-Path $jdkHome 'bin\java.exe'
    if (-not (Test-Path $exe)) { return 0 }
    $release = Join-Path $jdkHome 'release'
    if (Test-Path $release) {
        $m = Select-String -Path $release -Pattern 'JAVA_VERSION="(\d+)' | Select-Object -First 1
        if ($m) { return [int]$m.Matches[0].Groups[1].Value }
    }
    return 0
}
$candidates = @($env:JAVA_HOME, "$env:ProgramFiles\Android\Android Studio\jbr") +
    @(Get-ChildItem "$env:ProgramFiles\Microsoft", "$env:ProgramFiles\Eclipse Adoptium", "$env:ProgramFiles\Java" -Directory -ErrorAction SilentlyContinue | ForEach-Object FullName)
$jdk = $candidates | Where-Object { $_ -and (Get-JavaMajor $_.TrimEnd('\')) -ge 17 } | Select-Object -First 1
if (-not $jdk) { throw 'JDK 17 or newer not found. Install Android Studio (it bundles one) or set JAVA_HOME.' }
$env:JAVA_HOME = $jdk.TrimEnd('\')
Write-Host "Using JDK $env:JAVA_HOME and Android SDK $sdk"

# Release signing key, kept outside the repo. Keep this folder: Android only installs updates
# signed with the same key, so a new key means uninstalling the app (and pairing again).
$signDir = Join-Path $env:LOCALAPPDATA 'TreeckoRemote\android-signing'
$keystore = Join-Path $signDir 'release.jks'
$passFile = Join-Path $signDir 'keystore-password.txt'
if (-not (Test-Path $keystore)) {
    New-Item -ItemType Directory -Force $signDir | Out-Null
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $password = [Convert]::ToBase64String($bytes) -replace '[+/=]', 'x'
    # Save the password first so a failed run never leaves a key nobody can open.
    [IO.File]::WriteAllText($passFile, $password)
    if (-not (Test-Path $passFile)) { throw "Could not write $passFile" }
    $ErrorActionPreference = 'Continue' # keytool prints progress on stderr
    & "$env:JAVA_HOME\bin\keytool.exe" -genkeypair -keystore $keystore -storetype PKCS12 -alias treecko-remote `
        -keyalg EC -groupname secp256r1 -validity 10000 -storepass $password -keypass $password `
        -dname "CN=Treecko Remote, O=$env:USERNAME" 2>$null | Out-Null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $keystore)) { throw 'keytool could not create the signing key' }
    Write-Host "Created signing key $keystore"
}
$env:TREECKO_KEYSTORE = $keystore
$env:TREECKO_KEYSTORE_PASSWORD = (Get-Content -Raw $passFile).Trim()

Push-Location $android
try {
    $ErrorActionPreference = 'Continue' # Gradle prints warnings on stderr
    & .\gradlew.bat --no-daemon assembleRelease
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw "Gradle build failed (exit $LASTEXITCODE)" }
} finally {
    Pop-Location
    Remove-Item Env:TREECKO_KEYSTORE_PASSWORD -ErrorAction SilentlyContinue
}

$dist = Join-Path $android 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$apk = Join-Path $dist 'TreeckoRemote.apk'
Copy-Item -Force (Join-Path $android 'app\build\outputs\apk\release\app-release.apk') $apk
Write-Host "APK: $apk" -ForegroundColor Green
