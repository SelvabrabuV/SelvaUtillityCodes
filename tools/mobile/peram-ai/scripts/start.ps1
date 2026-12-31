# Starts the gateway over HTTPS. -Lan also accepts paired phones on this network.
param([switch]$Lan)
$backend = Join-Path $PSScriptRoot '..\backend' | Resolve-Path
Push-Location $backend
try {
    if ($Lan) { & .\.venv\Scripts\python.exe -m peram serve --lan } else { & .\.venv\Scripts\python.exe -m peram serve }
} finally { Pop-Location }
