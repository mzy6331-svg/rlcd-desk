param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dataDirectory = Join-Path $projectRoot '.local'
New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null
$startupGate = [Threading.Mutex]::new($false, 'Local\RLCD.LocalAssistant.Start')
$startupLocked = $false
$localHttp = $null
try {
    try { $startupLocked = $startupGate.WaitOne(60000) }
    catch [Threading.AbandonedMutexException] { $startupLocked = $true }
    if (-not $startupLocked) { throw 'The local assistant is still starting. Please try again shortly.' }
    Add-Type -AssemblyName System.Net.Http
    $httpHandler = [Net.Http.HttpClientHandler]::new()
    $httpHandler.UseProxy = $false
    $httpHandler.AllowAutoRedirect = $false
    $localHttp = [Net.Http.HttpClient]::new($httpHandler)
    $localHttp.Timeout = [Threading.Timeout]::InfiniteTimeSpan
    function Read-LocalJson([string]$Address, [int]$TimeoutMilliseconds = 1000) {
        $requestStop = [Threading.CancellationTokenSource]::new($TimeoutMilliseconds)
        $response = $null
        try {
            $response = $localHttp.GetAsync($Address, $requestStop.Token).GetAwaiter().GetResult()
            $response.EnsureSuccessStatusCode() | Out-Null
            return ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json)
        } catch { return $null }
        finally { if ($response) { $response.Dispose() }; $requestStop.Dispose() }
    }
    $modelAddress = 'http://127.0.0.1:1234/v1/models'
    $models = Read-LocalJson $modelAddress
    $modelReady = @($models.data | Where-Object { $_.id -eq 'xiaodoubao-local' }).Count -gt 0
    if (-not $modelReady) {
        $lmsCommand = Get-Command lms.exe -ErrorAction SilentlyContinue
        if (-not $lmsCommand) { $lmsCommand = Get-Command lms -ErrorAction SilentlyContinue }
        $lmsPath = if ($lmsCommand) { $lmsCommand.Source } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.lmstudio\bin\lms.exe' }
        if (-not (Test-Path -LiteralPath $lmsPath)) { throw 'LM Studio CLI was not found. Install LM Studio and its lms CLI first.' }
        $lmsLog = Join-Path $dataDirectory 'local-lms.log'
        function Invoke-LocalLms([string[]]$Arguments) {
            $priorErrorPreference = $ErrorActionPreference
            try {
                # Native stderr can contain progress even on success in Windows PowerShell.
                $ErrorActionPreference = 'Continue'
                & $lmsPath @Arguments 2>&1 | Out-File -LiteralPath $lmsLog -Append -Encoding UTF8
                $lmsExitCode = $LASTEXITCODE
            } finally { $ErrorActionPreference = $priorErrorPreference }
            if ($lmsExitCode -ne 0) { throw 'LM Studio could not prepare the local model. See .local\local-lms.log. No models were unloaded or downloaded.' }
        }
        if ($null -eq $models) {
            Invoke-LocalLms -Arguments @('daemon', 'up')
            Invoke-LocalLms -Arguments @('server', 'start', '--port', '1234', '--bind', '127.0.0.1')
            $models = Read-LocalJson $modelAddress
            $modelReady = @($models.data | Where-Object { $_.id -eq 'xiaodoubao-local' }).Count -gt 0
        }
        if (-not $modelReady) {
            Write-Host 'Loading the existing local Qwen model...'
            Invoke-LocalLms -Arguments @('load', 'qwen/qwen3.5-9b', '--identifier', 'xiaodoubao-local', '--context-length', '16384', '--gpu', 'max', '--parallel', '1', '--yes')
            if ($null -eq (Read-LocalJson $modelAddress)) {
                Invoke-LocalLms -Arguments @('server', 'start', '--port', '1234', '--bind', '127.0.0.1')
            }
        }
        $models = Read-LocalJson $modelAddress
        if (@($models.data | Where-Object { $_.id -eq 'xiaodoubao-local' }).Count -eq 0) { throw 'The local model is not ready at 127.0.0.1:1234. See .local\local-lms.log.' }
    }
    $asrAddress = 'http://127.0.0.1:8766/health'
    $asrHealth = Read-LocalJson $asrAddress
    if ($asrHealth.ready -ne $true -or $asrHealth.model -ne 'SenseVoiceSmall-int8') {
        $python = Join-Path $projectRoot '.tools\local-speech-python\Scripts\python.exe'
        $asrScript = Join-Path $PSScriptRoot 'local_asr.py'
        $modelDirectory = Join-Path $projectRoot '.tools\local-speech\models\sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17'
        foreach ($dependency in @($python, $asrScript, (Join-Path $modelDirectory 'model.int8.onnx'), (Join-Path $modelDirectory 'tokens.txt'))) {
            if (-not (Test-Path -LiteralPath $dependency)) { throw 'Local speech dependencies are missing. Run scripts\Setup-LocalSpeech.ps1 first; this launcher does not download them.' }
        }
        if (Get-NetTCPConnection -LocalPort 8766 -State Listen -ErrorAction SilentlyContinue) { throw 'Port 8766 is occupied by an unrecognized speech service. It was not stopped or replaced.' }
        $asrProcess = Start-Process -FilePath $python -ArgumentList @(('"' + $asrScript + '"'), '--model-dir', ('"' + $modelDirectory + '"'), '--port', '8766') -WorkingDirectory $projectRoot -WindowStyle Hidden -RedirectStandardOutput (Join-Path $dataDirectory 'local-asr.log') -RedirectStandardError (Join-Path $dataDirectory 'local-asr.err') -PassThru
        $asrProcess.Id | Set-Content -LiteralPath (Join-Path $dataDirectory 'local-asr.pid') -Encoding ASCII
        $asrWait = [Diagnostics.Stopwatch]::StartNew()
        $asrReady = $false
        while ($asrWait.Elapsed.TotalSeconds -lt 20) {
            $remaining = [Math]::Max(1, [int](20000 - $asrWait.Elapsed.TotalMilliseconds))
            $asrHealth = Read-LocalJson $asrAddress ([Math]::Min(1000, $remaining))
            if ($asrHealth.ready -eq $true -and $asrHealth.model -eq 'SenseVoiceSmall-int8') { $asrReady = $true; break }
            if ($asrProcess.HasExited) { throw 'The local speech service exited. See .local\local-asr.err.' }
            $remaining = 20000 - $asrWait.Elapsed.TotalMilliseconds
            if ($remaining -gt 0) { Start-Sleep -Milliseconds ([Math]::Min(200, [int]$remaining)) }
        }
        if (-not $asrReady) { throw 'Local speech did not become ready within 20 seconds. See .local\local-asr.err.' }
    }
    Write-Host 'Local assistant ready: resident model and offline speech recognition.'
} finally {
    if ($localHttp) { $localHttp.Dispose() }
    if ($startupLocked) { $startupGate.ReleaseMutex() }
    $startupGate.Dispose()
}
