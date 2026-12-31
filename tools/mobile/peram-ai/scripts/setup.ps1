# Prepares the gateway on this computer. Safe to run again.
$ErrorActionPreference = 'Stop'
$backend = Join-Path $PSScriptRoot '..\backend' | Resolve-Path
$python = Join-Path $backend '.venv\Scripts\python.exe'
if (-not (Test-Path $python)) {
    py -3.13 -m venv (Join-Path $backend '.venv')
    if ($LASTEXITCODE -ne 0) { throw 'Python 3.13 is needed: https://www.python.org/downloads/' }
}
& $python -m pip install --disable-pip-version-check -q -r (Join-Path $backend 'requirements-dev.txt')
if ($LASTEXITCODE -ne 0) { throw 'The Python packages could not be installed.' }
$settings = Join-Path $backend '.env'
if (-not (Test-Path $settings)) { Copy-Item (Join-Path $backend 'config.example.env') $settings }
Write-Host "Ready. Put your keys in $settings, then run scripts\start.ps1"
