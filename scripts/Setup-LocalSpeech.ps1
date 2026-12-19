param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$basePython = Join-Path $projectRoot '.tools\voice-python\Scripts\python.exe'
$environmentRoot = Join-Path $projectRoot '.tools\local-speech-python'
$python = Join-Path $environmentRoot 'Scripts\python.exe'
$speechRoot = Join-Path $projectRoot '.tools\local-speech'
$modelsRoot = Join-Path $speechRoot 'models'
$modelName = 'sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17'
$modelDirectory = Join-Path $modelsRoot $modelName
$archiveName = $modelName + '.tar.bz2'
$sourceUrl = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/' + $archiveName

if (-not (Test-Path -LiteralPath $basePython)) { throw 'The existing project Python 3.12 environment was not found.' }
if (-not (Test-Path -LiteralPath $python)) {
    & $basePython -m venv $environmentRoot
    if ($LASTEXITCODE -ne 0) { throw 'Creating the local speech environment failed.' }
}
& $python -m pip install --disable-pip-version-check --only-binary=:all: --index-url https://pypi.org/simple -r (Join-Path $PSScriptRoot 'requirements-local-speech.txt')
if ($LASTEXITCODE -ne 0) { throw 'Installing CPU speech dependencies failed.' }
& $python -c 'import sherpa_onnx,numpy; print("CPU speech dependencies ready:",sherpa_onnx.__version__,numpy.__version__)'
if ($LASTEXITCODE -ne 0) { throw 'CPU speech dependency import failed.' }
New-Item -ItemType Directory -Force -Path $modelsRoot | Out-Null
if (Test-Path -LiteralPath $modelDirectory) {
    foreach ($name in @('model.int8.onnx','tokens.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $modelDirectory $name))) { throw 'An existing incomplete model directory was found; it was not overwritten.' }
    }
    Write-Host ('Existing model kept: ' + $modelDirectory)
    return
}

$archive = Join-Path $speechRoot $archiveName
$publishedDigest = $null
try {
    $release = Invoke-RestMethod 'https://api.github.com/repos/k2-fsa/sherpa-onnx/releases/tags/asr-models' -Headers @{'User-Agent'='RLCD-LocalSpeech-Setup'}
    $asset = $release.assets | Where-Object { $_.name -eq $archiveName } | Select-Object -First 1
    if ($asset.digest -match '^sha256:([0-9a-fA-F]{64})$') { $publishedDigest = $Matches[1].ToLowerInvariant() }
} catch { Write-Host 'Published GitHub digest unavailable; the official source and local SHA256 will be recorded.' }

Write-Host 'Downloading the official SenseVoice int8 model (about 156 MiB compressed)...'
Invoke-WebRequest -Uri $sourceUrl -OutFile ($archive + '.partial') -TimeoutSec 600 -UseBasicParsing
$archiveHash = (Get-FileHash -LiteralPath ($archive + '.partial') -Algorithm SHA256).Hash.ToLowerInvariant()
if ($publishedDigest -and $archiveHash -ne $publishedDigest) { throw 'Model archive SHA256 did not match the published GitHub digest. The file was not extracted.' }
Move-Item -LiteralPath ($archive + '.partial') -Destination $archive -Force

# Extract only regular model files within a fresh staging directory. Never overwrite
# an existing installation, follow archive links or allow paths outside this model.
$staging = Join-Path $modelsRoot ('.staging-' + [Guid]::NewGuid().ToString('N'))
$extract = @'
import pathlib,sys,tarfile
archive,destination,expected=sys.argv[1:]
base=pathlib.Path(destination).resolve()
base.mkdir()
with tarfile.open(archive, 'r:bz2') as package:
    entries=package.getmembers()
    if len(entries)>1000 or sum(entry.size for entry in entries if entry.isfile())>1024*1024*1024:
        raise ValueError('Unexpected model archive size')
    for entry in entries:
        path=pathlib.PurePosixPath(entry.name)
        if path.is_absolute() or not path.parts or path.parts[0]!=expected or '..' in path.parts or chr(92) in entry.name or ':' in entry.name:
            raise ValueError('Unsafe archive path')
        if not (entry.isdir() or entry.isfile()):
            raise ValueError('Archive links and special files are not allowed')
        if not (base/pathlib.Path(*path.parts)).resolve().is_relative_to(base):
            raise ValueError('Archive path escapes staging')
    package.extractall(base, members=entries, filter='data')
model=base/expected
for name in ('model.int8.onnx','tokens.txt'):
    if not (model/name).is_file():
        raise ValueError('Required model file missing')
'@
& $python -c $extract $archive $staging $modelName
if ($LASTEXITCODE -ne 0) { throw 'Safe model extraction failed. The existing installation was not modified.' }
Move-Item -LiteralPath (Join-Path $staging $modelName) -Destination $modelDirectory
Remove-Item -LiteralPath $staging
$manifest = @{
    model=$modelName; source=$sourceUrl; downloadedAt=[DateTimeOffset]::UtcNow.ToString('O')
    archiveSha256=$archiveHash; publishedSha256=$publishedDigest; publishedDigestVerified=[bool]$publishedDigest
    modelSha256=(Get-FileHash -LiteralPath (Join-Path $modelDirectory 'model.int8.onnx') -Algorithm SHA256).Hash.ToLowerInvariant()
    tokensSha256=(Get-FileHash -LiteralPath (Join-Path $modelDirectory 'tokens.txt') -Algorithm SHA256).Hash.ToLowerInvariant()
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $modelDirectory 'download-manifest.json') -Encoding UTF8
Write-Host ('Offline CPU model ready: ' + $modelDirectory)
Write-Host 'No speech server was started.'
