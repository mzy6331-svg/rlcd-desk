$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $projectRoot '.tools\dotnet-install.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $installer) | Out-Null
Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
& $installer -Version '10.0.401' -InstallDir (Join-Path $projectRoot '.tools\dotnet') -NoPath
if ($LASTEXITCODE -ne 0) { throw '.NET 安装失败。' }
& (Join-Path $PSScriptRoot 'Build.ps1') -Test
