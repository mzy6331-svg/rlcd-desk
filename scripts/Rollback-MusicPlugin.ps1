$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$record = Get-Content -LiteralPath (Join-Path $projectRoot '.local\music-plugin-install.json') -Raw | ConvertFrom-Json
if (Get-Process cloudmusic -ErrorAction SilentlyContinue) { throw '请先完全退出网易云，再执行回退。' }
$dllPath = [IO.Path]::GetFullPath((Join-Path $record.musicRoot 'msimg32.dll'))
if ([IO.Path]::GetDirectoryName($dllPath) -ne [IO.Path]::GetFullPath($record.musicRoot)) { throw '安装记录路径不合法。' }
if ($record.createdDll -and (Test-Path -LiteralPath $dllPath)) {
    if ((Get-FileHash -LiteralPath $dllPath -Algorithm SHA256).Hash -ne $record.dllSha256) { throw '加载器已发生变化，停止回退。' }
    Remove-Item -LiteralPath $dllPath
}
$pluginRoot = [IO.Path]::GetFullPath($record.pluginRoot)
if ([IO.Path]::GetFileName($pluginRoot) -ne 'rlcd-desk') { throw '插件路径不合法。' }
$disabledPath = $pluginRoot + '.disabled-' + [DateTime]::Now.ToString('yyyyMMddHHmmss')
# Rename only our manifest to disable loading; preserve files for investigation.
if (Test-Path -LiteralPath (Join-Path $pluginRoot 'manifest.json')) { Rename-Item -LiteralPath (Join-Path $pluginRoot 'manifest.json') -NewName 'manifest.disabled.json' }
Write-Host '已禁用本项目插件并撤销本项目新增的加载器。用户原有插件未删除。'
