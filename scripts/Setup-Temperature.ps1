$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-SystemProxy.ps1')
$driverKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO'
if (-not (Test-Path -LiteralPath $driverKey)) {
    $installer = Join-Path $projectRoot '.tools\PawnIO_setup_2.2.0.exe'
    $expectedHash = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'
    if (-not (Test-Path -LiteralPath $installer)) {
        Invoke-WebRequest -Uri 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe' -OutFile $installer -TimeoutSec 180
    }
    if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $expectedHash -or (Get-AuthenticodeSignature -LiteralPath $installer).Status -ne 'Valid') {
        throw '温度驱动校验失败，已停止安装。请重新从官方发布下载。'
    }
    Write-Host '正在安装官方温度驱动，请允许 Windows 管理员授权。'
    $setup = Start-Process -FilePath $installer -ArgumentList @('-install','-silent') -Verb RunAs -WindowStyle Hidden -PassThru -Wait
    if ($setup.ExitCode -eq 3010) { throw '驱动安装完成，需要重启电脑后再启用温度。' }
    if ($setup.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $driverKey)) { throw '温度驱动未完成安装，请重试。' }
}
$settings = Get-Content -LiteralPath (Join-Path $projectRoot '.local\settings.json') -Raw | ConvertFrom-Json
$address = 'http://127.0.0.1:' + $settings.port
try { $null = Invoke-RestMethod -Uri "$address/api/health" -TimeoutSec 3 }
catch { & (Join-Path $PSScriptRoot 'Start.ps1') -Background; Start-Sleep -Seconds 3 }
$result = Invoke-RestMethod -Uri "$address/api/temperature/enable" -Method Post -Headers @{'X-Desk-Client'='preview'} -ContentType 'application/json' -Body '{}'
Write-Host $result.status
