# Shared helpers for the Treecko Remote scripts. Dot-source it: . "$PSScriptRoot\common.ps1"
$ErrorActionPreference = 'Stop'
$script:Desktop = Resolve-Path (Join-Path $PSScriptRoot '..')
$script:Mobile = Resolve-Path (Join-Path $PSScriptRoot '..\..\mobile')
$script:Tool = Resolve-Path (Join-Path $PSScriptRoot '..\..')

# The .NET SDK may be installed per-user (%LOCALAPPDATA%\Microsoft\dotnet) rather than system-wide.
$userDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if (Test-Path (Join-Path $userDotnet 'dotnet.exe')) { $env:PATH = "$userDotnet;$env:PATH" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

function Invoke-Checked([string]$what, [scriptblock]$block) {
    Write-Host "==> $what" -ForegroundColor Cyan
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" }
}

function Build-Mobile {
    Push-Location $script:Mobile
    try {
        if (-not (Test-Path 'node_modules')) { Invoke-Checked 'npm ci' { npm ci --no-audit --no-fund } }
        Invoke-Checked 'Build mobile app' { npm run build }
    } finally { Pop-Location }
}
