# Shows a pairing code for one phone. -Url is for a public HTTPS name such as Tailscale. -Emulator is for the Android emulator.
param([string]$Name = 'phone', [string]$Url = '', [switch]$Emulator)
$backend = Join-Path $PSScriptRoot '..\backend' | Resolve-Path
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$env:PYTHONIOENCODING = 'utf-8'
$pairArgs = @('-m', 'peram', 'pair', '--name', $Name)
if ($Url) { $pairArgs += @('--url', $Url) }
if ($Emulator) { $pairArgs += '--emulator' }
Push-Location $backend
try { & .\.venv\Scripts\python.exe @pairArgs } finally { Pop-Location }
