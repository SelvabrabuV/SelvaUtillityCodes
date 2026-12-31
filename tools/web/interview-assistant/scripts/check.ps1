# Runs all checks. Independent parts run at the same time.
#   check.ps1          backend tests, type check, frontend tests, build
#   check.ps1 -E2E     also the browser tests (uses the installed Edge)
param([switch]$E2E)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$py = Join-Path $root '.venv\Scripts\python.exe'
$backend = Join-Path $root 'src\backend'
$frontend = Join-Path $root 'src\frontend'

function Start-Part($name, $dir, $command) {
    $out = Join-Path $env:TEMP "interview-assistant-check-$PID-$name.txt"
    $p = Start-Process cmd.exe -ArgumentList '/d', '/s', '/c', "`"$command > `"$out`" 2>&1`"" -WorkingDirectory $dir -NoNewWindow -PassThru
    $null = $p.Handle  # keeps the exit code readable
    [pscustomobject]@{ Name = $name; Process = $p; Out = $out }
}
function Complete-Parts($parts) {
    $bad = 0
    foreach ($x in $parts) {
        $x.Process.WaitForExit()
        $code = $x.Process.ExitCode
        Write-Host "== $($x.Name): $(if ($code) { "FAILED ($code)" } else { 'ok' })"
        Get-Content $x.Out -Encoding utf8 | Select-Object -Last $(if ($code) { 70 } else { 3 }) | ForEach-Object { Write-Host "   $_" }
        Remove-Item $x.Out
        if ($code) { $bad++ }
    }
    $bad
}

$failed = Complete-Parts @(
    (Start-Part 'backend' $backend "`"$py`" -m pytest tests --ignore=tests/test_e2e.py -q -n 8"),
    (Start-Part 'types' $frontend 'npx tsc --noEmit'),
    (Start-Part 'frontend' $frontend 'npx vitest run'),
    (Start-Part 'build' $frontend 'npx vite build')
)
if ($E2E -and -not $failed) {  # needs the build
    $failed += Complete-Parts @((Start-Part 'e2e' $backend "`"$py`" -m pytest tests/test_e2e.py -q -n 6"))
}
if ($failed) { exit 1 }
