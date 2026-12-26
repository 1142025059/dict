param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

$cscCandidates = @(
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'),
    (Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe')
)
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $csc) {
    throw '未找到 .NET Framework 4.x 的 csc.exe。'
}

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$sources = @(
    'src\Program.cs',
    'src\MainForm.cs',
    'src\History\TranslationRecord.cs',
    'src\History\TranslationHistoryStore.cs',
    'src\History\HistoryForm.cs',
    'src\Translation\ITranslator.cs',
    'src\Translation\YoudaoWebTranslator.cs'
) | ForEach-Object { Join-Path $root $_ }

$references = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Net.Http.dll',
    'System.Web.Extensions.dll'
) | ForEach-Object { '/reference:' + $_ }

$outFile = Join-Path $dist 'Dict.exe'
$iconFile = Join-Path $root 'assets\dict.ico'
$manifestFile = Join-Path $root 'src\app.manifest'

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/platform:anycpu',
    '/codepage:65001',
    ('/out:' + $outFile),
    ('/win32icon:' + $iconFile),
    ('/win32manifest:' + $manifestFile)
) + $references + $sources

if ($Configuration -ne 'Release') {
    $argsList = $argsList | Where-Object { $_ -ne '/optimize+' }
}

& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，csc 退出码：$LASTEXITCODE"
}

$item = Get-Item -LiteralPath $outFile
Write-Host ("构建完成：{0} ({1:N1} KB)" -f $item.FullName, ($item.Length / 1KB))