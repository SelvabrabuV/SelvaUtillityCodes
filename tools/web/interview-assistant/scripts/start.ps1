# Starts Interview Assistant in the background and opens it in the browser.
param([switch]$NoBrowser)
. "$PSScriptRoot\common.ps1"

if (-not (Test-Path $Python) -or -not (Test-Path (Join-Path $Frontend 'dist\index.html'))) {
    Write-Host 'First start: running setup, which takes a few minutes.'
    & "$PSScriptRoot\setup.ps1"
}
if (-not (Test-InterviewAssistant)) {
    if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $Port is used by another program. Set INTERVIEW_ASSISTANT_PORT in .env to a free port (see config.example.env)."
    }
    $logs = Join-Path $DataDir 'logs'
    New-Item -ItemType Directory -Force $logs | Out-Null
    $p = Start-Process $Python -ArgumentList '-m', 'interview_assistant.main' -WorkingDirectory $Backend -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $logs 'console.log') -RedirectStandardError (Join-Path $logs 'errors.log')
    $limit = (Get-Date).AddSeconds(45)
    while (-not (Test-InterviewAssistant)) {
        if ($p.HasExited -or (Get-Date) -gt $limit) {
            Get-Content (Join-Path $logs 'errors.log') -Tail 15
            throw "Interview Assistant did not start. Logs: $logs"
        }
        Start-Sleep -Milliseconds 300
    }
}
Write-Host "Interview Assistant is running at $Url"
if (-not $NoBrowser) { Start-Process $Url }
