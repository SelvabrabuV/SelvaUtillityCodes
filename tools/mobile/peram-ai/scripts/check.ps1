# Runs every automated check that needs no phone. -Device also runs the journeys on a connected phone or emulator.
param([switch]$Device)
$root = Join-Path $PSScriptRoot '..' | Resolve-Path
$failed = @()
Push-Location (Join-Path $root 'backend')
& .\.venv\Scripts\python.exe -m pytest -q
if ($LASTEXITCODE -ne 0) { $failed += 'backend' }
Pop-Location
Push-Location (Join-Path $root 'android')
$tasks = @(':core:test', ':app:testDebugUnitTest', ':app:lintDebug', ':app:assembleDebug')
if ($Device) { $tasks += ':app:connectedDebugAndroidTest' }
& .\gradlew.bat @tasks --console=plain
if ($LASTEXITCODE -ne 0) { $failed += 'android' }
Pop-Location
if ($failed) { Write-Error "Failed: $($failed -join ', ')"; exit 1 }
Write-Host 'All checks passed.'
