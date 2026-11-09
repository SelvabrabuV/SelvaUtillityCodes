# Starts the agent from source with the tray UI, serving the built mobile app.
# Usage: powershell -File scripts/run-dev.ps1 [-Headless] [-Port 47800]
param([switch]$Headless, [int]$Port = 0)
. "$PSScriptRoot\common.ps1"
if (-not (Test-Path (Join-Path $Mobile 'dist\index.html'))) { Build-Mobile }
$agentArgs = @('--web-root', (Join-Path $Mobile 'dist'))
if ($Headless) { $agentArgs += '--headless' }
if ($Port -gt 0) { $agentArgs += @('--port', $Port) }
Push-Location $Desktop
try { dotnet run --project src/TreeckoRemote.Agent -- @agentArgs }
finally { Pop-Location }
