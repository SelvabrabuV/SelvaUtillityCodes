# Builds the mobile PWA and the Windows agent (Debug).
# Usage: powershell -File scripts/build.ps1
. "$PSScriptRoot\common.ps1"
Build-Mobile
Push-Location $Desktop
try { Invoke-Checked 'Build agent' { dotnet build TreeckoRemote.slnx -c Debug -nologo } }
finally { Pop-Location }
Write-Host "Done. Run scripts/run-dev.ps1 to start the agent." -ForegroundColor Green
