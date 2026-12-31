# Shared by the other scripts. Reads optional settings from .env in the tool folder.
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Backend = Join-Path $Root 'src\backend'
$Frontend = Join-Path $Root 'src\frontend'
$Python = Join-Path $Root '.venv\Scripts\python.exe'
$envFile = Join-Path $Root '.env'
if (Test-Path $envFile) {
    foreach ($line in Get-Content $envFile -Encoding utf8) {
        if ($line -match '^\s*([A-Z][A-Z0-9_]*)\s*=\s*(.*?)\s*$' -and $Matches[2]) {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2].Trim('"'), 'Process')
        }
    }
}
$Port = if ($env:INTERVIEW_ASSISTANT_PORT) { [int]$env:INTERVIEW_ASSISTANT_PORT } else { 4140 }
$Url = "http://127.0.0.1:$Port"
$DataDir = if ($env:INTERVIEW_ASSISTANT_DATA_DIR) { $env:INTERVIEW_ASSISTANT_DATA_DIR } else { Join-Path $env:LOCALAPPDATA 'InterviewAssistant' }

function Test-InterviewAssistant {
    try { (Invoke-RestMethod "$Url/api/health" -TimeoutSec 2).app -eq 'interview-assistant' } catch { $false }
}
function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE) { throw "$what failed (exit code $LASTEXITCODE)." }
}
