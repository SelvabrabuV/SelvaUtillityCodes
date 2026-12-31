# Replaces the current data with a backup. The current data is saved to the backups folder first.
#   restore.ps1 -From C:\path\interview-assistant-20261231.zip
param([Parameter(Mandatory)][string]$From, [switch]$Yes)
. "$PSScriptRoot\common.ps1"
$file = (Resolve-Path $From).Path
if (-not $Yes -and (Read-Host "Replace the data in $DataDir with this backup? Type yes") -ne 'yes') { Write-Host 'Nothing was changed.'; return }
Push-Location $Backend
try { Invoke-Checked 'The restore' { & $Python -m interview_assistant.cli restore $file } } finally { Pop-Location }
