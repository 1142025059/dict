param(
    [string]$AppDir = '',
    [string]$Name = 'Dict 离线翻译'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $AppDir) { $AppDir = Join-Path $root 'dist\DictPortable' }
$AppDir = (Resolve-Path $AppDir).Path
$target = Join-Path $AppDir 'DictClient.exe'
$icon = Join-Path $AppDir 'dict.ico'
if (-not (Test-Path -LiteralPath $target)) { throw "找不到客户端：$target，请先运行 package-windows.ps1" }
if (-not (Test-Path -LiteralPath $icon)) { throw "找不到图标：$icon" }

$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop ($Name + '.lnk')
$ws = New-Object -ComObject WScript.Shell
$sc = $ws.CreateShortcut($shortcutPath)
$sc.TargetPath = $target
$sc.WorkingDirectory = $AppDir
$sc.IconLocation = "$icon,0"
$sc.Description = 'Dict 离线翻译客户端（关闭窗口即停止全部服务）'
$sc.WindowStyle = 1
$sc.Save()

# Refresh shell icon cache for the updated shortcut without restarting Explorer.
$ie = Join-Path $env:WINDIR 'System32\ie4uinit.exe'
if (Test-Path $ie) { Start-Process -FilePath $ie -ArgumentList '-show' -WindowStyle Hidden -Wait }

Write-Host "桌面快捷方式已更新：$shortcutPath" -ForegroundColor Green
Write-Host "  目标：$target"
Write-Host "  图标：$icon"
