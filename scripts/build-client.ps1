param(
    [string]$OutputExe = (Resolve-Path "$PSScriptRoot\.." | ForEach-Object { Join-Path $_.Path 'dist\DictPortable\DictClient.exe' }),
    [string]$IconPath = (Resolve-Path "$PSScriptRoot\.." | ForEach-Object { Join-Path $_.Path 'assets\dict.ico' })
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not (Test-Path -LiteralPath $IconPath)) { & (Join-Path $root 'scripts\generate-icon.ps1') -OutputIco $IconPath }

$cscCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) { throw '未找到系统自带的 .NET Framework C# 编译器 csc.exe' }

New-Item -ItemType Directory -Force -Path (Split-Path $OutputExe -Parent) | Out-Null
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /utf8output "/win32icon:$IconPath" /reference:System.dll /reference:System.Core.dll /reference:System.Windows.Forms.dll /reference:System.Management.dll "/out:$OutputExe" (Join-Path $root 'client\DictClient.cs')
if ($LASTEXITCODE -ne 0) { throw 'DictClient.exe 编译失败' }
Write-Host "Client host built: $OutputExe" -ForegroundColor Green
