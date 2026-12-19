param([Parameter(Mandatory=$true)][ValidatePattern('^COM[0-9]+$')][string]$Port, [switch]$BackupFlash)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$python = Join-Path $projectRoot '.tools\espressif\python_env\idf5.5_py3.12_env\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) { throw '请先安装固件工具链。' }
$env:PYTHONUTF8 = '1'
& $python -m esptool --chip esp32s3 --port $Port --baud 115200 flash_id
if ($LASTEXITCODE -ne 0) { throw '开发板识别失败，停止后续操作。' }
if ($BackupFlash) {
    $backupDirectory = Join-Path $projectRoot '.local\backups'
    New-Item -ItemType Directory -Force -Path $backupDirectory | Out-Null
    $name = 'factory-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $Port + '.bin'
    $backupPath = Join-Path $backupDirectory $name
    if (Test-Path -LiteralPath $backupPath) { throw '备份文件已存在，未覆盖。' }
    & $python -m esptool --chip esp32s3 --port $Port --baud 460800 read_flash 0 ALL $backupPath
    if ($LASTEXITCODE -ne 0) { throw 'Flash 备份未完成，不应继续烧录。' }
    $file = Get-Item -LiteralPath $backupPath
    if ($file.Length -ne 16MB) { throw '备份容量与预期 16 MB 不同，请核实实际板卡，不应继续烧录。' }
    $hash = (Get-FileHash -LiteralPath $backupPath -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($backupPath + '.sha256', $hash + '  ' + $name + [Environment]::NewLine)
    Write-Host ('原有 Flash 已备份：' + $backupPath)
}
