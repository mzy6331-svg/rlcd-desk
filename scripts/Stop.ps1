$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$record = Join-Path $projectRoot '.local\bridge.pid'
if (-not (Test-Path -LiteralPath $record)) { Write-Host '没有记录后台进程。'; exit 0 }
$bridgePid = [int](Get-Content -LiteralPath $record -Raw)
$processInfo = Get-CimInstance Win32_Process -Filter ("ProcessId=" + $bridgePid)
if (-not $processInfo) { Write-Host '后台进程已经退出。'; exit 0 }
$expectedExe = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if ($processInfo.ExecutablePath -ne $expectedExe -or $processInfo.CommandLine -notlike '*Desk.Bridge.dll*') { throw 'PID 已被其他进程使用，已停止操作。' }
Stop-Process -Id $bridgePid
Write-Host '已停止本项目后台程序。'
