param([string]$MusicDirectory = 'F:\网易云音乐', [string]$PluginData = 'C:\betterncm')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$musicRoot = (Resolve-Path -LiteralPath $MusicDirectory).Path
$executable = Join-Path $musicRoot 'cloudmusic.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw '指定目录中没有 cloudmusic.exe。' }
$reader = [IO.BinaryReader]::new([IO.File]::OpenRead($executable))
try { $reader.BaseStream.Position = 0x3c; $pe = $reader.ReadInt32(); $reader.BaseStream.Position = $pe + 4; $machine = $reader.ReadUInt16() } finally { $reader.Dispose() }
if ($machine -ne 0x8664) { throw '当前安装脚本仅处理已验证下载的 x64 加载器，检测到其他架构。' }
$dll = Join-Path $projectRoot '.tools\BetterNCMII.dll'
$expectedHash = 'A7C77AF418D7940E63FAA58EA036FBA1F4BAAD497947109EA52ED78C8E86608F'
if (-not (Test-Path -LiteralPath $dll) -or (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -ne $expectedHash) { throw '加载器不存在或校验失败，请重新获取官方 1.3.4 x64 发布文件。' }
$targetDll = Join-Path $musicRoot 'msimg32.dll'
if ((Test-Path -LiteralPath $targetDll) -and (Get-FileHash -LiteralPath $targetDll -Algorithm SHA256).Hash -ne $expectedHash) { throw '已有其他 msimg32.dll，已停止，避免覆盖现有软件或插件。' }
$config = Get-Content -LiteralPath (Join-Path $projectRoot '.local\settings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$pluginRoot = [IO.Path]::GetFullPath((Join-Path $PluginData 'plugins_dev\rlcd-desk'))
New-Item -ItemType Directory -Force -Path $pluginRoot | Out-Null
foreach ($name in @('manifest.json','plugin.js','THIRD_PARTY.md','LICENSE')) { Copy-Item -LiteralPath (Join-Path $projectRoot ('plugins\netease\' + $name)) -Destination (Join-Path $pluginRoot $name) -Force }
$url = 'ws://127.0.0.1:' + $config.port + '/ws/music?token=' + $config.pluginToken
$js = 'window.RLCD_DESK_CONFIG = ' + (@{url=$url} | ConvertTo-Json -Compress) + ';'
[IO.File]::WriteAllText((Join-Path $pluginRoot 'config.js'), $js, [Text.UTF8Encoding]::new($false))
# BetterNCM's native startup hook runs even when its JS plugin loader fails
# (for example ERR_NETWORK_CHANGED while fetching the loader configuration).
# Bundle local files so this recovery path itself needs no HTTP request.
$connector = Get-Content -LiteralPath (Join-Path $projectRoot 'plugins\netease\plugin.js') -Raw -Encoding UTF8
$startup = "(function () {`nif (location.pathname !== '/pub/app.html') return;`nconst plugin = undefined;`n" + $js + "`n" + $connector + "`n})();`n"
# The native hook converts through the Windows code page before evaluating UTF-8.
# Keep its source ASCII; JavaScript restores the original UTF-16 string values.
$startup = [regex]::Replace($startup, '[^\x00-\x7F]', { param($match) '\u{0:X4}' -f [int][char]$match.Value })
[IO.File]::WriteAllText((Join-Path $pluginRoot 'startup_script.js'), $startup, [Text.UTF8Encoding]::new($false))
$createdDll = -not (Test-Path -LiteralPath $targetDll)
if ($createdDll) { Copy-Item -LiteralPath $dll -Destination $targetDll }
$priorRecord = Join-Path $projectRoot '.local\music-plugin-install.json'
if (Test-Path -LiteralPath $priorRecord) {
    $prior = Get-Content -LiteralPath $priorRecord -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($prior.musicRoot -eq $musicRoot -and $prior.createdDll -and $prior.dllSha256 -eq $expectedHash) { $createdDll = $true }
}
@{musicRoot=$musicRoot;pluginRoot=$pluginRoot;createdDll=$createdDll;dllSha256=$expectedHash;installedAt=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $projectRoot '.local\music-plugin-install.json') -Encoding utf8
Write-Host '插件文件已安装。没有重启网易云。请完全退出网易云（包括托盘），再打开并播放一首歌曲。'
Write-Host ('插件目录：' + $pluginRoot)
