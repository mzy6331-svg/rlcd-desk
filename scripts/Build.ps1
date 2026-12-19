param([switch]$Test)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnetPath = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetPath)) { throw '缺少项目 .NET SDK，请先运行 scripts\Setup.ps1。' }
$env:DOTNET_ROOT = Split-Path -Parent $dotnetPath
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools\nuget'
$previousAppData = $env:APPDATA
$env:APPDATA = Join-Path $projectRoot '.tools\build-appdata'
New-Item -ItemType Directory -Force -Path $env:APPDATA | Out-Null
Push-Location $projectRoot
try {
    $projects = @('src\Desk.Bridge\Desk.Bridge.csproj', 'src\Desk.Temperature\Desk.Temperature.csproj')
    if ($Test) { $projects += 'tests\Desk.Tests\Desk.Tests.csproj' }
    foreach ($project in $projects) {
        & $dotnetPath restore $project --configfile (Join-Path $projectRoot 'NuGet.Config') --ignore-failed-sources -p:NuGetAudit=false
        if ($LASTEXITCODE -ne 0) { throw "依赖还原失败：$project" }
        & $dotnetPath build $project -c Debug --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw "编译失败：$project" }
    }
    if ($Test) {
        & $dotnetPath 'tests\Desk.Tests\bin\Debug\net10.0\Desk.Tests.dll'
        if ($LASTEXITCODE -ne 0) { throw '核心测试失败。' }
    }
} finally { Pop-Location; $env:APPDATA = $previousAppData }
