param([string]$Port, [switch]$Flash, [switch]$Monitor, [ValidateSet('selftest','usb')][string]$Mode = 'selftest')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$physicalFirmware = (Join-Path $projectRoot 'firmware').Replace('\', '/')
. (Join-Path $PSScriptRoot 'Use-SystemProxy.ps1')
# Xtensa's Windows linker cannot locate its libraries through this Chinese path.
# A reversible drive alias keeps the files in the existing workspace.
$alias = 'R:'
if (Test-Path ($alias + '\')) {
    if (-not ('DeskDriveMapping' -as [type])) {
        Add-Type 'using System.Text; using System.Runtime.InteropServices; public static class DeskDriveMapping { [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern uint QueryDosDevice(string name, StringBuilder target, int length); }'
    }
    $mapping = [Text.StringBuilder]::new(4096)
    [void][DeskDriveMapping]::QueryDosDevice($alias, $mapping, $mapping.Capacity)
    if ($mapping.ToString() -ne ('\??\' + $projectRoot)) {
        throw 'R: 已被其他用途占用。请调整脚本中的 alias 为一个空闲盘符。'
    }
} else {
    & subst.exe $alias $projectRoot
    if ($LASTEXITCODE -ne 0) { throw '无法创建项目编译盘符。' }
}
$projectRoot = $alias + '\'
$env:IDF_PATH = Join-Path $projectRoot '.tools\esp-idf'
$env:IDF_TOOLS_PATH = Join-Path $projectRoot '.tools\espressif'
$env:PYTHONUTF8 = '1'
$idfPython = Join-Path $env:IDF_TOOLS_PATH 'python_env\idf5.5_py3.12_env\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $idfPython)) { throw '请先运行 scripts\Setup-Firmware.ps1。' }
& $idfPython (Join-Path $env:IDF_PATH 'tools\idf_tools.py') install --targets=esp32s3
if ($LASTEXITCODE -ne 0) { throw '无法登记 ESP32-S3 编译工具。' }
$exports = & $idfPython (Join-Path $env:IDF_PATH 'tools\idf_tools.py') export --format key-value
if ($LASTEXITCODE -ne 0) { throw '固件工具环境不完整。' }
foreach ($line in $exports) {
    if ($line -match '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') {
        $name=$Matches[1]; $value=$Matches[2].Replace('%PATH%', $env:PATH).Replace('$PATH', $env:PATH)
        [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    }
}
if (($Flash -or $Monitor) -and -not $Port) { throw '烧录或监视必须明确指定 -Port COM号。' }
# idf.py resolves SUBST back to the Unicode directory. Direct CMake/Ninja keeps
# the ASCII alias through compile, linker-script generation and objdump.
$outputName = if ($Mode -eq 'selftest') { 'firmware-out' } else { 'firmware-out-usb' }
$buildPath = Join-Path $projectRoot ('.tools\' + $outputName)
& cmake -S (Join-Path $projectRoot 'firmware') -B $buildPath -G Ninja "-DPYTHON=$idfPython" -DPYTHON_DEPS_CHECKED=1 -DESP_PLATFORM=1 -DIDF_TARGET=esp32s3 "-DDESK_MODE=$Mode" "-DDESK_REAL_FIRMWARE_DIR=$physicalFirmware"
if ($LASTEXITCODE -ne 0) { throw '固件配置失败。' }
& cmake --build $buildPath --parallel 8
if ($LASTEXITCODE -ne 0) { throw '固件编译失败。' }
Push-Location $buildPath
try {
    if ($Flash) {
        & $idfPython -m esptool --chip esp32s3 --port $Port --baud 460800 --before default_reset --after hard_reset write_flash '@flash_args'
        if ($LASTEXITCODE -ne 0) { throw '烧录未完成。' }
    }
    if ($Monitor) {
        $elfName = if ($Mode -eq 'selftest') { 'rlcd_desk_selftest.elf' } else { 'rlcd_desk_usb.elf' }
        & $idfPython -m esp_idf_monitor -p $Port -b 115200 --target esp32s3 (Join-Path $buildPath $elfName)
    }
} finally { Pop-Location }
