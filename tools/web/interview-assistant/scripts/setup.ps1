# Installs or updates Interview Assistant on this computer. Safe to run again.
# Needs Python 3.11 or newer and Node.js 20.19 or newer.
#   setup.ps1 -Dev    also installs the test tools
param([switch]$Dev)
. "$PSScriptRoot\common.ps1"

if (-not (Test-Path $Python)) {
    $found = $null
    foreach ($c in @(@('py', '-3.13'), @('py', '-3.12'), @('py', '-3'), @('python'))) {
        if (-not (Get-Command $c[0] -ErrorAction SilentlyContinue)) { continue }
        $rest = @($c | Select-Object -Skip 1)
        # The free-threaded build (3.13t) is skipped: most packages have no ready-made files for it.
        & $c[0] @rest -c 'import sys, sysconfig; sys.exit(sys.version_info < (3, 11) or bool(sysconfig.get_config_var(''Py_GIL_DISABLED'')))'
        if ($LASTEXITCODE -eq 0) { $found = $c; break }
    }
    if (-not $found) { throw 'Python 3.11 or newer (the standard build, not free-threaded) was not found. Install it from https://www.python.org/downloads/ and run setup again.' }
    Write-Host 'Creating the Python environment'
    $rest = @($found | Select-Object -Skip 1)
    Invoke-Checked 'Creating the environment' { & $found[0] @rest -m venv (Join-Path $Root '.venv') }
}
if (-not (Get-Command npm.cmd -ErrorAction SilentlyContinue)) { throw 'Node.js was not found. Install it from https://nodejs.org/ and run setup again.' }

Write-Host 'Installing the backend'
$req = if ($Dev) { 'requirements-dev.txt' } else { 'requirements.txt' }
Invoke-Checked 'pip' { & $Python -m pip install --disable-pip-version-check -q -r (Join-Path $Backend $req) }

Write-Host 'Building the frontend'
Push-Location $Frontend
try {
    Invoke-Checked 'npm ci' { npm.cmd ci --no-audit --no-fund --loglevel=error }
    Invoke-Checked 'The frontend build' { npm.cmd run build --silent }
} finally { Pop-Location }

if (Test-InterviewAssistant) { Write-Host 'Interview Assistant is running. Restart it to use the new version: stop.bat, then start.bat.' }
else {
    Push-Location $Backend
    try { Invoke-Checked 'The database update' { & $Python -m interview_assistant.cli migrate } } finally { Pop-Location }
}
Write-Host 'Setup is complete. Start Interview Assistant with start.bat.'
