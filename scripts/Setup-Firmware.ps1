param([string]$Python = 'C:\Users\mzy63\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-SystemProxy.ps1')
$env:IDF_PATH = Join-Path $projectRoot '.tools\esp-idf'
$env:IDF_TOOLS_PATH = Join-Path $projectRoot '.tools\espressif'
$env:PYTHONUTF8 = '1'
$env:IDF_GITHUB_ASSETS = 'dl.espressif.com/github_assets'
if (-not (Test-Path -LiteralPath $Python)) { throw '请通过 -Python 指定 Python 3.10–3.13 的路径。' }
if (-not (Test-Path -LiteralPath (Join-Path $env:IDF_PATH '.git'))) {
    git clone --branch v5.5.2 --depth 1 --recursive --shallow-submodules https://github.com/espressif/esp-idf.git $env:IDF_PATH
    if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF 下载未完成，可以重新运行此脚本。' }
}
git -C $env:IDF_PATH submodule update --init --recursive --depth 1
if ($LASTEXITCODE -ne 0) { throw 'ESP-IDF 子模块下载未完成。' }
& $Python (Join-Path $env:IDF_PATH 'tools\idf_tools.py') install --targets=esp32s3
if ($LASTEXITCODE -ne 0) { throw '固件编译工具安装失败。' }
& $Python (Join-Path $env:IDF_PATH 'tools\idf_tools.py') install-python-env --features=core
if ($LASTEXITCODE -ne 0) { throw '固件 Python 环境安装失败。' }
$usbPython = Join-Path $env:IDF_TOOLS_PATH 'python_env\idf5.5_py3.12_env\Scripts\python.exe'
& $usbPython -m pip install -r (Join-Path $PSScriptRoot 'requirements-usb.txt')
if ($LASTEXITCODE -ne 0) { throw 'USB 连接依赖安装失败。' }
Write-Host 'ESP-IDF 5.5.2 已安装在项目 .tools 文件夹。'
