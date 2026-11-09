# Produces a self-contained Windows build of the agent with the mobile app bundled.
# Output: artifacts/TreeckoRemote-win-x64/TreeckoRemote.Agent.exe (artifacts/ is gitignored).
# Usage: powershell -File scripts/publish.ps1 [-Output <folder>]
param([string]$Output = '')
. "$PSScriptRoot\common.ps1"
if (-not $Output) { $Output = Join-Path $Desktop 'artifacts\TreeckoRemote-win-x64' }
Build-Mobile
Push-Location $Desktop
try {
    Invoke-Checked 'Publish agent' {
        dotnet publish src/TreeckoRemote.Agent -c Release -r win-x64 --self-contained true -o $Output -nologo `
            -p:PublishSingleFile=false -p:DebugType=none
    }
} finally { Pop-Location }
$www = Join-Path $Output 'wwwroot'
if (Test-Path $www) { Remove-Item -Recurse -Force $www }
Copy-Item -Recurse (Join-Path $Mobile 'dist') $www
Write-Host "Published to $Output" -ForegroundColor Green
Write-Host "Start it with: `"$Output\TreeckoRemote.Agent.exe`"" -ForegroundColor Green
