# 构建并安装到 %LOCALAPPDATA%\Programs\Android Mirror，创建开始菜单快捷方式，然后启动。
# 用法：powershell -ExecutionPolicy Bypass -File scripts\install.ps1
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Src = Join-Path $Root 'dist\Android Mirror'
$Dest = Join-Path $env:LOCALAPPDATA 'Programs\Android Mirror'

& (Join-Path $PSScriptRoot 'build.ps1')

# 正在运行就先退出（adb 服务也会占用安装目录里的文件）
Get-Process AndroidMirror -ErrorAction SilentlyContinue | Stop-Process -Force
$oldAdb = Join-Path $Dest 'adb\adb.exe'
if (Test-Path $oldAdb) { & $oldAdb kill-server 2>$null | Out-Null }
Start-Sleep -Seconds 1

if (Test-Path $Dest) { Remove-Item -Recurse -Force $Dest }
Copy-Item -Recurse $Src $Dest

$exe = Join-Path $Dest 'AndroidMirror.exe'
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Android Mirror.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($lnk)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = $Dest
$shortcut.IconLocation = "$exe,0"
$shortcut.Description = '在电脑上镜像和控制安卓手机'
$shortcut.Save()

Write-Host "已安装到：$Dest"
Start-Process $exe
