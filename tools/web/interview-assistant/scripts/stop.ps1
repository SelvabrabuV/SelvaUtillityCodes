# Stops Interview Assistant. Everything is already saved; running interviews continue after the next start.
. "$PSScriptRoot\common.ps1"

if (-not (Test-InterviewAssistant)) { Write-Host 'Interview Assistant is not running.'; return }
$owner = (Get-NetTCPConnection -LocalPort $Port -State Listen | Select-Object -First 1).OwningProcess
Invoke-RestMethod "$Url/api/shutdown" -Method Post -TimeoutSec 5 | Out-Null
$limit = (Get-Date).AddSeconds(15)
while ((Get-Process -Id $owner -ErrorAction SilentlyContinue) -and (Get-Date) -lt $limit) { Start-Sleep -Milliseconds 300 }
if (Get-Process -Id $owner -ErrorAction SilentlyContinue) {
    # Only this exact process, and only if it still is Interview Assistant.
    if ((Get-CimInstance Win32_Process -Filter "ProcessId=$owner").CommandLine -match 'interview_assistant\.main') { Stop-Process -Id $owner -Force }
    else { throw "Process $owner did not stop." }
}
Write-Host 'Interview Assistant has stopped.'
