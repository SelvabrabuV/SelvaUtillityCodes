# Runs every automated test: .NET (unit, integration, real capture/encoder, WebRTC loopback)
# and the mobile client tests. Add -E2E to also run the real-browser end-to-end check.
# Usage: powershell -File scripts/test.ps1 [-E2E]
param([switch]$E2E)
. "$PSScriptRoot\common.ps1"
Push-Location $Desktop
try { Invoke-Checked '.NET tests' { dotnet test --project tests/TreeckoRemote.Tests } }
finally { Pop-Location }
Push-Location $Mobile
try {
    if (-not (Test-Path 'node_modules')) { Invoke-Checked 'npm ci' { npm ci --no-audit --no-fund } }
    Invoke-Checked 'Type check' { npm run typecheck }
    Invoke-Checked 'Mobile tests' { npm test }
} finally { Pop-Location }
if ($E2E) {
    Build-Mobile
    Push-Location $Desktop
    try {
        Invoke-Checked 'Build agent' { dotnet build TreeckoRemote.slnx -c Debug -nologo }
        Invoke-Checked 'Browser end-to-end' { node tests/e2e/browser-e2e.mjs }
    } finally { Pop-Location }
}
Write-Host 'All tests passed.' -ForegroundColor Green
