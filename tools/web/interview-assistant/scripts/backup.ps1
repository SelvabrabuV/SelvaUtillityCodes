# Saves all interviews, files and settings to one zip. Works while Interview Assistant is running.
# API keys are not included.
#   backup.ps1 [-To D:\Backups\interview-assistant.zip]
param([string]$To)
. "$PSScriptRoot\common.ps1"
$extra = @()
if ($To) { $extra = @($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($To)) }
Push-Location $Backend
try { Invoke-Checked 'The backup' { & $Python -m interview_assistant.cli backup @extra } } finally { Pop-Location }
