param(
    [string]$OutputDir = '',
    [switch]$IncludeRuntime,
    [switch]$IncludeModels,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $OutputDir) { $OutputDir = Join-Path $root 'dist\DictPortable' }
$goExe = 'C:\Program Files\Go\bin\go.exe'
if (-not (Test-Path $goExe)) { $goExe = (Get-Command go -ErrorAction Stop).Source }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
if (-not (Test-Path -LiteralPath (Join-Path $root 'assets\dict.ico'))) { & (Join-Path $root 'scripts\generate-icon.ps1') }
if (-not $SkipBuild) {
    & $goExe build -trimpath -ldflags '-H=windowsgui -s -w' -o (Join-Path $OutputDir 'dict.exe') ./cmd/dict
    if ($LASTEXITCODE -ne 0) { throw 'Go build failed' }
}

if ($IncludeModels) {
    $srcModels = Join-Path $root 'models'
    if (-not (Test-Path (Join-Path $srcModels 'en-zh\model.bin'))) { throw '本地模型尚未下载，请先运行 setup-windows.ps1' }
    foreach ($d in @('en-zh', 'ja-zh')) {
        $dst = Join-Path $OutputDir "models\$d"
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        Copy-Item -Path (Join-Path $srcModels "$d\*") -Destination $dst -Recurse -Force
    }
}

if ($IncludeRuntime) {
    $pyRuntime = Join-Path $root '.runtime\python'
    if (-not (Test-Path (Join-Path $pyRuntime 'python.exe'))) { throw '未找到 .runtime\python，请先运行 setup-windows.ps1' }
    $dstRuntime = Join-Path $OutputDir 'runtime\python'
    New-Item -ItemType Directory -Force -Path $dstRuntime | Out-Null
    & robocopy $pyRuntime $dstRuntime /MIR /R:2 /W:1 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "运行时复制失败（robocopy=$LASTEXITCODE）" }
    $global:LASTEXITCODE = 0
}

Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination $OutputDir -Force
Copy-Item -LiteralPath (Join-Path $root 'glossary.example.json') -Destination $OutputDir -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $OutputDir -Force
Copy-Item -LiteralPath (Join-Path $root 'assets\dict.ico') -Destination (Join-Path $OutputDir 'dict.ico') -Force
& (Join-Path $root 'scripts\build-client.ps1') -OutputExe (Join-Path $OutputDir 'DictClient.exe') -IconPath (Join-Path $OutputDir 'dict.ico')
if ($LASTEXITCODE -ne 0) { throw '桌面客户端构建失败' }
Copy-Item -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Destination $OutputDir -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $OutputDir -Force
Write-Host "便携包已生成：$OutputDir" -ForegroundColor Green
