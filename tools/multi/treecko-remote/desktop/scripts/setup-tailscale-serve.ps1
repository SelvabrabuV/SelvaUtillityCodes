# Publishes the local agent to your tailnet over HTTPS with Tailscale Serve.
# Tailscale terminates TLS with a valid *.ts.net certificate and proxies to http://127.0.0.1:<port>.
# Only devices in your tailnet can reach it (this does NOT use Funnel / the public internet).
# Usage: powershell -File scripts/setup-tailscale-serve.ps1 [-Port 47800] [-Off]
param([int]$Port = 47800, [switch]$Off)
$ErrorActionPreference = 'Stop'
$ts = (Get-Command tailscale -ErrorAction SilentlyContinue).Source
if (-not $ts) { $ts = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe' }
if (-not (Test-Path $ts)) { throw 'Tailscale is not installed. Install it from https://tailscale.com/download/windows and sign in.' }

if ($Off) {
    & $ts serve --https=443 off
    Write-Host 'Tailscale Serve for Treecko Remote is off.'
    return
}

$status = & $ts status --json | ConvertFrom-Json
if ($status.BackendState -ne 'Running') { throw "Tailscale is not connected (state: $($status.BackendState)). Run 'tailscale up' first." }
$dns = $status.Self.DNSName.TrimEnd('.')

# Requires MagicDNS and HTTPS certificates enabled in the Tailscale admin console (DNS page).
& $ts serve --bg --https=443 "http://127.0.0.1:$Port"
if ($LASTEXITCODE -ne 0) { throw 'tailscale serve failed. Enable HTTPS certificates under DNS in the Tailscale admin console and try again.' }
& $ts serve status
Write-Host ''
Write-Host "Open this on your phone (Tailscale must be connected on the phone):" -ForegroundColor Green
Write-Host "    https://$dns/" -ForegroundColor Green
Write-Host "WebRTC media goes directly between the phone and this PC's Tailscale address ($($status.Self.TailscaleIPs[0])), not through Serve."
