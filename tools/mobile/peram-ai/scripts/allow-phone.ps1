# Opens the gateway port on PRIVATE networks only. Run once, in PowerShell as administrator.
#Requires -RunAsAdministrator
param([int]$Port = 8750)
$rule = 'Peram AI gateway'
Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -Profile Private | Out-Null
Write-Host "Port $Port is open on private networks. If your Wi-Fi is marked Public, phones stay blocked."
