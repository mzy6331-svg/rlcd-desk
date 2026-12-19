param([switch]$Console, [switch]$Background)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-SystemProxy.ps1')
$assistantFile = Join-Path $projectRoot '.local\assistant.json'
if ((Test-Path -LiteralPath $assistantFile) -and ((Get-Content -LiteralPath $assistantFile -Raw -Encoding UTF8 | ConvertFrom-Json).chatMode -eq 'local')) {
    & (Join-Path $PSScriptRoot 'Start-LocalAssistant.ps1')
}
$dotnetPath = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$appPath = Join-Path $projectRoot 'src\Desk.Bridge\bin\Debug\net10.0-windows\Desk.Bridge.dll'
if (-not (Test-Path -LiteralPath $appPath)) { & (Join-Path $PSScriptRoot 'Build.ps1') }
$env:DOTNET_ROOT = Split-Path -Parent $dotnetPath
if (-not $env:USERPROFILE) { $env:USERPROFILE = [Environment]::GetFolderPath('UserProfile') }
$codexCommand = Get-Command codex.exe -ErrorAction SilentlyContinue
if (-not $codexCommand) {
    $codexDirectory = Join-Path $env:USERPROFILE 'AppData\Local\OpenAI\Codex\bin'
    $codexBinary = Get-ChildItem -LiteralPath $codexDirectory -Filter codex.exe -Recurse -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($codexBinary) { $env:PATH = $codexBinary.DirectoryName + ';' + $env:PATH }
}
Push-Location $projectRoot
try {
    if ($Background) {
        $appProcess = Start-Process -FilePath $dotnetPath -ArgumentList @(('"' + $appPath + '"'), '--root', ('"' + $projectRoot + '"'), '--no-tray') -WorkingDirectory $projectRoot -WindowStyle Hidden -RedirectStandardOutput (Join-Path $projectRoot '.local\bridge.stdout.log') -RedirectStandardError (Join-Path $projectRoot '.local\bridge.stderr.log') -PassThru
        $appProcess.Id | Set-Content -LiteralPath (Join-Path $projectRoot '.local\bridge.pid')
        Write-Host ('桌面助手已启动，PID ' + $appProcess.Id)
    }
    elseif ($Console) { & $dotnetPath $appPath --root $projectRoot --no-tray }
    else { & $dotnetPath $appPath --root $projectRoot }
} finally { Pop-Location }
