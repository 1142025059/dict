$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\Dict.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "未找到 dist\Dict.exe，请先运行 scripts\build.ps1。"
}

$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop 'Dict 翻译.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = (Join-Path $root 'dist')
$shortcut.IconLocation = ($exe + ',0')
$shortcut.Description = 'Dict 轻量个人翻译工具（日文 / 英文 → 中文）'
$shortcut.Save()

Write-Host "桌面快捷方式已创建：$shortcutPath"