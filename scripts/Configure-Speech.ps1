$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$settingsFile = Join-Path $projectRoot '.local\settings.json'
$port = 8765
if (Test-Path -LiteralPath $settingsFile) {
    $settings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
    if ($settings.port) { $port = [int]$settings.port }
}
try { $null = Invoke-RestMethod -Uri "http://127.0.0.1:$port/api/health" -TimeoutSec 2 }
catch { & (Join-Path $PSScriptRoot 'Start.ps1') -Background; Start-Sleep -Seconds 3 }
Start-Process "http://127.0.0.1:$port/#assistant-settings"