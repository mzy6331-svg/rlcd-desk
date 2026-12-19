$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$launchGate = $null
$locked = $false
try {
    $port = 8765
    $settingsFile = Join-Path $projectRoot '.local\settings.json'
    if (Test-Path -LiteralPath $settingsFile) {
        $settings = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
        if ($settings.port) { $port = [int]$settings.port }
    }
    $address = "http://127.0.0.1:$port"
    function Test-Assistant {
        try {
            $health = Invoke-RestMethod -Uri "$address/api/health" -TimeoutSec 2
            return $null -ne $health.protocol -and $null -ne $health.speechConfigured
        } catch { return $false }
    }
    # Repeated double-clicks should open the existing assistant, not start competing copies.
    $launchGate = [System.Threading.Mutex]::new($false, "Local\RLCD.Desktop.Launch.$port")
    try { $locked = $launchGate.WaitOne(20000) }
    catch [System.Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'The assistant is still starting. Please try again shortly.' }
    if (-not (Test-Assistant)) {
        & (Join-Path $PSScriptRoot 'Start.ps1') -Background
        $ready = $false
        for ($attempt = 0; $attempt -lt 30; $attempt++) {
            if (Test-Assistant) { $ready = $true; break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $ready) { throw 'The assistant did not start. Check .local\bridge.stderr.log in the project folder.' }
    }
    else {
        $assistantFile = Join-Path $projectRoot '.local\assistant.json'
        if ((Test-Path -LiteralPath $assistantFile) -and ((Get-Content -LiteralPath $assistantFile -Raw -Encoding UTF8 | ConvertFrom-Json).chatMode -eq 'local')) {
            & (Join-Path $PSScriptRoot 'Start-LocalAssistant.ps1')
        }
    }
    Start-Process $address
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'RLCD Desktop Assistant') | Out-Null
    exit 1
} finally {
    if ($locked) { $launchGate.ReleaseMutex() }
    if ($launchGate) { $launchGate.Dispose() }
}
