# 构建 Windows 版并整理成一个文件夹：windows\dist\Android Mirror\
# 用法：powershell -ExecutionPolicy Bypass -File scripts\build.ps1 [-Configuration Debug]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Deps = Join-Path $Root 'deps'
$Out = Join-Path $Root 'dist\Android Mirror'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '没有找到 dotnet。请先安装 .NET 10 SDK：winget install Microsoft.DotNet.SDK.10'
}

& (Join-Path $PSScriptRoot 'fetch-deps.ps1')

Write-Host "编译（$Configuration）…"
Remove-Item -Recurse -Force $Out -ErrorAction SilentlyContinue
dotnet publish (Join-Path $Root 'src\AndroidMirror\AndroidMirror.csproj') `
    -c $Configuration -r win-x64 --self-contained -p:Platform=x64 -o $Out
if ($LASTEXITCODE -ne 0) { throw "编译失败（$LASTEXITCODE）" }

# 第三方文件：adb、FFmpeg、scrcpy 服务端
Copy-Item -Recurse (Join-Path $Deps 'adb') (Join-Path $Out 'adb')
Copy-Item -Recurse (Join-Path $Deps 'ffmpeg') (Join-Path $Out 'ffmpeg')
Copy-Item (Join-Path $Deps 'scrcpy-server') (Join-Path $Out 'scrcpy-server')

# 手机伴生 App（与 Mac 版共用；在 Mac 上用 android-companion/build.sh 编译）
$companion = Join-Path $Root '..\android-companion'
$apk = Join-Path $companion 'dist\companion.apk'
if (Test-Path $apk) {
    Copy-Item $apk (Join-Path $Out 'companion.apk')
    $buildInfo = Get-Content (Join-Path $companion 'src\local\androidmirror\companion\BuildInfo.java') -Raw
    if ($buildInfo -match 'VERSION_CODE\s*=\s*(\d+)') {
        Set-Content -NoNewline -Encoding ascii (Join-Path $Out 'companion.version') $Matches[1]
    }
} else {
    Write-Warning "没有找到 $apk，本次不打包 Mirror 助手（镜像功能不受影响）"
}

Write-Host "已生成：$Out"
