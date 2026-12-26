param(
    [string]$Root = (Resolve-Path "$PSScriptRoot\..").Path,
    [switch]$SkipModels,
    [switch]$SkipPackage
)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path $Root).Path
$runtimeDir = Join-Path $Root '.runtime\python'
$python = Join-Path $runtimeDir 'python.exe'
$goExe = 'C:\Program Files\Go\bin\go.exe'
if (-not (Test-Path $goExe)) { $goExe = (Get-Command go -ErrorAction Stop).Source }

function Test-RuntimeReady {
    if (-not (Test-Path $python)) { return $false }
    & $python -c "import sys,ctranslate2,sentencepiece; assert sys.version_info[:2]==(3,12); assert ctranslate2.__version__=='4.4.0'" 2>$null
    return ($LASTEXITCODE -eq 0)
}

if (-not (Test-RuntimeReady)) {
    $cache = Join-Path $Root '.runtime'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $installer = Join-Path $cache 'python-3.12.10-amd64.exe'
    if (-not (Test-Path $installer)) {
        Write-Host '下载官方 CPython 3.12.10…'
        Invoke-WebRequest -Uri 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-amd64.exe' -OutFile $installer -UseBasicParsing
    }
    Write-Host '安装隔离的 Python 3.12 运行时到 .runtime\python（不修改系统 PATH）…'
    $args = @('/quiet', "TargetDir=$runtimeDir", 'InstallAllUsers=0', 'PrependPath=0', 'Include_test=0', 'Include_launcher=0', 'AssociateFiles=0', 'Shortcuts=0', 'Include_doc=0')
    $p = Start-Process -FilePath $installer -ArgumentList $args -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Python 安装失败，退出码 $($p.ExitCode)" }
}

# Remove dist-info residue from interrupted old CTranslate2 installs before installing pinned versions.
$sitePackages = Join-Path $runtimeDir 'Lib\site-packages'
if (Test-Path $sitePackages) {
    Get-ChildItem -LiteralPath $sitePackages -Force | Where-Object { $_.Name -like '~translate2*' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host '安装已验证依赖组合（Python 3.12 + CTranslate2 4.4.0）…'
& $python -m pip install --disable-pip-version-check --no-warn-script-location --retries 5 --timeout 90 --index-url https://pypi.org/simple "setuptools==80.9.0" "ctranslate2==4.4.0" "sentencepiece==0.2.3" "psutil==7.2.2"
if ($LASTEXITCODE -ne 0) { throw 'Python 依赖安装失败（可检查网络或稍后重试）' }

if (-not $SkipModels) {
    Write-Host '下载并逐文件 SHA-256 校验离线翻译模型（共约 160 MB）…'
    & $python (Join-Path $Root 'scripts\download_models.py') --root $Root
    if ($LASTEXITCODE -ne 0) { throw '模型下载或校验失败' }
}

Write-Host '构建 Windows 图形模式可执行文件…'
Push-Location $Root
try {
    & $goExe build -trimpath -ldflags '-H=windowsgui -s -w' -o (Join-Path $Root 'dist\dict.exe') ./cmd/dict
    if ($LASTEXITCODE -ne 0) { throw 'Go 构建失败' }
} finally { Pop-Location }

if (-not $SkipPackage) {
    & (Join-Path $Root 'scripts\package-windows.ps1') -SkipBuild -IncludeModels -IncludeRuntime
    & (Join-Path $Root 'scripts\install-shortcut.ps1') -AppDir (Join-Path $Root 'dist\DictPortable')
}
Write-Host "`n安装完成。推荐桌面快捷方式或双击客户端：" -ForegroundColor Green
Write-Host "  $(Join-Path $Root 'dist\DictPortable\DictClient.exe')"
Write-Host "  关闭客户端窗口即自动停止全部后台服务。"
